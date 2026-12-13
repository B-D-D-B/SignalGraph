using System;
using System.Linq;
using SignalGraph;
using SovereignTrust.Adapters.Transport;
using V = SignalGraph.ValueData;
using static TransportCaseData;

public static class SatelliteCases
{
    public static void Run()
    {
        Program.Check("EmitFull.TagOnly", () => { var r = new RecordingTransport(); var a = new ApplicationInsightsAdapter(r.Mapped, r.Condenser); a.Construct(Satellite); var item = Item(D()); item.LogMessage("Information", "owned"); var entry = item.Entries[0]; Good(a.Invoke("Owned", "EmitSignalFull", r.Conduction, Plan(D()), item)); Program.Need(r.Calls.Count == 0 && entry.Tags.Contains("Skip")); });
        foreach (var activity in new[] { "EmitEntries", "EmitSignal" }) Program.Check(activity + ".OrderIdentity", () => { var r = new RecordingTransport { Activity = activity }; var a = new ApplicationInsightsAdapter(r.Mapped, r.Condenser); a.Construct(Satellite); var item = Item(D()); var op = a.Invoke("Owned", activity, r.Conduction, Plan(D()), item); Good(op); Program.Need(ReferenceEquals(op.GetResult(), r.Handled) && r.Calls.Count == 2 && r.Calls[0].Adapter == "Token" && r.Calls[1].Adapter == "Conduction" && ReferenceEquals(r.Calls[1].Item, item)); });
        Program.Check("Emit.MissingHandled", () => { var r = new RecordingTransport { Activity = "EmitSignal", OmitHandled = true }; var a = new ApplicationInsightsAdapter(r.Mapped, r.Condenser); a.Construct(Satellite); Bad(a.Invoke("Owned", "EmitSignal", r.Conduction, Plan(D()), Item(D()))); });
        foreach (var body in new[] { "{\"name\":\"x\"}", "[{\"name\":\"x\"},{\"name\":\"y\"}]", "[]", "false", "[1]", "bad" }) Program.Check("Send.Body." + body, () => { var r = new RecordingTransport { Body = body }; var a = new ApplicationInsightsAdapter(r.Mapped, r.Condenser); a.Construct(Satellite); var item = Item(D()); var op = a.Invoke("Owned", "SendMessage", r.Conduction, Plan(D("CountKey", "OwnedCount")), item); bool valid = body.StartsWith("{", StringComparison.Ordinal) || body.StartsWith("[{", StringComparison.Ordinal); if (valid) { Good(op); Program.Need(r.Calls.Count == 2 && ReferenceEquals(Get(Get(r.Calls[1].Plan, "Config"), "Body"), body)); Program.Need((int)ReadCount(item) == (body.StartsWith("[") ? 2 : 1)); } else { Bad(op); Program.Need(r.Calls.Count == 1); } });
        Program.Check("Handle.PartialFailureWithResult", () => { var r = new RecordingTransport(); var a = new ApplicationInsightsAdapter(r.Mapped, r.Condenser); a.Construct(Satellite); var item = Item(D()); var op = a.Invoke("Owned", "HandleResponse", r.Conduction, Plan(D("RawResponse", D("itemsReceived", 2L, "itemsAccepted", 1L, "errors", new object[] { D("code", 400, "message", "Synthetic rejection") }), "ItemsSent", 2L, "HandledResultKey", "Handled")), item); Bad(op); Program.Need(op.HasResult() && Get(op.GetResult(), "Result") is false && ReferenceEquals(Paths.Read(item, "*.#.Handled.@"), op.GetResult()) && r.Calls.Count == 0); });
        foreach (var bad in new object[] { "2", 2.0, 2m, true, null, ulong.MaxValue }) Program.Check("Handle.RejectCount." + (bad?.GetType().Name ?? "Null"), () => { var r = new RecordingTransport(); var a = new ApplicationInsightsAdapter(r.Mapped, r.Condenser); a.Construct(Satellite); Bad(a.Invoke("Owned", "HandleResponse", r.Conduction, Plan(D("RawResponse", D("itemsReceived", bad, "itemsAccepted", 1L), "ItemsSent", 2L, "HandledResultKey", "Handled")), Item(D()))); });
        Program.Check("Handle.RawJsonSuccess", () => { var r = new RecordingTransport(); var a = new ApplicationInsightsAdapter(r.Mapped, r.Condenser); a.Construct(Satellite); var op = a.Invoke("Owned", "HandleResponse", r.Conduction, Plan(D("RawResponse", "{\"itemsReceived\":2,\"itemsAccepted\":2,\"errors\":[]}", "ItemsSent", 2, "HandledResultKey", "Handled")), Item(D())); Good(op); Program.Need(Get(op.GetResult(), "Result") is true); });
    }
    static object ReadCount(Signal item) => Paths.Read(item, "*.#.OwnedCount.@");
}
