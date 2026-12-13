using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Text.Json;
using Newtonsoft.Json.Linq;
using SignalGraph;
using SovereignTrust.Adapters.Intelligence;
using V = SignalGraph.ValueData;

namespace IntelligenceFixtures;
public static partial class Cases
{
    sealed class ValueCarrier { public object Value { get; set; } }
    sealed class ThrowingValueCarrier { public object Value => throw new InvalidOperationException("fixture-getter"); }
    static void ValueReject(Action action, string message)
    {
        try { action(); }
        catch (ArgumentException error) { Need(error.Message == message, error.Message); return; }
        throw new InvalidOperationException("Expected rejection: " + message);
    }

    static int RunValues(string output)
    {
        Root = Path.GetFullPath(output); Directory.CreateDirectory(Root); Checks.Clear(); Observations.Clear(); Bad = 0;
        Check("Values.UnwrapJValueOnly", () => {
            var marker = new object(); Need(ReferenceEquals(Iv.U(marker), marker), "Native identity");
            Need(Iv.U(new JValue(false)) is false && Iv.U(JValue.CreateNull()) == null, "JSON scalar/null");
            Need(Iv.ReasoningEfforts.SequenceEqual(new[] { "none", "minimal", "low", "medium", "high", "xhigh", "max" }), "Declaration order");
        });
        Check("Values.DictionaryComparerAndNullPresence", () => {
            var exact = D("Value", null); Need(Iv.H(exact, "Value") && !Iv.H(exact, "value") && Iv.G(exact, "Value") == null, "Exact comparer/present null");
            var insensitive = new Hashtable(StringComparer.OrdinalIgnoreCase) { ["Value"] = new JValue(7) };
            Need(Iv.H(insensitive, "value") && Convert.ToInt32(Iv.G(insensitive, "value")) == 7, "Owner comparer/unwrapping");
            Need(Iv.G(null, "Value") == null && !Iv.H(null, "Value"), "Null carrier");
        });
        Check("Values.JObjectCaseAndClrMember", () => {
            var json = JObject.Parse("{\"Value\":false}"); Need(Iv.H(json, "value") && Iv.G(json, "VALUE") is false, "JObject ignore case");
            var marker = new object(); var carrier = new ValueCarrier { Value = marker };
            Need(Iv.H(carrier, "Value") && ReferenceEquals(Iv.G(carrier, "Value"), marker), "Ordinary CLR member");
        });
        Check("Values.KeysAndObjectCarriers", () => {
            Need(Iv.Keys(D("One", 1, "two", 2)).SequenceEqual(new[] { "One", "two" }), "Native order");
            Need(Iv.Keys(JObject.Parse("{\"One\":1,\"two\":2}")).SequenceEqual(new[] { "One", "two" }), "JSON order");
            Need(Iv.Object(D()) && Iv.Object(new JObject()) && !Iv.Object(new object[] { 1 }), "Object boundary");
            ValueReject(() => Iv.Keys(new Hashtable { [1] = "value" }), "field");
        });
        Check("Values.ArrayNullScalarAndElements", () => {
            Need(Iv.A(null).Length == 1 && Iv.A(null)[0] == null, "Null is one element");
            var dictionary = D(); var json = new JObject();
            Need(ReferenceEquals(Iv.A(dictionary)[0], dictionary) && ReferenceEquals(Iv.A(json)[0], json) && (string)Iv.A("text")[0] == "text", "Scalar carrier identity");
            var marker = new object(); var items = Iv.A(new object[] { new JValue(false), marker, null });
            Need(items.Length == 3 && items[0] is false && ReferenceEquals(items[1], marker) && items[2] == null, "Enumerated order/unwrapping");
        });
        Check("Values.RecursiveNativeArrayTruth", () => {
            foreach (object value in new object[] { null, false, "", 0, 0L, 0m, 0d, Array.Empty<object>(), new object[] { false }, new object[] { new object[] { 0 } } }) Need(!Iv.Truth(value), "False variant");
            foreach (object value in new object[] { true, "false", " ", -1, -1L, 0.1m, double.NaN, 0f, new object[] { false, false }, new JArray() }) Need(Iv.Truth(value), "True variant");
        });
        Check("Values.NativeIntegerAndRequiredText", () => {
            Need(Iv.Int(1) && Iv.Int(1L) && Iv.Int(new JValue(1)) && !Iv.Int(true) && !Iv.Int("1") && !Iv.Int(1d), "Native integer types");
            Need(Iv.Required(" padded ") == " padded " && Iv.Nonempty(new JValue("text")), "No trimming");
            foreach (object value in new object[] { null, " ", false, 1 }) ValueReject(() => Iv.Required(value), "string");
            Need(Iv.S(D("Value", "text"), "Value") == "text" && Iv.T(new JValue("text")) == "text", "Text access");
        });
        Check("Values.OrdinalDictionaryAndFields", () => {
            var marker = new object(); var dictionary = Iv.D("Key", marker, "key", null);
            Need(dictionary.Count == 2 && ReferenceEquals(dictionary["Key"], marker), "Ordinal dictionary identity");
            Iv.Fields(D("Required", null), new[] { "Required", "Optional" }, new[] { "Required" });
            ValueReject(() => Iv.Fields(new object(), Array.Empty<string>(), Array.Empty<string>()), "object");
            ValueReject(() => Iv.Fields(D("required", null), new[] { "Required" }, new[] { "Required" }), "field");
            ValueReject(() => Iv.Fields(D("Required", null, "Extra", 1), new[] { "Required" }, new[] { "Required" }), "field");
        });
        Check("Values.PathResultIdentityAndMissingSeverity", () => {
            var marker = new object(); var dictionary = D("Value", marker, "Null", null);
            var resolved = Iv.Path(dictionary, "Value"); Need(resolved.HasResult() && ReferenceEquals(resolved.GetResult(), marker) && !resolved.Failure(), "Path result identity");
            Need(ReferenceEquals(Iv.Read(dictionary, "Value"), marker), "Read identity");
            foreach (string path in new[] { "Missing", "Null" }) { var missing = Iv.Path(dictionary, path, "Information"); Need(!missing.HasResult() && !missing.Failure() && missing.Entries.Any(e => e.Message == "No supplied path resolved: " + path), "Missing/null information"); }
        });
        Check("Values.PathGetterFailureCaptured", () => {
            var result = Iv.Path(new ThrowingValueCarrier(), "Value"); Need(result.Failure() && !result.HasResult(), "Critical getter failure");
        });
        Check("Values.AttachAndCloneOwnership", () => {
            var marker = D("Child", D("Value", 7)); var signal = Signal.Start("Values.Attach"); Iv.Attach(signal, marker);
            Need(signal.GetJacket() is Signal jacket && jacket.Name == signal.Name + ".Jacket" && ReferenceEquals(jacket.GetResult(), marker), "Jacket ownership/reference");
            var cloned = Iv.Clone(marker); Need(!ReferenceEquals(marker, cloned) && V.Json(marker) == V.Json(cloned), "Clone content and ownership");
        });
        Check("Values.PutNativeMutationAndMerge", () => {
            var marker = new object(); var host = D(); var operation = Signal.Start("Values.Put");
            Need(Iv.Put(operation, host, "Value", marker) && ReferenceEquals(host["Value"], marker), "Mutation result/identity");
        });
        Check("Values.JsonDepthChecksContainersBeforeSerialization", () => {
            Need(Iv.Json(D("Leaf", "text"), depth: 0).Contains("text"), "Scalar children exempt");
            ValueReject(() => Iv.Json(D("Child", D()), depth: 0), "JSON depth exceeds source limit");
            ValueReject(() => Iv.Json(new object[] { new object[] { "text" } }, depth: 0), "JSON depth exceeds source limit");
            Need(Iv.Json(D("Child", D()), depth: 1).Length > 0, "Inclusive depth");
        });
        Check("Values.ParseAndNormalizedEnvelope", () => {
            Need(Iv.Parse("{\"Value\":false}") is JObject, "JSON token parse");
            var usage = D("tokens", 2); var normalized = JObject.Parse(Iv.Normalized(" padded ", usage));
            Need((string)normalized["choices"][0]["message"]["content"] == " padded " && (int)normalized["usage"]["tokens"] == 2, "Envelope/order/usage");
            Need(JObject.Parse(Iv.Normalized("text"))["usage"] == null, "Absent usage");
        });
        Check("Values.HandleMissingCodexPathThrows", () => {
            ValueReject(() => Iv.Handle(Signal.Start("op"), D(), Signal.Start("item"), Signal.Start("conduction"), null, codex: true), "HandleMessage requires Plan.Path.");
        });
        foreach (bool codex in new[] { false, true })
        {
            Check("Values.HandleFormatOwnership." + codex, () => {
                var marker = D("Value", "original"); var formatted = D("Value", "formatted");
                var item = Signal.Start("Values.Item"); item.CreateGraph(); ((Graph)item.GetPointer()).RegisterResultAsSignal("Message", marker);
                var plan = D("Path", "*.#.Message.@", "Format", "Json"); var conduction = Signal.Start("Values.Conduction"); var op = Signal.Start("Values.Handle"); Signal message = null;
                var result = Iv.Handle(op, plan, item, conduction, (slot, activity, suppliedConduction, suppliedPlan, suppliedItem) => {
                    Need(slot == "Format" && activity == "Json" && ReferenceEquals(suppliedConduction, conduction) && ReferenceEquals(suppliedPlan, plan), "Delegate args");
                    Need(ReferenceEquals(suppliedItem.GetPointer(), item.GetPointer()) && suppliedItem.GetJacket() is Signal, "Graph/jacket identity");
                    message = (Signal)suppliedItem.GetJacket(); var reply = Signal.Start("Values.Reply"); reply.SetResult(formatted); return reply;
                }, codex: codex);
                Need(ReferenceEquals(op, result) && ReferenceEquals(result.GetResult(), formatted), "Operation/result identity");
                Need(ReferenceEquals(message.GetResult(), codex ? marker : formatted), "Codex avoids message result mutation");
            });
            Check("Values.HandleFormatterFailureOrNoResult." + codex, () => {
                foreach (bool fail in new[] { false, true }) {
                    var item = Signal.Start("Values.Item"); item.CreateGraph(); ((Graph)item.GetPointer()).RegisterResultAsSignal("Message", D("Value", "original"));
                    var result = Iv.Handle(Signal.Start("op"), D("Path", "*.#.Message.@", "Format", "Json"), item, Signal.Start("conduction"), (_, _, _, _, _) => { var reply = Signal.Start("reply"); if (fail) reply.LogMessage("Critical", "fixture-format-failure"); return reply; }, codex: codex);
                    Need(!result.HasResult() && result.Failure() == fail, "Failure/noresult propagation");
                }
            });
        }
        var origins = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name.StartsWith("SovereignTrust.Adapters.") || new[] { "SovereignTrust.Foundation", "SignalGraph", "Newtonsoft.Json" }.Contains(a.GetName().Name)).Select(a => new { Name = a.FullName, Path = a.Location, Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(a.Location))), ALC = AssemblyLoadContext.GetLoadContext(a).Name }).ToArray();
        File.WriteAllText(Path.Combine(Root, "result.json"), JsonSerializer.Serialize(new { Provider = "Values", Pass = Checks.Count - Bad, Fail = Bad, Total = Checks.Count, Checks, Origins = origins, RealProviderCalls = 0, RealCodexCLI = 0 }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("Values " + (Checks.Count - Bad) + "/" + Bad + "/" + Checks.Count); return Bad == 0 ? 0 : 1;
    }
}
