using System;
using System.Collections.Generic;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Wrappers.Adapters;
using V = SignalGraph.ValueData;

public sealed class RecordingMappedRest : IAdapterInvoker
{
    public Signal Signal { get; } = SignalGraph.Signal.Start("RecordingMappedRest");
    public List<(string Slot, string Activity, Signal Conduction, object Plan, Signal Item)> Calls { get; } = new();
    public Func<object, object> Reply { get; set; } = _ => "PUBLIC";
    public Signal Construct(object value) => SignalGraph.Signal.Start("RecordingMappedRest.Construct");
    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        Calls.Add((slot, activity, conduction, plan, item));
        var result = SignalGraph.Signal.Start("RecordingMappedRest.Invoke", item);
        try
        {
            var response = Reply(plan);
            if (response is Signal signal) return signal;
            result.SetResult(response);
        }
        catch (Exception error) { result.LogMessage("Critical", error.GetType().Name + ": " + error.Message); }
        return result;
    }
}

public sealed class FixtureRuntime
{
    public Conductor Conductor { get; } = new();
    public RecordingMappedRest Rest { get; } = new();
    public Signal Context { get; } = Signal.Start("StorageFixture.Context");
    public FixtureRuntime()
    {
        Conductor.InitializeMappedAdapters(_ => throw new InvalidOperationException("External type resolution forbidden"), (instance, slot, activity, conduction, plan, item) => ((IAdapterInvoker)instance).Invoke(slot, activity, conduction, plan, item), null);
        var control = Signal.Start("StorageFixture.Control"); control.SetJacket(Conductor.Signal); control.SetPointer(Conductor.Memory);
        Context.SetControl(control); Context.SetJacket(control); Context.SetPointer(Conductor.Memory);
    }
    public Signal Mapped(string adapter, string activity, Signal conduction, object plan, Signal item)
    {
        var parts = adapter.Split('.');
        if (adapter != "Condenser.Rest") throw new InvalidOperationException("Unapproved adapter dispatch");
        return Conductor.InvokeBusiness(Rest, parts[1], activity, conduction, plan, item);
    }
    public void AssertContexts()
    {
        foreach (var call in Rest.Calls)
            if (!ReferenceEquals(call.Conduction, Context) || !ReferenceEquals(call.Item, Context) || call.Plan == null) throw new InvalidOperationException("Five-argument context identity changed");
    }
}
