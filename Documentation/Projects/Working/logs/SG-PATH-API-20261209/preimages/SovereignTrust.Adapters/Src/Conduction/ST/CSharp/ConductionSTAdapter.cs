using System;
using System.Linq;
using SignalGraph;
using SovereignTrust.Adapters.Transport;
using SovereignTrust.Foundation.Wrappers.Adapters;
using static SovereignTrust.Adapters.Lifecycle.LifecycleValues;
using V = SignalGraph.ValueData;
namespace SovereignTrust.Adapters.Lifecycle;

public sealed partial class ConductionSTAdapter : IAdapterInvoker
{
    readonly MappedTransportInvocation mapped; readonly CondenserTransportInvocation condenser;
    public object MappedAdapter
    {
        get;
    }
    public Signal Signal
    {
        get; set;
    }
    public ConductionSTAdapter(MappedTransportInvocation mapped, CondenserTransportInvocation condenser) : this(null, mapped, condenser) { }
    public ConductionSTAdapter(object mappedAdapter, MappedTransportInvocation mapped, CondenserTransportInvocation condenser)
    {
        MappedAdapter = mappedAdapter;
        this.mapped = mapped;
        this.condenser = condenser;
    }
    public Signal Construct(object dictionary)
    {
        var operation = SignalGraph.Signal.Start("Conduction_ST");
        try
        {
            if (dictionary == null)
            {
                return operation.LogMessage("Critical", "Cannot construct Conduction_ST — provided dictionary is null.");
            }
            dictionary = Normalize(dictionary);
            Signal = SignalGraph.Signal.Start("Conduction_ST");
            Signal.SetJacketResult(dictionary);
            operation.LogMessage("Information", "Conduction_ST constructed successfully with provided jacket.");
        }
        catch (Exception error) { operation.LogMessage("Critical", "Conduction jacket is invalid. " + error.Message, null, error); }
        return operation;
    }
    Signal Condense(string slot, string activity, Signal conduction, object plan, Signal item) => condenser?.Invoke(slot, activity, conduction, plan, item) ?? throw new InvalidOperationException("Condenser invocation unavailable.");
    void Telemetry(Signal conduction, Signal item)
    {
        if (mapped == null)
        {
            throw new InvalidOperationException("Mapped invocation unavailable.");
        }
        mapped("Satellite.Telemetry", "EmitSignalFull", conduction, D(), item);
    }
    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var outer = SignalGraph.Signal.Start("Token_Environment.Invoke");
        try
        {
            var result = Run(conduction, plan, item);
            outer.MergeSignal(result);
            if (result.Success())
            {
                outer.SetResult(result.GetResult());
                outer.LogMessage("Information", "✅ Ran successfully.");
            }
            else
            {
                outer.LogMessage("Warning", "Failed to Run.");
            }
        }
        catch (Exception error) { outer.LogMessage("Critical", "🔥 Exception in Token_Environment.Invoke: " + error.Message, null, error); }
        return outer;
    }
    Signal Run(Signal conduction, object plan, Signal item)
    {
        var operation = SignalGraph.Signal.Start("Conduction_ST:" + S(plan, "Name"));
        var control = conduction.GetControl(true);
        bool excludeFromTelemetry = V.Truth(Get(plan, "ExcludeFromTelemetry", false));
        var signal = SignalGraph.Signal.Start("Conduction_ST:" + S(plan, "Name"));
        signal.SetControl(control);
        if (!excludeFromTelemetry)
        {
            signal.AddTag("Conduction");
            signal.AddProperty("SignalType", "Conduction");
            signal.AddProperty("ConductionId", signal.Id);
            signal.AddProperty("OperationId", signal.Id);
            signal.AddProperty("State", "Started");
            signal.AddProperty("StartedAt", DateTime.UtcNow);
            signal.AddProperty("PlanId", Get(plan, "Id"));
            signal.AddProperty("PlanName", Get(plan, "Name"));
            Telemetry(conduction, signal);
        }
        try
        {
            var gridPlan = D("Name", "GridPhases", "Description", "Places the phases in the Grid (of the ItemSignal)", "SourceAdapter", "Condenser.Conduit", "SourceActivity", "Graph", "Path", "%.@.Phases", "Key", "Adapters");
            var planSignal = SignalGraph.Signal.Start("Conduction Plan Signal");
            planSignal.SetJacketResult(plan);
            var grid = Condense("Conduit", "Graph", signal, gridPlan, planSignal);
            if (operation.MergeSignalAndVerifyFailure(grid))
            {
                return operation;
            }
            var phases = Read(plan, "Phases");
            if (operation.MergeSignalAndVerifyFailure(phases))
            {
                return operation;
            }
            void Process(string depends)
            {
                var selected = NextPhaseSet(depends, phases, grid);
                if (operation.MergeSignalAndVerifyFailure(selected))
                {
                    return;
                }
                var set = Items(selected.GetResult());
                if (set.Length == 0)
                {
                    return;
                }
                var phaseGraph = SignalGraph.Signal.Start("Conduction Plan Signal");
                phaseGraph.SetJacket(selected);
                phaseGraph.SetResult(item);
                var invoked = RunPhaseSet(signal, phaseGraph, plan);
                operation.MergeSignal(invoked);
                if (invoked.Success())
                {
                    foreach (var value in Items(((Signal)phaseGraph.GetJacket()).GetResult()))
                    {
                        var name = Read(value, "%.@.Name");
                        Mutations.AddPathToDictionary(value, "@.Plan", plan);
                        Process(Text(name.GetResult()));
                    }
                }
            }
            Process("");
            if (!excludeFromTelemetry)
            {
                signal.MergeSignal(new[] { operation }, null, "Skip");
                signal.AddProperty("State", "Completed");
                signal.ModifiedDate = DateTime.UtcNow;
                signal.AddProperty("EndedAt", DateTime.UtcNow);
                Telemetry(conduction, signal);
            }
        }
        catch (Exception error) { operation.LogMessage("Critical", "🔥 Exception during Invoke-Conduction_ST: " + error.Message, null, error); }
        return operation;
    }
    public Signal NextPhaseSet(string dependsOn, Signal phaseArray, Signal grid)
    {
        var operation = SignalGraph.Signal.Start("Invoke-Conduction_ST_GetNextPhaseSet");
        try
        {
            var phases = phaseArray.GetResult();
            if (phases == null)
            {
                operation.SetResult(Array.Empty<object>());
                return operation;
            }
            var name = (dependsOn ?? "").Trim();
            var selected = Items(phases)
.Where(p => p != null)
.Select(p =>
{
    if (p is System.Collections.IDictionary d && d.Count == 1)
    {
        p = d[d.Keys.Cast<object>().First()];
    }
    return p;
})
.Select(p => new
{
    Phase = p,
    Name = Text(Get(p, "Name")).Trim(),
    Order = int.TryParse(Text(Get(p, "Order")), out int order) ? order : 999999,
    Deps = Get(p, "DependsOn") is string text ? text.Split(',')
.Select(v => v.Trim())
.Where(v => v != "").ToArray() : Get(p, "DependsOn") is System.Collections.IEnumerable ? Items(Get(p, "DependsOn"))
.Select(Text)
.Select(v => v.Trim())
.Where(v => v != "").ToArray() : Array.Empty<string>()
})
.Where(p => p.Name != "" && (name == "" ? (p.Deps.Length == 0 || p.Deps.Contains("*")) : p.Deps.Contains(name, StringComparer.OrdinalIgnoreCase) || p.Deps.Contains("*")))
.OrderBy(p => p.Order)
.ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase);
            operation.SetResult(selected
.Select(p => Read(grid, "@.@.#." + S(p.Phase, "Name")).GetResult()).ToArray());
        }
        catch (Exception error) { operation.LogMessage("Critical", "Exception in Invoke-Conduction_ST_GetNextPhaseSet: " + error.Message, null, error); }
        return operation;
    }
}
