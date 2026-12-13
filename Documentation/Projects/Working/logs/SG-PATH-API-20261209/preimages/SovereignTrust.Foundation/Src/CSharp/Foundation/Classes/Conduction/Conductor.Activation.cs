using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SignalGraph;

namespace SovereignTrust.Foundation.Classes.Conduction;

public sealed partial class Conductor
{
    // Fab supplies construction, while Resolve retains hydration, Construct and publication.
    object ActivateLeaf(Type type)
    {
        ExecutionCancellation.ThrowIfCancellationRequested();
        var candidates = new List<(ConstructorInfo Constructor, object[] Arguments)>();
        foreach (var constructor in type.GetConstructors())
        {
            var parameters = constructor.GetParameters();
            var arguments = new object[parameters.Length];
            var eligible = true;
            for (var i = 0; i < parameters.Length; i++)
            {
                if (TryActivationService(parameters[i].ParameterType, out var service))
                    arguments[i] = service;
                else if (parameters[i].HasDefaultValue)
                    arguments[i] = parameters[i].DefaultValue;
                else { eligible = false; break; }
            }
            if (eligible) candidates.Add((constructor, arguments));
        }
        if (candidates.Count == 0)
            throw new MissingMethodException("No public adapter constructor has resolvable native services: " + type.FullName);
        var count = candidates.Max(candidate => candidate.Arguments.Length);
        var best = candidates.Where(candidate => candidate.Arguments.Length == count).ToArray();
        if (best.Length != 1)
            throw new AmbiguousMatchException("Adapter constructors have ambiguous native services: " + type.FullName);
        ExecutionCancellation.ThrowIfCancellationRequested();
        var instance = best[0].Constructor.Invoke(best[0].Arguments);
        try
        {
            ExecutionCancellation.ThrowIfCancellationRequested();
            return instance;
        }
        catch
        {
            // Resolve cannot own the candidate until this factory returns it.
            if (instance is IDisposable disposable) disposable.Dispose();
            throw;
        }
    }

    bool TryActivationService(Type type, out object service)
    {
        service = null;
        if (type == typeof(Conductor)) { service = this; return true; }
        var family = mapped.Values.SingleOrDefault(value => value.GetType() == type);
        if (family != null) { service = family; return true; }
        if (!typeof(Delegate).IsAssignableFrom(type)) return false;
        var invoke = type.GetMethod("Invoke");
        var parameters = invoke?.GetParameters();
        if (invoke?.ReturnType != typeof(Signal) || parameters == null ||
            !parameters.Select(parameter => parameter.ParameterType).SequenceEqual(
                new[] { typeof(string), typeof(string), typeof(Signal), typeof(object), typeof(Signal) }))
            return false;
        Func<string, string, Signal, object, Signal, Signal> callback;
        switch (parameters[0].Name)
        {
            case "adapter": callback = InvokeActivationMapped; break;
            case "slot": callback = InvokeActivationCondenser; break;
            default: return false;
        }
        service = callback.Method.CreateDelegate(type, callback.Target);
        return true;
    }

    Signal InvokeActivationMapped(string adapter, string activity, Signal conduction, object plan, Signal item)
    {
        using var loggingScope = Lifecycle("Logging.EnterScope", null) as IDisposable;
        ExecutionCancellation.ThrowIfCancellationRequested();
        var route = (adapter ?? "").Split('.', 2);
        if (route.Length != 2 || string.IsNullOrWhiteSpace(route[0]) || string.IsNullOrWhiteSpace(route[1]))
            throw new ArgumentException("Mapped route requires family and slot.");
        return InvokeFamily(route[0], route[1], activity, conduction, plan, item);
    }

    Signal InvokeActivationCondenser(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        using var loggingScope = Lifecycle("Logging.EnterScope", null) as IDisposable;
        ExecutionCancellation.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(activity))
            return InvokeFamily("Condenser", slot, activity, conduction, plan, item);
        var result = SignalGraph.Signal.Start("Invoke-CondenserAdapter", conduction);
        result.LogMessage("Warning", "Activity not specified, defaulted to 'Invoke'. Slot: " + slot);
        var child = InvokeFamily("Condenser", slot, "Invoke", conduction, plan, item);
        result.MergeSignal(child);
        if (child.HasResult()) result.SetResult(child.Result);
        return result;
    }
}
