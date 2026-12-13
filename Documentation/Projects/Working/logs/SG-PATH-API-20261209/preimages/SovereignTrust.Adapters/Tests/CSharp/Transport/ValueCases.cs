using System;
using System.Collections.Generic;
using System.Linq;
using SignalGraph;
using SovereignTrust.Adapters.Transport;
using V = SignalGraph.ValueData;
using static Program;

public static class ValueCases
{
    static void Unavailable(Action action, string message)
    {
        try { action(); } catch (InvalidOperationException error) { Need(error.Message == message); return; }
        throw new InvalidOperationException("Expected unavailable callback");
    }
    public static void Run()
    {
        Check("Values.FirstCaseMatchNullAndFallback", () => {
            var marker = new object(); var fallback = new object(); var dictionary = TransportValues.D("Value", marker, "value", "second", "Null", null);
            Need(ReferenceEquals(TransportValues.Get(dictionary, "VALUE"), marker));
            Need(TransportValues.Get(dictionary, "NULL", fallback) == null && ReferenceEquals(TransportValues.Get(dictionary, "missing", fallback), fallback) && ReferenceEquals(TransportValues.Get(null, "missing", fallback), fallback));
        });
        Check("Values.PresenceTextAndStringDefaults", () => {
            var dictionary = TransportValues.D("Null", null); Need(TransportValues.Has(dictionary, "null") && !TransportValues.Has(dictionary, "missing"));
            Need(TransportValues.Text(true) == "True" && TransportValues.Text(false) == "False" && TransportValues.S(dictionary, "missing", "fallback") == "fallback");
        });
        Check("Values.OrdinalDictionaryAndPlanIdentity", () => {
            var marker = new object(); var dictionary = TransportValues.D("Key", marker, "key", null);
            Need(dictionary.Count == 2 && ReferenceEquals(dictionary["Key"], marker) && dictionary.Keys.SequenceEqual(new[] { "Key", "key" }));
            Need(ReferenceEquals(((Dictionary<string, object>)TransportValues.Plan(marker))["Config"], marker));
        });
        Check("Values.SendExactArgsAndUnavailableNullResult", () => {
            var conduction = Signal.Start("conduction"); var item = Signal.Start("item"); var plan = new object(); var reply = Signal.Start("reply");
            var returned = TransportValues.Send((adapter, activity, suppliedConduction, suppliedPlan, suppliedItem) => { Need(adapter == "Adapter" && activity == "Activity" && ReferenceEquals(conduction, suppliedConduction) && ReferenceEquals(plan, suppliedPlan) && ReferenceEquals(item, suppliedItem)); return reply; }, "Adapter", "Activity", conduction, plan, item);
            Need(ReferenceEquals(reply, returned));
            Unavailable(() => TransportValues.Send(null, "A", "B", conduction, plan, item), "Mapped invocation is unavailable.");
            Unavailable(() => TransportValues.Send((_, _, _, _, _) => null, "A", "B", conduction, plan, item), "Mapped invocation is unavailable.");
        });
        Check("Values.MergeReturnsResultFailureAndPreservesEntries", () => {
            var operation = Signal.Start("operation"); operation.LogMessage("Critical", "prior"); var success = Signal.Start("success");
            Need(!TransportValues.Merge(operation, success) && operation.Failure(), "Return is result state, not aggregate");
            var failure = Signal.Start("failure"); failure.LogMessage("Critical", "fixture-failure");
            Need(TransportValues.Merge(operation, failure) && operation.Entries.Any(entry => entry.Message == "fixture-failure"));
            Unavailable(() => TransportValues.Merge(operation, null), "Callback returned no Signal.");
        });
        Check("Values.FailAndWarningMutateSameSignal", () => {
            var warning = Signal.Start("warning"); Need(ReferenceEquals(TransportValues.Warn(warning, "fixture-warning"), warning) && !warning.Failure() && warning.Entries.Any(entry => entry.Level == "Warning"));
            Need(ReferenceEquals(TransportValues.Fail(warning, "fixture-critical"), warning) && warning.Failure());
        });
        Check("Values.ReadFallbackAndItemsIdentity", () => {
            var marker = new object(); var dictionary = TransportValues.D("Value", marker); Need(ReferenceEquals(TransportValues.Read(dictionary, "Value"), marker) && ReferenceEquals(TransportValues.Read(dictionary, "missing", marker), marker));
            var items = TransportValues.Items(new object[] { marker, null }); Need(items.Length == 2 && ReferenceEquals(items[0], marker) && items[1] == null && TransportValues.Items(null).Length == 0);
        });
        Check("Values.AppendNativeArrayOneLevelAndNull", () => {
            var nested = new object[] { "nested" }; var scalar = new List<object>(); var values = new List<object>();
            TransportValues.Append(values, new object[] { nested, null }); TransportValues.Append(values, scalar); TransportValues.Append(values, null);
            Need(values.Count == 4 && ReferenceEquals(values[0], nested) && values[1] == null && ReferenceEquals(values[2], scalar) && values[3] == null);
            var boxed = new List<object>(); TransportValues.Append(boxed, new int[,] { { 1, 2 } }); Need(boxed.SequenceEqual(new object[] { 1, 2 }));
        });
        Check("Values.CloneAndPrettyJson", () => {
            var nested = TransportValues.D("Value", 7); var source = TransportValues.D("Nested", nested); var clone = (System.Collections.IDictionary)TransportValues.Clone(source);
            Need(!ReferenceEquals(source, clone) && !ReferenceEquals(nested, clone["Nested"]) && V.Json(source) == V.Json(clone));
            Need(TransportValues.Json(source).Contains('\n'), "Pretty JSON retained");
        });
        Check("Values.InvariantConvertIntKeepsNativeConversions", () => {
            Need(TransportValues.Int(null) == 0 && TransportValues.Int(true) == 1 && TransportValues.Int("12") == 12 && TransportValues.Int(1.5m) == 2 && TransportValues.Int(2.5m) == 2);
            try { TransportValues.Int(long.MaxValue); } catch (OverflowException) { return; } throw new InvalidOperationException("Overflow accepted");
        });
        Check("Values.AttachOwnsNamedJacketWithExactResult", () => {
            var marker = new object(); var signal = Signal.Start("fixture"); TransportValues.Attach(signal, marker);
            Need(signal.GetJacket() is Signal jacket && jacket.Name == "fixture.Jacket" && ReferenceEquals(jacket.GetResult(), marker));
        });
    }
}
