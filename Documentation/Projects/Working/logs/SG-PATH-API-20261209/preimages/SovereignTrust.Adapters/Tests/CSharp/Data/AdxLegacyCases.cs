using System;
using System.Collections.Generic;
using System.Linq;
using SignalGraph;
using SovereignTrust.Adapters.Data;
using V = SignalGraph.ValueData;
using static DataChecks;

public static class AdxLegacyCases
{
    static object Plan() => D("Config", D("ADX", D("TableName", "Table", "MappingName", "Map")));
    static Signal Rows(object value)
    {
        var item = Signal.Start("legacy-item"); item.CreateGraph(); ((Graph)item.GetPointer()).RegisterResultAsSignal("Content", value); return item;
    }
    static AzureDataExplorerAdapter Adapter(MappedDataInvocation mapped)
    {
        var adapter = new AzureDataExplorerAdapter((_, _) => throw new InvalidOperationException("Legacy path must not resolve token"), () => new RecordingAdxHandler(), mapped);
        Need(adapter.Construct(AdxCases.Config).Success()); return adapter;
    }
    public static void Run()
    {
        foreach (bool json in new[] { false, true }) Check("AdxLegacy.WriteItemCloneBodyAndMappedIdentity." + json, () => {
            object rows = new object[] { D("Id", 1), D("Id", 2) }; if (json) rows = V.Json(rows);
            var item = Rows(rows); var conduction = Signal.Start("legacy-conduction"); var plan = Plan(); var before = V.Json(plan); int calls = 0;
            var adapter = Adapter((slot, activity, suppliedConduction, suppliedPlan, suppliedItem) => {
                calls++; Need(slot == "Condenser.Rest" && activity == "Get" && ReferenceEquals(conduction, suppliedConduction) && ReferenceEquals(item, suppliedItem) && !ReferenceEquals(plan, suppliedPlan));
                Need((string)Read(suppliedPlan, "Config.Method") == "Post" && (string)Read(suppliedPlan, "Config.Uri") == "https://free-test.westus3.kusto.windows.net/v1/rest/ingest/testdb/Table");
                Need((string)Read(suppliedPlan, "Config.Body") == "{\"Id\":1}\n{\"Id\":2}" && (string)Read(suppliedPlan, "Config.Querystring") == "?streamFormat=json&mappingName=Map" && Read(suppliedPlan, "Config.CacheAccessToken") is true);
                var reply = Signal.Start("mapped"); reply.SetResult("mapped-result"); return reply;
            });
            var result = adapter.Invoke("Owned", "WriteItem", conduction, plan, item); Need(result.Success() && !result.HasResult() && calls == 1 && V.Json(plan) == before, Entries(result));
        });
        Check("AdxLegacy.FlatFieldsRejectedBeforeDispatch", () => {
            foreach (string field in new[] { "TableName", "MappingName", "ContentKey" }) {
                int calls = 0; var adapter = Adapter((_, _, _, _, _) => { calls++; return Signal.Start("mapped"); }); var plan = (Dictionary<string, object>)Plan(); ((Dictionary<string, object>)plan["Config"])[field] = "obsolete";
                var result = adapter.Invoke("Owned", "WriteItem", Signal.Start("conduction"), plan, Rows(new object[] { D("Id", 1) })); Need(result.Failure() && calls == 0);
            }
        });
        Check("AdxLegacy.MissingAdxFieldsFailBeforeDispatch", () => {
            int calls = 0; var adapter = Adapter((_, _, _, _, _) => { calls++; return Signal.Start("mapped"); });
            var result = adapter.Invoke("Owned", "WriteItem", Signal.Start("conduction"), D("Config", D("ADX", D("TableName", "Table"))), Rows(new object[] { D("Id", 1) })); Need(result.Failure() && calls == 0);
        });
        Check("AdxLegacy.MissingContentPathFailsBeforeDispatch", () => {
            int calls = 0; var adapter = Adapter((_, _, _, _, _) => { calls++; return Signal.Start("mapped"); }); var item = Signal.Start("empty-item"); item.CreateGraph();
            var result = adapter.Invoke("Owned", "WriteItem", Signal.Start("conduction"), Plan(), item); Need(result.Failure() && calls == 0);
        });
        Check("AdxLegacy.MissingMappedCallbackFails", () => {
            var result = Adapter(null).Invoke("Owned", "WriteItem", Signal.Start("conduction"), Plan(), Rows(new object[] { D("Id", 1) })); Need(result.Failure() && Entries(result).Contains("Mapped REST invocation unavailable."));
        });
        Check("AdxLegacy.WriteBatchRootFieldsEncodingAndNoResult", () => {
            var item = Signal.Start("batch-item"); item.SetJacketResult(D("MessageId", "message-1", "PopReceipt", "p+/=")); var conduction = Signal.Start("batch-conduction"); var plan = D("Config", D()); var before = V.Json(plan); int calls = 0;
            var adapter = Adapter((slot, activity, suppliedConduction, suppliedPlan, suppliedItem) => {
                calls++; Need(slot == "Condenser.Rest" && activity == "Delete" && ReferenceEquals(conduction, suppliedConduction) && ReferenceEquals(item, suppliedItem) && !ReferenceEquals(plan, suppliedPlan));
                Need((string)Read(suppliedPlan, "QueryString") == "/message-1?popreceipt=p%2B%2F%3D" && (string)Read(suppliedPlan, "Uri") == "https://free-test.westus3.kusto.windows.net/testdb" && Read(suppliedPlan, "CacheAccessToken") is true);
                return Signal.Start("mapped");
            });
            var result = adapter.Invoke("Owned", "WriteBatch", conduction, plan, item); Need(result.Success() && !result.HasResult() && calls == 1 && V.Json(plan) == before && Entries(result).Contains("succeeded."), Entries(result));
        });
        Check("AdxLegacy.WriteBatchCallbackFailureIdentity", () => {
            var fault = new InvalidOperationException("owned-mapped-failure"); var adapter = Adapter((_, _, _, _, _) => Signal.Start("mapped").LogMessage("Critical", "owned-mapped-failure", null, fault));
            var item = Signal.Start("batch-item"); item.SetJacketResult(D("MessageId", "message-1", "PopReceipt", "p"));
            var result = adapter.Invoke("Owned", "WriteBatch", Signal.Start("conduction"), D("Config", D()), item); Need(result.Failure() && !result.HasResult() && result.Entries.Any(entry => ReferenceEquals(entry.Exception, fault)) && !Entries(result).Contains("succeeded."));
        });
    }
}
