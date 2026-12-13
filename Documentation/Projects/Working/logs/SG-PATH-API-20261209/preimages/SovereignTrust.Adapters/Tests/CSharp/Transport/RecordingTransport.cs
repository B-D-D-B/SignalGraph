using System;
using System.Collections.Generic;
using SignalGraph;
using static TransportCaseData;

public sealed record TransportCall(string Kind, string Adapter, string Activity, Signal Conduction, object Plan, Signal Item);
public sealed class RecordingTransport
{
    public readonly List<TransportCall> Calls = new();
    public readonly Signal Conduction = Signal.Start("Owned.Conduction");
    public object Response = D("id", "response");
    public object Body = "{\"name\":\"synthetic\"}";
    public string Behavior = "Success", Activity, SessionId = "channel";
    public bool OmitHandled;
    public object Handled = D("ItemsReceived", 1L, "ItemsAccepted", 1L, "Result", true);
    public object SelectedPlan = D("Name", "Synthetic", "Phases", Array.Empty<object>());
    public bool EnvelopeMode, SessionRegistrationSame, FilterReferenceSame, SelectedPlanReferenceSame, MemoryEntered, ConductionEntered;
    public string EnvelopeCase, EnvelopeResource, MemoryPointerType;
    public Signal Session; public OwnedJournalFaultDictionary SessionMutationFault;
    public object CompletionMarker = new object();
    public Signal Mapped(string adapter, string activity, Signal conduction, object plan, Signal item)
    {
        Calls.Add(new("Mapped", adapter, activity, conduction, plan, item)); var op = Signal.Start("Owned.Mapped");
        if (EnvelopeMode)
        {
            Program.Need(ReferenceEquals(conduction, Conduction), "Envelope conduction identity");
            switch (adapter)
            {
                case "Session.System":
                    Program.Need(activity == "RequestOrRegister" && SignalGraph.ValueData.String(plan, "Path") == "*.#." + SessionId, "Session route");
                    if (EnvelopeCase == "FilteredMutationFailure") { SessionMutationFault = new OwnedJournalFaultDictionary(SessionId); op.SetResult(SessionMutationFault); } else op.SetResult(D("Id", EnvelopeCase == "WrongSession" ? "wrong" : SessionId)); op.CreateGraph(); Session = op; return op;
                case "Condenser.Memory":
                    MemoryPointerType = item.GetPointer()?.GetType().FullName;
                    Program.Need(item.GetPointer() is Graph, "Caller must create typed Graph before memory; no fixture replacement");
                    var graph = (Graph)item.GetPointer(); SessionRegistrationSame = ReferenceEquals(graph.Grid["Session"], Session); Program.Need(SessionRegistrationSame, "Session Signal registration identity");
                    var mapping = Items(Get(plan, "Steps")); Program.Need(mapping.Length == 1 && SignalGraph.ValueData.String(mapping[0], "Container") == "plans" && SignalGraph.ValueData.String(mapping[0], "Resource") == EnvelopeResource + ".Json" && SignalGraph.ValueData.String(mapping[0], "Path") == "C2Plan", "Source selected plan mapping");
                    MemoryEntered = true; if (EnvelopeCase == "Filtered") { var value = item.GetJacket() is Signal j ? j.GetResult() : null; var sentData = graph.Grid["Data"]; var sessionData = ((Graph)Session.GetPointer()).Grid["Data"]; FilterReferenceSame = sentData is Signal ds && sessionData is Signal dt && ReferenceEquals(ds.GetResult(), value) && ReferenceEquals(dt.GetResult(), value) && SignalGraph.ValueData.String(value, "Name") == "Owned"; Program.Need(FilterReferenceSame, "Live filter Graph Signal identity"); }
                    if (EnvelopeCase == "MemoryFailure") return op.LogMessage("Critical", "Owned memory failure");
                    if (EnvelopeCase != "MissingPlan") graph.RegisterResultAsSignal("Plan", SelectedPlan); op.SetResult(true); return op;
                case "Conduction.System":
                    Program.Need(activity == "Invoke" && ReferenceEquals(plan, SelectedPlan) && ReferenceEquals(item, Session), "Selected plan and Session identity");
                    ConductionEntered = true; if (EnvelopeCase == "ConductionFailure") return op.LogMessage("Critical", "Owned conduction failure");
                    ((Graph)Session.GetPointer()).RegisterResultAsSignal("OwnedCompletion", CompletionMarker); SelectedPlanReferenceSame = true; op.SetResult(true); return op;
                default: throw new InvalidOperationException("OFFLINE DENY unexpected envelope route " + adapter);
            }
        }
        if (Behavior == "Throw") throw new InvalidOperationException("Synthetic callback exception"); if (Behavior == "Failure") return op.LogMessage("Critical", "Synthetic callback failed"); if (Behavior == "NoResult") return op;
        switch (adapter) { case "Condenser.Rest": op.SetResult(Response); break; case "Token.Memory": op.SetResult(Body); break; case "Session.System": op.SetResult(D("Id", SessionId)); break; case "Condenser.Memory": ((Graph)item.GetPointer()).RegisterResultAsSignal("Plan", SelectedPlan); op.SetResult(true); break; case "Conduction.System": op.SetResult(true); break; default: throw new InvalidOperationException("OFFLINE DENY unexpected mapped route " + adapter); } return op;
    }
    public Signal Condenser(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        Calls.Add(new("Condenser", slot, activity, conduction, plan, item)); var op = Signal.Start("Owned.Condenser"); if (Behavior == "Throw") throw new InvalidOperationException("Synthetic callback exception"); if (Behavior == "Failure") return op.LogMessage("Critical", "Synthetic callback failed");
        if (slot == "Token" && activity == "Parse") op.SetResult(SelectedPlan); else if (slot == "Conduction" && activity == "ST") { if (!OmitHandled) ((Graph)item.GetPointer()).RegisterResultAsSignal("TelemetryHandled_" + Activity, Handled); op.SetResult(true); } else throw new InvalidOperationException("OFFLINE DENY unexpected condenser route"); return op;
    }
}

// Synthetic public IDictionary boundary: ordinary Id read succeeds once; Journal's next dictionary enumeration fails.
public sealed class OwnedJournalFaultDictionary : System.Collections.Hashtable
{
    public readonly InvalidOperationException Fault = new InvalidOperationException("Owned Journal enumeration failure");
    public int Reads; readonly int allowedReads;
    public OwnedJournalFaultDictionary(string id, int allowedReads = 1) { this["Id"] = id; this.allowedReads = allowedReads;}
    public override System.Collections.IDictionaryEnumerator GetEnumerator()
    {
        Reads++; if (Reads > allowedReads) throw Fault; return base.GetEnumerator();
    }
}