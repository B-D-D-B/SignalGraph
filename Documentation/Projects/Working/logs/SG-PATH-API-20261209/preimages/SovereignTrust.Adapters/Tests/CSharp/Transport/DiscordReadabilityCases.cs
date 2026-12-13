using System;
using System.Linq;
using SovereignTrust.Adapters.Transport;
using V = SignalGraph.ValueData;
using static Program;
using static TransportCaseData;

public static class DiscordReadabilityCases
{
    public static void Run()
    {
        Check("DiscordReadability.PollUntilMatchingReplyBounded", () => {
            var recording = new RecordingTransport(); var matching = D("id", "reply", "message_reference", D("message_id", "KNOWN")); int calls = 0;
            var item = Item(D("Id", "channel", "Prior", new object[] { D("id", "known") }));
            var adapter = new DiscordBotAdapter((slot, activity, conduction, plan, suppliedItem) => {
                calls++; if (calls > 2) throw new InvalidOperationException("Unexpected third owned poll");
                recording.Response = calls == 1 ? new object[] { D("id", "nonmatch", "message_reference", D("message_id", "different")) } : new object[] { matching };
                return recording.Mapped(slot, activity, conduction, plan, suppliedItem);
            });
            Good(adapter.Construct(Discord));
            var plan = D("Config", D("PollUntilResponse", true, "PollingDelayMS", 0, "MessageLimit", 2), "Path", "@.Prior");
            var result = adapter.Invoke("Owned", "ReadBatch", recording.Conduction, plan, item); Good(result);
            Need(calls == 2 && recording.Calls.Count == 2 && ReferenceEquals(result.GetResult(), matching), "Two polls then exact matching message");
            Need(recording.Calls.All(call => call.Adapter == "Condenser.Rest" && call.Activity == "Post" && ReferenceEquals(call.Conduction, recording.Conduction) && ReferenceEquals(call.Item, item) && V.String(call.Plan, "Config.Method") == "Get" && V.String(call.Plan, "Config.Uri").EndsWith("?limit=2")), "Mapped/request identity and method/limit preserved");
        });
    }
}
