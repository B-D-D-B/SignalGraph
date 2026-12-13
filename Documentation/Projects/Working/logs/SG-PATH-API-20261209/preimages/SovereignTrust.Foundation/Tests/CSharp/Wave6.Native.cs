using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Newtonsoft.Json.Linq;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Adapters;
using SovereignTrust.Foundation.Classes.Adapters.Condenser;
using SovereignTrust.Foundation.Classes.Adapters.Storage;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Utilities.Adapters;
using SovereignTrust.Foundation.Wrappers.Adapters;
using V = SignalGraph.ValueData;

public static class Wave6Suite
{
    public sealed class Leaf : IAdapterInvoker
    {
        public int Calls, Constructs; public object Configuration;
        public string LastSlot, LastActivity; public object LastPlan; public Signal LastItem, LastConduction;
        public string VirtualPath => V.String(Configuration, "VirtualPath");
        public string Mode = "Value"; public int FailAt; public bool UseSupplied; public object Supplied;
        public readonly List<object> Plans = new();
        public Signal Construct(object config) { Constructs++; Configuration = config; return S(config); }
        public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
        {
            Calls++; LastSlot = slot; LastActivity = activity; LastPlan = plan; LastItem = item; LastConduction = conduction; Plans.Add(plan);
            if (Mode == "Throw") throw new InvalidOperationException("W6 pure leaf failure");
            if (Mode == "Null") return null;
            var signal = Signal.Start("Wave6.PureLeaf");
            if (Mode != "Missing") signal.SetResult(UseSupplied ? Supplied : Mode == "False" ? false : V.Dictionary("Marker", "pure", "Value", 0));
            if (Mode == "Failure" || FailAt == Calls) signal.LogMessage("Critical", "W6 controlled failure");
            return signal;
        }
    }
    public sealed class DistinctLeaf
    {
        public int Calls, One, Two, Named; public Signal Returned = S(); public bool Throws; public object Context;
        public Signal Invoke(object context) { One++; return Finish(context); }
        public Signal Invoke(object context, object plan) { Two++; return Finish(context); }
        public Signal SubmitCircuit(string circuit, object parameters) => Finish(circuit);
        public void Work() { throw new Exception("Named member must not be called directly"); }
        public Signal InvokeMethod(string name, object[] args) { Named++; Require(name == "Work"); return Finish(args); }
        Signal Finish(object context) { Calls++; Context = context; if (Throws) throw new InvalidOperationException("Distinct controlled throw"); return Returned; }
    }
    static Signal S(object value = null) { var s = Signal.Start("Wave6"); if (value != null) s.SetResult(value); return s; }
    static object D(params object[] pairs) => V.Dictionary(pairs);
    static void Require(bool value, string message = "Assertion failed") { if (!value) throw new InvalidOperationException(message); }
    static Conductor Owner()
    {
        var c = new Conductor { MetadataConverter = value => value as IDictionary };
        c.InitializeMappedAdapters(_ => typeof(Leaf), (_, _, _, _, _, _) => throw new InvalidOperationException("PS hybrid forbidden"), (value, _) => S(value));
        return c;
    }
    static Signal Item() { var s = S(); s.CreateGraph(); return s; }
    static (Signal Jacket, IDictionary Data) GraphFixture(object[] plans)
    {
        var data = (IDictionary)D("Plans", plans); var bottom = S(data); var middle = S(); middle.Jacket = bottom;
        var jacket = Item(); jacket.Jacket = middle; return (jacket, data);
    }
    static Signal AdapterItem(string slot)
    {
        var item = Item(); item.Jacket = D("VirtualPath", "Adapters.Mapped.Data.Pure." + slot, "FullType", "Wave6PureLeaf", "Kind", "Data", "Slot", slot); return item;
    }
    static readonly List<object> results = new();
    static string selectedFilter;
    static void Check(string id, Action action)
    {
        if (!string.IsNullOrEmpty(selectedFilter) && !id.StartsWith(selectedFilter, StringComparison.Ordinal)) return;
        try { action(); results.Add(D("Id", id, "Pass", true)); }
        catch (Exception error) { results.Add(D("Id", id, "Pass", false, "Error", error.ToString())); }
    }
    static string Family(string owner) => owner.Substring(6, owner.Length - 13);
    static Signal Route(Conductor c, string family, string activity, Leaf leaf, object plan = null)
    {
        var slot = family is "Data" or "Intelligence" or "Conduction" or "Session" or "Network" or "Queue" or "Satellite" ? "Probe.Sub" : "Probe";
        if (family == "Condenser") slot = "Probe";
        if (plan == null) plan = family == "Token" ? D("Path", "Probe.Value") : D("Container", "bucket", "Resource", "name");
        return c.InvokeFamily(family, slot, activity, S(), plan, S());
    }
    public static int Run(string receipt, string fixtures, bool deliberate) => Run(receipt, fixtures, deliberate, null);
    public static int Run(string receipt, string fixtures, bool deliberate, string filter)
    {
        if (File.Exists(receipt)) throw new IOException("Receipt collision");
        results.Clear();
        selectedFilter = deliberate ? null : filter;
        if (deliberate)
        {
            Check("W6.deliberate-expected-failure", () => Require(false, "deliberate propagation proof"));
            using var failure = new FileStream(receipt, FileMode.CreateNew, FileAccess.Write);
            var bytes = Encoding.UTF8.GetBytes(V.Json(D("Pass", 0, "Fail", 1, "Total", 1, "Checks", results.ToArray(), "Core", typeof(Conductor).Assembly.Location), true));
            failure.Write(bytes); Console.WriteLine("Pass=0 Fail=1 Total=1 deliberate"); return 1;
        }
        var data = JObject.Parse(File.ReadAllText(fixtures));
        var coverage = (JArray)data["Coverage"];
        Check("W6.accounting.28owners103IDs", () => Require(coverage.Count == 103 && coverage.Select(r => (string)r["CaseId"]).Distinct().Count() == 103 && (int)data["OwnerCount"] == 28));
        foreach (var row in coverage)
        {
            var id = (string)row["CaseId"]; var owner = (string)row["Owner"]; var activity = (string)row["Activity"];
            if (owner.StartsWith("Mapped"))
            {
                var family = Family(owner);
                Check("W6." + id + ".route", () =>
                {
                    var c = Owner(); var leaf = new Leaf(); c.GetFamily(family).RegisterAdapter(leaf, "Probe");
                    var r = Route(c, family, activity, leaf);
                    Require(!r.Failure() && leaf.Calls == 1, "Declared label did not reach controlled leaf");
                    Require(leaf.LastActivity == (family == "Token" ? "Get" : activity));
                    Require(leaf.LastItem != null && leaf.LastConduction != null);
                });
                Check("W6." + id + ".result-shape", () =>
                {
                    var c = Owner(); var leaf = new Leaf { Mode = "False" }; c.GetFamily(family).RegisterAdapter(leaf, "Probe");
                    var r = Route(c, family, activity, leaf);
                    Require(!r.Failure()); Require(family == "Conduction" ? !r.HasResult() : r.HasResult() && r.Result is false, "False/result-presence family contract");
                    leaf.Mode = "Failure"; r = Route(c, family, activity, leaf);
                    Require(r.Failure()); Require(r.HasResult() == (family is "Data" or "Satellite"), "Failure payload family contract");
                });
            }
            else Check("W6." + id + ".owner-route", () =>
            {
                var c = Owner(); var node = c.GetFamily("Condenser").Graph.Grid[owner];
                Require(node.Result.GetType().Assembly == typeof(Conductor).Assembly, "Builtin fell back to PS");
            });
        }
        foreach (var family in new[] { "Storage", "Conduction", "Data", "Intelligence", "Network", "Queue", "Satellite", "Session", "Token", "Utility" })
        {
            Check("W6.family." + family + ".reject-before-leaf", () =>
            {
                var c = Owner(); var leaf = new Leaf(); c.GetFamily(family).RegisterAdapter(leaf, "Probe");
                Require(Route(c, family, "INVALID", leaf).Failure() && leaf.Calls == 0);
                Require(c.InvokeFamily(family, "Absent", "INVALID", S(), D(), S()).Failure() && leaf.Calls == 0);
            });
            Check("W6.family." + family + ".live-identities-and-result-variants", () =>
            {
                var c = Owner(); var leaf = new Leaf { UseSupplied = true }; c.GetFamily(family).RegisterAdapter(leaf, "Probe");
                var conduction = S(); var item = S(); var plan = family == "Token" ? D("Path", "Probe.Value") : D("Container", "box", "Resource", "value");
                var slot = family is "Conduction" or "Data" or "Intelligence" or "Network" or "Queue" or "Satellite" or "Session" ? "Probe.Sub" : "Probe";
                var activity = family switch { "Conduction" => "ST", "Data" => "wRiTe", "Intelligence" => "sEnDmEsSaGe", "Network" => "SendMessage", "Queue" => "ReadBatch", "Satellite" => "EmitSignal", "Session" => "RequestOrRegister", "Token" => "Get", "Utility" => "Resize", _ => "Read" };
                Signal Invoke() => c.InvokeFamily(family, slot, activity, conduction, plan, item);
                foreach (var value in new object[] { 0, "", null })
                {
                    leaf.Supplied = value; var r = Invoke(); Require(!r.Failure());
                    Require(r.HasResult() == (family != "Conduction" && value != null)); if (r.HasResult()) Require(Equals(r.Result, value));
                    Require(ReferenceEquals(leaf.LastItem, item) && ReferenceEquals(leaf.LastConduction, conduction));
                    Require(family == "Token" ? V.String(leaf.LastPlan, "Path") == "Probe.Value" : ReferenceEquals(leaf.LastPlan, plan));
                    Require(leaf.LastSlot == (family == "Token" ? null : slot));
                    Require(leaf.LastActivity == (family == "Data" ? "Write" : family == "Intelligence" ? "SendMessage" : activity));
                }
                var nested = S(false); leaf.Supplied = nested; var result = Invoke(); Require(!result.Failure());
                if (family == "Conduction") Require(!result.HasResult());
                else if (family is "Data" or "Network" or "Session") Require(result.Result is false);
                else Require(ReferenceEquals(result.Result, nested));
                leaf.Mode = "Missing"; result = Invoke(); Require(!result.Failure() && !result.HasResult());
                foreach (var mode in new[] { "Null", "Throw" }) { leaf.Mode = mode; result = Invoke(); Require(result.Failure() && !result.HasResult(), "Native typed boundary must not manufacture success from null/throw"); }
            });
        }
        foreach (var value in new object[] { (sbyte)0, (byte)0, (short)0, (ushort)0, 0, 0U, 0L, 0UL, 0F, 0D, 0M, 0.02D })
            Check("W6.Sleep.numeric." + value.GetType().Name + "." + value, () =>
            {
                var c = Owner(); var r = c.InvokeFamily("Condenser", "Conduction", "Sleep", S(), D("Config", D("Duration", value)), S());
                Require(!r.Failure() && r.HasResult()); var actual = Convert.ToDouble(Paths.Read(r.Result, "ActualDuration"));
                Require(Paths.Read(r.Result, "Matched") is bool match && match == (Math.Abs(actual - Convert.ToDouble(value)) <= .1));
            });
        foreach (var value in new object[] { "0", false, -1, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            Check("W6.Sleep.reject." + value.GetType().Name + "." + value, () => Require(new ConductionCondenser(Owner()).Invoke("Conduction", "Sleep", S(), D("Config", D("Duration", value)), S()).Failure()));
        Check("W6.Sleep.missing", () => Require(new ConductionCondenser(Owner()).Invoke("Conduction", "Sleep", S(), D(), S()).Failure()));
        Check("W6.Sleep.explicit-null", () => { var r = new ConductionCondenser(Owner()).Invoke("Conduction", "Sleep", S(), D("Config", D("Duration", null)), S()); Require(r.Failure() && !r.HasResult()); });
        Check("W6.Sleep.delay-exception", () => Require(new ConductionCondenser(Owner()).Invoke("Conduction", "Sleep", S(), D("Config", D("Duration", double.MaxValue)), S()).Failure()));
        Check("W6.ST.forward-drops-result-and-retries-failure", () =>
        {
            var c = Owner(); var leaf = new Leaf(); c.GetFamily("Conduction").RegisterAdapter(leaf, "ST");
            var r = c.InvokeFamily("Condenser", "Conduction", "ST", S(), D(), S()); Require(!r.Failure() && !r.HasResult() && leaf.Calls == 1);
            leaf.Mode = "Failure"; leaf.Calls = 0; r = c.InvokeFamily("Condenser", "Conduction", "ST", S(), D(), S()); Require(r.Failure() && !r.HasResult() && leaf.Calls == 2);
        });
        foreach (var count in new[] { 0, 1, 2 })
            Check("W6.Conduit.serial." + count, () =>
            {
                var c = Owner(); var leaf = new Leaf(); c.GetFamily("Storage").RegisterAdapter(leaf, "Probe");
                var source = (Graph)Graph.Start("Source", S(), true).Result;
                for (var i = 0; i < count; i++) source.RegisterResultAsSignal("Key" + i, D("Index", i));
                var item = Item(); ((Graph)item.Pointer).RegisterResultAsSignal("Source", source);
                var p = D("Name", "Serial", "ForEachPath", "*.#.Source.@", "ForEachAdapter", "Storage.Probe", "ForEachActivity", "Read", "Config", D("ResultDetail", true));
                var before = V.Json(p); var r = c.InvokeFamily("Condenser", "Conduit", "Process", S(), p, item);
                Require(!r.Failure() && leaf.Calls == count, "serial dispatch/cardinality");
                Require(Convert.ToInt32(Paths.Read(r.Result, "CompletedCount")) == count && V.Items(Paths.Read(r.Result, "Items")).Length == count);
                Require(V.Json(p) == before, "source plan mutated");
            });
        Check("W6.Conduit.failed-child-stops", () =>
        {
            var c = Owner(); var leaf = new Leaf { FailAt = 1 }; c.GetFamily("Storage").RegisterAdapter(leaf, "Probe");
            var source = (Graph)Graph.Start("Source", S(), true).Result; source.RegisterResultAsSignal("A", D()); source.RegisterResultAsSignal("B", D());
            var item = Item(); ((Graph)item.Pointer).RegisterResultAsSignal("Source", source);
            var r = c.InvokeFamily("Condenser", "Conduit", "Process", S(), D("ForEachPath", "*.#.Source.@", "ForEachAdapter", "Storage.Probe", "ForEachActivity", "Read"), item);
            Require(r.Failure() && leaf.Calls == 1);
        });
        Check("W6.Conduit.Graph.native-nested-result", () =>
        {
            var c = Owner(); var item = Item(); ((Graph)item.Pointer).RegisterResultAsSignal("Rows", new object[] { D("Name", "A"), D("Name", "B") });
            var r = c.InvokeFamily("Condenser", "Conduit", "Graph", S(), D("Name", "Graph", "Path", "*.#.Rows.@"), item);
            Require(!r.Failure() && r.Result is Signal built && built.Result is Graph graph && graph.Grid.Count == 2);
        });
        foreach (var count in new[] { 0, 1, 2 })
        Check("W6.Conduit.Graph.cardinality-identity." + count, () =>
        {
            var c = Owner(); var rows = Enumerable.Range(0, count).Select(i => D("Name", i == 0 ? "B" : "A")).ToArray(); var item = S(rows);
            var r = c.InvokeFamily("Condenser", "Conduit", "Graph", S(), D("Name", "Builder", "Path", "@"), item);
            Require(!r.Failure() && r.Result is Signal builder && builder.Result is Graph);
            var graph = (Graph)((Signal)r.Result).Result; Require(graph.Grid.Count == count && string.Join(",", graph.Grid.Keys.Cast<string>()) == (count == 0 ? "" : count == 1 ? "B" : "B,A"));
            if (count > 0) Require(ReferenceEquals(graph.Grid["B"].Jacket is Signal jacket ? jacket.Result : null, rows[0]));
        });
        foreach (var missing in new[] { "Path", "Id" })
        Check("W6.Conduit.Graph.missing-" + missing, () =>
        {
            var c = Owner(); var item = S(new object[] { missing == "Id" ? D("Other", "NoName") : D("Name", "B") });
            var r = c.InvokeFamily("Condenser", "Conduit", "Graph", S(), D("Name", "Builder", "Path", missing == "Path" ? "Absent" : "@"), item); Require(r.Failure() && !r.HasResult());
        });
        foreach (var mode in new[] { "Failure", "Null", "Throw" })
        Check("W6.Conduit.child-" + mode + "-no-later", () =>
        {
            var c = Owner(); var leaf = new Leaf { Mode = mode }; c.GetFamily("Storage").RegisterAdapter(leaf, "Probe");
            var source = (Graph)Graph.Start("Source", S(), true).Result; source.RegisterResultAsSignal("A", D()); source.RegisterResultAsSignal("B", D());
            var item = Item(); ((Graph)item.Pointer).RegisterResultAsSignal("Source", source);
            var r = c.InvokeFamily("Condenser", "Conduit", "Process", S(), D("ForEachPath", "*.#.Source.@", "ForEachAdapter", "Storage.Probe", "ForEachActivity", "Read"), item);
            Require(r.Failure() && !r.HasResult() && leaf.Calls == 1);
        });
        foreach (var detail in new object[] { "true", 1, null })
        Check("W6.Conduit.reject-detail-type." + (detail?.GetType().Name ?? "null"), () =>
        {
            var c = Owner(); var leaf = new Leaf(); c.GetFamily("Storage").RegisterAdapter(leaf, "Probe");
            Require(c.InvokeFamily("Condenser", "Conduit", "Process", S(), D("Config", D("ResultDetail", detail)), Item()).Failure() && leaf.Calls == 0);
        });
        foreach (var parallel in new object[] { "true", 1, true })
        Check("W6.Conduit.reject-detail-parallel." + parallel.GetType().Name, () =>
        {
            var c = Owner(); Require(c.InvokeFamily("Condenser", "Conduit", "Process", S(), D("Config", D("ResultDetail", true), "SupportParallelism", parallel), Item()).Failure());
        });
        foreach (var parallel in new[] { false, true })
        Check("W6.Conduit.one-item-clone-default." + parallel, () =>
        {
            var c = Owner(); var leaf = new Leaf(); c.GetFamily("Storage").RegisterAdapter(leaf, "Probe");
            var source = (Graph)Graph.Start("Source", S(), true).Result; var child = S(); source.RegisterSignal("Only", child);
            var item = Item(); ((Graph)item.Pointer).RegisterResultAsSignal("Source", source);
            var p = D("Name", "Only", "ForEachPath", "*.#.Source.@", "ForEachAdapter", "Storage.Probe", "ForEachActivity", "Read", "SupportParallelism", parallel, "Config", D("ResultDetail", false));
            var before = V.Json(p); var r = c.InvokeFamily("Condenser", "Conduit", "Process", S(), p, item);
            Require(!r.Failure() && leaf.Calls == 1 && ReferenceEquals(leaf.LastItem, child));
            Require(r.Result is Signal selected && ReferenceEquals(selected.GetResult(true), source), "No-detail result must retain selected source Signal nesting and original Graph identity");
            Require(!ReferenceEquals(leaf.LastPlan, p) && V.String(leaf.LastPlan, "Adapter") == "Storage.Probe" && V.Json(p) == before);
        });
        Check("W6.Conduit.child-plan-override", () =>
        {
            var c = Owner(); var leaf = new Leaf(); c.GetFamily("Storage").RegisterAdapter(leaf, "Probe"); var supplied = D("Marker", "child");
            var source = (Graph)Graph.Start("Source", S(), true).Result; var child = S(supplied); source.RegisterSignal("Only", child);
            var item = Item(); ((Graph)item.Pointer).RegisterResultAsSignal("Source", source);
            Require(!c.InvokeFamily("Condenser", "Conduit", "Process", S(), D("ForEachPath", "*.#.Source.@", "ForEachAdapter", "Storage.Probe", "ForEachActivity", "Read"), item).Failure());
            Require(ReferenceEquals(leaf.LastPlan, supplied));
        });
        foreach (var count in new[] { 0, 2, 1 })
        Check("W6.Conduit.native-trace-callback-placement." + count, () =>
        {
            var c = Owner(); var leaf = new Leaf(); c.GetFamily("Storage").RegisterAdapter(leaf, "Probe"); var checks = 0;
            c.SerialLifecycle = (action, request) => { Require(action == "ConduitTraceAssert" && Paths.Read(request, "Value") is bool); checks++; Require(leaf.Calls == 0); if ((bool)Paths.Read(request, "Value")) throw new InvalidOperationException("ST_TRACE_PARALLEL_UNSUPPORTED"); return null; };
            var source = (Graph)Graph.Start("Source", S(), true).Result; for (var i = 0; i < count; i++) source.RegisterSignal("Key" + i, S()); var item = Item(); ((Graph)item.Pointer).RegisterResultAsSignal("Source", source);
            var r = c.InvokeFamily("Condenser", "Conduit", "Process", S(), D("ForEachPath", "*.#.Source.@", "ForEachAdapter", "Storage.Probe", "ForEachActivity", "Read", "SupportParallelism", true), item);
            Require(checks == 1 && (count == 1 ? !r.Failure() && leaf.Calls == 1 : r.Failure() && leaf.Calls == 0));
        });
        Check("W6.reserved.Memory.Persist", () => { var c = Owner(); Require(!c.InvokeFamily("Condenser", "Memory", "Persist", S(), D(), Item()).Failure()); Require(c.DispatchCount == 1); });
        Check("W6.reserved.Plan.InvokePlan", () => { var c = Owner(); var r = c.InvokeFamily("Condenser", "Plan", "InvokePlan", S(), D(), Item()); Require(!r.Failure() && !r.HasResult()); });
        Check("W6.Format.JsonArray.targeted", () =>
        {
            var c = Owner(); var item = S(); item.Jacket = S(new[] { "[false,0]", "[]", "null" });
            var r = c.InvokeFamily("Condenser", "Format", "JsonArray", S(), D("Format", "JsonArray"), item);
            var array = V.Items(r.Result); Require(!r.Failure() && array.Length == 3 && array[0] is false && Convert.ToInt32(array[1]) == 0 && array[2] == null);
        });
        foreach (var shape in new[] { "Null", "Empty", "Single", "Multiple", "Nested" })
        Check("W6.Format.JsonArray.source-shape." + shape, () =>
        {
            var c = Owner(); object content = shape switch { "Null" => null, "Empty" => Array.Empty<string>(), "Single" => new[] { "[false]" }, "Multiple" => new[] { "[false]", "[0]" }, _ => new[] { "[[false,0]]" } };
            var item = S(); item.Jacket = S(content);
            var r = c.InvokeFamily("Condenser", "Format", "JsonArray", S(), D("Format", "JsonArray"), item);
            if (shape == "Null") { Require(r.Failure() && !r.HasResult(), "Source null throws mandatory Path binder error; native reports failed capability without exact CLR exception parity"); return; }
            var values = V.Items(r.Result); var count = shape == "Empty" ? 0 : shape == "Single" ? 1 : 2;
            Require(!r.Failure() && r.HasResult() && r.Result is object[] && values.Length == count, "Source typed accumulation/cardinality");
            if (count > 0) Require(values[0] is false); if (count > 1) Require(Convert.ToInt32(values[1]) == 0);
        });
        Check("W6.Token.Parse.targeted", () => { var c = Owner(); var r = c.InvokeFamily("Condenser", "Token", "Parse", S(), D(), S("Dynamic.Equals(0,1)")); Require(!r.Failure() && r.Result is false); });
        foreach (var value in new object[] { false, 0, "", null })
        Check("W6.Token.Parse.typed." + (value?.GetType().Name ?? "null"), () =>
        {
            var c = Owner(); var leaf = new Leaf { UseSupplied = true, Supplied = value }; c.GetFamily("Token").RegisterAdapter(leaf, "Probe");
            var item = S("Probe.FromItem"); item.Jacket = S("Probe.FromJacket");
            var r = c.InvokeFamily("Condenser", "Token", "Parse", S(), D(), item);
            Require(!r.Failure() && r.HasResult() == (value != null) && Equals(r.Result, value) && leaf.Calls == 1);
            Require(V.String(leaf.LastPlan, "Path") == "Probe.FromItem" && ReferenceEquals(leaf.LastItem, item));
        });
        Check("W6.Token.Parse.missing-and-jacket", () =>
        {
            var c = Owner(); var leaf = new Leaf { Mode = "Missing" }; c.GetFamily("Token").RegisterAdapter(leaf, "Probe"); var item = S(); item.Jacket = S("Probe.FromJacket");
            var r = c.InvokeFamily("Condenser", "Token", "Parse", S(), D(), item);
            Require(!r.Failure() && !r.HasResult() && leaf.Calls == 1 && V.String(leaf.LastPlan, "Path") == "Probe.FromJacket");
            Require(c.InvokeFamily("Condenser", "Token", "INVALID", S(), D(), item).Failure() && leaf.Calls == 1);
        });
        Check("W6.Token.Parse.source-does-not-merge-leaf-failure", () =>
        {
            var c = Owner(); var leaf = new Leaf { Mode = "Failure", UseSupplied = true, Supplied = "value" }; c.GetFamily("Token").RegisterAdapter(leaf, "Probe");
            var r = c.InvokeFamily("Condenser", "Token", "Parse", S(), D(), S("Probe.FromItem"));
            Require(!r.Failure() && !r.HasResult() && leaf.Calls == 1, "Frozen TokenCondenser does not merge the failed delegated mapped receipt; Token family removes its failure payload");
        });
        Check("W6.Token.strict-generic-Evaluate-still-rejects-failure", () =>
        {
            var c = Owner(); var leaf = new Leaf { Mode = "Failure" }; c.GetFamily("Token").RegisterAdapter(leaf, "Probe"); var threw = false;
            try { SovereignTrust.Foundation.Utilities.Adapters.Token.TokenFunctions.Evaluate("Probe.Path", c, S(), S(), D()); } catch (InvalidOperationException) { threw = true; }
            Require(threw && leaf.Calls == 1);
        });
        foreach (var id in new[] { "empty", "null", "single-array", "multiple-array", "object", "multiple-inputs", "nested-array-one-level" })
        Check("W6.Format.R02-retained." + id, () =>
        {
            object input = id switch { "empty" => "[]", "null" => "null", "single-array" => "[1]", "multiple-array" => "[1,2]", "object" => "{\"a\":true}", "multiple-inputs" => new object[] { "[1,2]", "{\"a\":true}", "[]", "[3]" }, _ => "[[1],[2,3]]" };
            var before = V.Json(input); var c = Owner(); var item = S(); item.Jacket = S(input);
            var r = c.InvokeFamily("Condenser", "Format", "JsonArray", S(), D("Format", "JsonArray"), item); var values = V.Items(r.Result);
            Require(!r.Failure() && r.HasResult() && r.Result is object[] && V.Json(input) == before);
            Require(values.Length == (id == "empty" ? 0 : id is "null" or "single-array" or "object" ? 1 : id == "multiple-inputs" ? 4 : 2));
            if (id == "null") Require(values[0] == null);
            if (id == "object") Require(Paths.Read(values[0], "a") is true);
            if (id == "nested-array-one-level") Require(V.Items(values[0]).Length == 1 && V.Items(values[1]).Length == 2);
        });
        Check("W6.Memory.Generate.failure-no-later-sentinel", () =>
        {
            var c = Owner(); var leaf = new Leaf { FailAt = 1 }; c.GetFamily("Storage").RegisterAdapter(leaf, "Probe");
            var phase = D("Name", "Phase", "Steps", new object[] { D("Name", "First", "Adapter", "Storage.Probe", "Activity", "Read", "ExitAfterAdapter", true), D("Name", "Never", "Adapter", "Storage.Probe", "Activity", "Read", "ExitAfterAdapter", true) });
            var before = V.Json(phase); var r = c.InvokeFamily("Condenser", "Memory", "Generate", S(), phase, Item());
            Require(r.Failure() && leaf.Calls == 1 && V.Json(phase) == before);
        });
        foreach (var route in new[] { "Sleep", "Process", "Graph" })
        Check("W6.Memory.Generate.affected-native-" + route, () =>
        {
            var c = Owner(); var leaf = new Leaf(); c.GetFamily("Storage").RegisterAdapter(leaf, "Probe"); var item = Item();
            var source = (Graph)Graph.Start("Source", S(), true).Result; source.RegisterSignal("Only", S()); ((Graph)item.Pointer).RegisterResultAsSignal("Source", source);
            ((Graph)item.Pointer).RegisterResultAsSignal("Rows", new object[] { D("Name", "A") });
            var step = D("Name", "Affected", "Adapter", route == "Sleep" ? "Condenser.Conduction" : "Condenser.Conduit", "Activity", route, "ExitAfterAdapter", true, "Config", D("Duration", 0), "ForEachPath", "*.#.Source.@", "ForEachAdapter", "Storage.Probe", "ForEachActivity", "Read", "Path", "*.#.Rows.@");
            var phase = D("Name", "Phase", "Steps", new object[] { step }); var before = V.Json(phase);
            var r = c.InvokeFamily("Condenser", "Memory", "Generate", S(), phase, item);
            Require(!r.Failure() && V.Json(phase) == before && leaf.Calls == (route == "Process" ? 1 : 0));
        });
        Check("W6.Storage.private-real-roundtrip-cleanup", () =>
        {
            var root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(receipt)), "local-" + Path.GetFileNameWithoutExtension(receipt));
            Require(!Directory.Exists(root) && !File.Exists(root), "Private root was not absent");
            Directory.CreateDirectory(root); var path = Path.Combine(root, "value.json");
            try
            {
                var c = Owner(); var storage = new Storage_EmbeddedFileSystem();
                Require(!storage.Construct(D("Addresses", new[] { root })).Failure()); c.GetFamily("Storage").RegisterAdapter(storage, "Local");
                var p = D("VirtualPath", "value.json", "Config", D("VirtualPath", "value.json", "Content", D("Flag", false, "Count", 0)));
                Require(!c.InvokeFamily("Storage", "Local", "Write", S(), p, S()).Failure() && File.Exists(path));
                var read = c.InvokeFamily("Storage", "Local", "Read", S(), D("VirtualPath", "value.json", "Config", D("VirtualPath", "value.json")), S());
                Require(!read.Failure() && read.HasResult()); var value = V.Parse(V.Text(read.Result)); Require(Paths.Read(value, "Flag") is false && Convert.ToInt32(Paths.Read(value, "Count")) == 0);
                Require(!c.InvokeFamily("Storage", "Local", "Delete", S(), D("VirtualPath", "value.json", "Config", D("VirtualPath", "value.json")), S()).Failure() && !File.Exists(path));
            }
            finally { if (File.Exists(path)) File.Delete(path); Directory.Delete(root, false); }
        });
        foreach (var slot in (JArray)data["Slots"])
        {
            var id = (string)slot["Id"]; var family = (string)slot["Family"]; var jacket = V.FromToken(slot["Jacket"]);
            Check("W6.ResourceRoutes." + id, () =>
            {
                var before = V.Json(jacket); var r = ResourceRouteResolver.Normalize(jacket, family);
                Require(!r.Failure() && r.HasResult()); Require(V.Json(jacket) == before);
                Require(!ResourceRouteResolver.Normalize(r.Result, family, false, true).Failure());
                var bad = V.Clone(jacket); Paths.Write(bad, "SchemaVersion", "2"); Require(ResourceRouteResolver.Normalize(bad, family).Failure());
            });
        }
        Check("W6.ResourceRoutes.wrong-case", () => Require(ResourceRouteResolver.Normalize(D("schemaVersion", 2, "Routes", new object[0]), "AzureSql").Failure()));
        Check("W6.ResourceRoutes.legacy-same-reference", () => { var p = D("Addresses", new[] { "fixture" }, "Resource", "db"); Require(ReferenceEquals(ResourceRouteResolver.Normalize(p, "AzureSql").Result, p)); });
        Check("W6.Fab.normalize-before-hydrate-before-Construct", () =>
        {
            var c = Owner(); var calls = 0;
            // A new owner supplies its accepted registration-time hydration callback.
            c = new Conductor { MetadataConverter = v => v as IDictionary };
            c.InitializeMappedAdapters(_ => typeof(Leaf), (_, _, _, _, _, _) => throw new Exception("hybrid forbidden"), (config, _) => { calls++; Require(Paths.Read(config, "SchemaVersion") == null && V.Items(Paths.Read(config, "Addresses")).Length == 1); return S(config); });
            var jacket = (IDictionary)V.FromToken(((JArray)data["Slots"])[3]["Jacket"]);
            jacket["VirtualPath"] = "Adapters.Mapped.Data.AzureSql.Probe"; jacket["FullType"] = "Wave6PureLeaf";
            Require(!c.Fab.Register(jacket, S()).Failure()); var resolved = c.Resolve("Data.Probe");
            Require(!resolved.Failure() && calls == 1 && resolved.Result is Leaf leaf && leaf.Constructs == 1);
        });
        foreach (var shape in new[] { "Scalar", "List", "CallbackList" })
        Check("W6.Fab.reject-invalid-shape." + shape, () =>
        {
            var c = new Conductor { MetadataConverter = v => v as IDictionary }; var calls = 0; var instances = new List<Leaf>();
            c.InitializeMappedAdapters(_ => typeof(Leaf), null, (config, _) => { calls++; Paths.Write(config, "Addresses", new List<object> { "https://fixture.invalid/invalid-callback" }); return S(config); });
            var jacket = (IDictionary)V.FromToken(((JArray)data["Slots"])[3]["Jacket"]);
            jacket["VirtualPath"] = "Adapters.Mapped.Data.AzureSql.Probe"; jacket["FullType"] = "Wave6PureLeaf";
            if (shape == "Scalar") jacket["Routes"] = V.Items(jacket["Routes"])[0];
            if (shape == "List") jacket["Routes"] = new List<object>(V.Items(jacket["Routes"]));
            var registered = c.Fab.Register(jacket, S());
            if (shape != "CallbackList") { Require(registered.Failure() && calls == 0 && c.GetRegistration("Data.Probe") == null); return; }
            Require(!registered.Failure()); var resolved = c.Resolve("Data.Probe");
            Require(resolved.Failure() && calls == 1 && c.GetRegistration("Data.Probe").Instance == null);
        });
        Check("W6.source.InvokeOld.empty", () => { var family = new MappedCondenserAdapter(new Conductor()); var r = family.InvokeOld(D(), D()); Require(!r.Failure() && !r.HasResult()); });
        Check("W6.source.InvokeOld.unwrap-and-context", () =>
        {
            var family = new MappedCondenserAdapter(new Conductor()); var leaf = new DistinctLeaf { Returned = S(S(false)) }; family.RegisterAdapter(leaf, "First");
            var context = D("Context", 1); var r = family.InvokeOld(context, D("Unused", true));
            Require(!r.Failure() && r.Result is false && leaf.One == 1 && leaf.Two == 0 && ReferenceEquals(leaf.Context, context));
        });
        Check("W6.source.InvokeOld.success-no-result-stops", () =>
        {
            var family = new MappedCondenserAdapter(new Conductor()); var first = new DistinctLeaf(); var second = new DistinctLeaf { Returned = S("later") };
            family.RegisterAdapter(first, "First"); family.RegisterAdapter(second, "Second"); var r = family.InvokeOld(D(), D()); Require(!r.HasResult() && first.Calls == 1 && second.Calls == 0);
        });
        Check("W6.source.InvokeOld.failure-sticky-result", () =>
        {
            var family = new MappedCondenserAdapter(new Conductor()); var failure = S(); failure.LogMessage("Critical", "first");
            family.RegisterAdapter(new DistinctLeaf { Returned = failure }, "First"); family.RegisterAdapter(new DistinctLeaf { Returned = S(false) }, "Second");
            var r = family.InvokeOld(D(), D()); Require(r.Failure() && r.Result is false && family.Signal.Failure());
        });
        Check("W6.source.InvokeOld.arity-throws-no-later", () =>
        {
            var family = new MappedCondenserAdapter(new Conductor()); var wrong = new Leaf(); var later = new DistinctLeaf();
            family.RegisterAdapter(wrong, "First"); family.RegisterAdapter(later, "Second"); var threw = false;
            try { family.InvokeOld(D(), D()); } catch (MissingMethodException) { threw = true; }
            Require(threw && wrong.Calls == 0 && later.Calls == 0);
        });
        Check("W6.source.UtilityMethod.empty", () => { var r = new MappedUtilityAdapter(new Conductor()).InvokeAdapterMethod("Work", Array.Empty<object>()); Require(!r.Failure() && !r.HasResult()); });
        Check("W6.source.UtilityMethod.bridge-and-one-level", () =>
        {
            var family = new MappedUtilityAdapter(new Conductor()); var inner = S(false); var leaf = new DistinctLeaf { Returned = S(inner) }; family.RegisterAdapter(leaf, "First");
            var r = family.InvokeAdapterMethod("Work", new object[] { 1 }); Require(!r.Failure() && ReferenceEquals(r.Result, inner) && leaf.Named == 1);
        });
        Check("W6.source.UtilityMethod.failure-sticky", () =>
        {
            var family = new MappedUtilityAdapter(new Conductor()); var failed = S(); failed.LogMessage("Critical", "failed");
            family.RegisterAdapter(new DistinctLeaf { Returned = failed }, "First"); family.RegisterAdapter(new DistinctLeaf { Returned = S(false) }, "Second");
            var r = family.InvokeAdapterMethod("Work", Array.Empty<object>()); Require(r.Failure() && r.Result is false && family.Signal.Failure());
        });
        Check("W6.source.Token.Direct.failed-capability", () => { var c = Owner(); var r = ((MappedTokenAdapter)c.GetFamily("Token")).Invoke("Dynamic.Equals(0,1)"); Require(r.Failure() && !r.HasResult() && c.DispatchCount == 0); });
        Check("W6.source.Token.Read-Get-discrepancy", () => { var c = Owner(); var leaf = new Leaf(); c.GetFamily("Token").RegisterAdapter(leaf, "Probe"); Require(!Route(c, "Token", "Read", leaf).Failure() && leaf.LastActivity == "Get"); });
        Check("W6.source.Network3.failed-capability", () => { var c = Owner(); var threw = false; try { ((MappedNetworkAdapter)c.GetFamily("Network")).Invoke("Probe", D(), D()); } catch (NotSupportedException) { threw = true; } Require(threw && c.DispatchCount == 0); });
        Check("W6.source.UtilityWithPlan.failed-capability", () => { var c = Owner(); var threw = false; try { ((MappedUtilityAdapter)c.GetFamily("Utility")).InvokeWithPlan("Probe", D(), D()); } catch (NotSupportedException) { threw = true; } Require(threw && c.DispatchCount == 0); });
        Check("W6.source.recursive-context-exclusions", () =>
        {
            var c = Owner(); var count = 0; try { ((MappedStorageAdapter)c.GetFamily("Storage")).Invoke(D()); } catch (NotSupportedException) { count++; }
            try { ((MappedUtilityAdapter)c.GetFamily("Utility")).Invoke("Probe", D()); } catch (NotSupportedException) { count++; } Require(count == 2 && c.DispatchCount == 0);
        });
        Check("W6.source.empty-Conduit-Quantum-inventories", () =>
        {
            var conduit = new MappedConduitAdapter(new Conductor()); var quantum = new MappedQuantumAdapter(new Conductor());
            Require(conduit.Invoke(D(), D()).Success() && !conduit.Invoke(D(), D()).HasResult()); Require(quantum.SubmitQuantumJob("circuit", D()).Success() && !quantum.SubmitQuantumJob("circuit", D()).HasResult());
        });
        Check("W6.source.Conduit.unwrap-control-and-throw", () =>
        {
            var c = new Conductor(); var family = new MappedConduitAdapter(c); var nested = S(false); var leaf = new DistinctLeaf { Returned = S(nested) }; family.RegisterAdapter(leaf, "First");
            var r = family.Invoke(D(), D()); Require(!r.Failure() && r.Result is false && leaf.Two == 1);
            leaf.Returned = S(); leaf.Returned.LogMessage("Critical", "controlled"); r = family.Invoke(D(), D()); Require(r.Failure() && family.Signal.Failure());
            leaf.Throws = true; var escaped = false; try { family.Invoke(D(), D()); } catch (InvalidOperationException) { escaped = true; } Require(escaped);
        });
        Check("W6.source.Quantum.raw-provider-one-level-and-throw", () =>
        {
            var c = new Conductor(); var family = new MappedQuantumAdapter(c); var nested = S(false); var leaf = new DistinctLeaf { Returned = S(nested) };
            family.Graph.RegisterResultAsSignal("Raw", leaf); Require(c.GetRegistration("Quantum.Raw") == null);
            var r = family.SubmitQuantumJob("circuit", D()); Require(!r.Failure() && ReferenceEquals(r.Result, nested) && leaf.Calls == 1);
            leaf.Returned = S(); leaf.Returned.LogMessage("Critical", "controlled"); r = family.SubmitQuantumJob("circuit", D()); Require(r.Failure() && family.Signal.Failure());
            leaf.Throws = true; var escaped = false; try { family.SubmitQuantumJob("circuit", D()); } catch (InvalidOperationException) { escaped = true; } Require(escaped);
        });
        Check("W6.Graph.path-empty-and-Old-result-contract", () =>
        {
            var c = Owner(); var graph = (GraphCondenser)c.GetFamily("Condenser").Graph.Grid["GraphCondenser"].Result; var fixture = GraphFixture(Array.Empty<object>());
            var r = graph.InvokeFromPlanPath("%.%.%.@.Plans", fixture.Jacket); Require(!r.Failure() && ReferenceEquals(r.Result, fixture.Jacket));
            var old = graph.InvokeFromPlanPathOld("%.%.%.@.Plans", fixture.Jacket); Require(old.Failure() && !old.HasResult(), "Old source Start4 capability must not become native success");
            Require(graph.InvokeFromPlanPath("Absent", fixture.Jacket).Failure());
        });
        Check("W6.Graph.root-enumeration-dependent-order", () =>
        {
            var c = Owner(); var graph = (GraphCondenser)c.GetFamily("Condenser").Graph.Grid["GraphCondenser"].Result;
            var rootB = AdapterItem("RootB"); var childA = AdapterItem("ChildA"); var childB = AdapterItem("ChildB"); var rootA = AdapterItem("RootA");
            Paths.Write(rootB.Jacket, "ChildA", new object[] { childA }); Paths.Write(rootB.Jacket, "ChildB", new object[] { childB });
            var plans = new object[] { D("Name", "RootB", "Order", 100, "CondenserType", "Fab", "ForEachIn", "%.%.@.RowsB"), D("Name", "ChildA", "Order", 20, "DependsOn", "RootB", "CondenserType", "Fab", "ForEachIn", "%.ChildA"), D("Name", "RootA", "Order", 0, "CondenserType", "Fab", "ForEachIn", "%.%.@.RowsA") };
            var fixture = GraphFixture(plans); fixture.Data["RowsA"] = new object[] { rootA }; fixture.Data["RowsB"] = new object[] { rootB };
            var r = graph.InvokeFromPlanPath("%.%.%.@.Plans", fixture.Jacket);
            Require(!r.Failure()); Require(string.Join(",", c.Slots.Where(s => s.StartsWith("Data."))) == "Data.RootB,Data.ChildA,Data.RootA", "Root enumeration changed");
        });
        Check("W6.Graph.three-plan-dependent-order", () =>
        {
            var c = Owner(); var graph = (GraphCondenser)c.GetFamily("Condenser").Graph.Grid["GraphCondenser"].Result; var root = AdapterItem("Root");
            Paths.Write(root.Jacket, "Late", new object[] { AdapterItem("Late") }); Paths.Write(root.Jacket, "Early", new object[] { AdapterItem("Early") });
            var fixture = GraphFixture(new[] { D("Name", "Root", "CondenserType", "Fab", "ForEachIn", "%.%.@.Items"), D("Name", "Late", "DependsOn", "Root", "Order", 20, "CondenserType", "Fab", "ForEachIn", "%.Late"), D("Name", "Early", "DependsOn", "Root", "Order", 10, "CondenserType", "Fab", "ForEachIn", "%.Early") }); fixture.Data["Items"] = new object[] { root };
            Require(!graph.InvokeFromPlanPath("%.%.%.@.Plans", fixture.Jacket).Failure()); Require(string.Join(",", c.Slots.Where(s => s.StartsWith("Data."))) == "Data.Root,Data.Early,Data.Late");
        });
        Check("W6.Graph.failed-injection-no-dependent-or-next-item", () =>
        {
            var c = Owner(); var graph = (GraphCondenser)c.GetFamily("Condenser").Graph.Grid["GraphCondenser"].Result;
            var first = Signal.Start("First"); first.SetResult(D("Rows", new object[] { D("Name", "A") }));
            var second = Signal.Start("Second"); second.SetResult(D("Rows", new object[] { D("Name", "B") }));
            var fixture = GraphFixture(new[] { D("Name", "Build", "CondenserType", "Grid", "ForEachIn", "%.%.@.Items", "SourcesWirePath", "Rows", "SourcesWirePathTemplate", "%.@.{0}", "SourcesIdentifierWirePath", "Name", "TargetWirePath", "@..Child"), D("Name", "Never", "DependsOn", "Build", "CondenserType", "Fab") }); fixture.Data["Items"] = new object[] { first, second };
            var middle = (Signal)fixture.Jacket.Jacket; middle.CreateGraph(); ((Graph)middle.Pointer).RegisterSignal("First", S(1)); ((Graph)middle.Pointer).RegisterSignal("Second", S(1));
            var r = graph.InvokeFromPlanPath("%.%.%.@.Plans", fixture.Jacket);
            Require(!r.Failure() && ReferenceEquals(r.Result, fixture.Jacket) && c.FabRegistrationCount == 0);
            Require(Paths.Read(first.Result, "Plan") != null && Paths.Read(second.Result, "Plan") == null && Paths.Read(first.Result, "Child") == null, "Context prepared and first Grid entered; malformed injection path prevents dependent and later dispatch");
        });
        foreach (var kind in new[] { "Grid", "Token" })
        Check("W6.Graph." + kind + ".array-build-injection", () =>
        {
            var c = Owner(); var graph = (GraphCondenser)c.GetFamily("Condenser").Graph.Grid["GraphCondenser"].Result; var item = Item(); item.SetResult(D("Rows", new object[] { D("Name", "A"), D("Name", "B") }));
            var plan = D("Name", "Build", "CondenserType", kind, "ForEachIn", "%.%.@.Items", "SourcesWirePath", "Rows", "SourcesWirePathTemplate", "%.@.{0}", "SourcesIdentifierWirePath", "Name", "TargetWirePath", "*.#.Made");
            var fixture = GraphFixture(new[] { plan }); fixture.Data["Items"] = new object[] { item };
            var r = graph.InvokeFromPlanPath("%.%.%.@.Plans", fixture.Jacket);
            Require(!r.Failure() && ((Graph)item.Pointer).Grid.Contains("Made") && ((Graph)item.Pointer).Grid["Made"].Pointer is Graph made && made.Grid.Count == 2, "Active graph helper failed to build/inject");
        });
        Check("W6.Graph.local-failure-sticky-skips-later-items", () =>
        {
            var c = Owner(); var graph = (GraphCondenser)c.GetFamily("Condenser").Graph.Grid["GraphCondenser"].Result;
            var bad = Item(); bad.Jacket = D(); var good = AdapterItem("Good");
            var fixture = GraphFixture(new[] { D("Name", "Register", "CondenserType", "Fab", "ForEachIn", "%.%.@.Items") }); fixture.Data["Items"] = new object[] { bad, good };
            var r = graph.InvokeFromPlanPath("%.%.%.@.Plans", fixture.Jacket); Require(!r.Failure() && c.GetRegistration("Data.Good") == null, "Source plan severity stays sticky even when outer helper does not merge it");
        });
        foreach (var count in new[] { 0, 1, 2 })
        Check("W6.Graph.ForEach.cardinality." + count, () =>
        {
            var c = Owner(); var graph = (GraphCondenser)c.GetFamily("Condenser").Graph.Grid["GraphCondenser"].Result;
            var fixture = GraphFixture(new[] { D("Name", "Register", "CondenserType", "Fab", "ForEachIn", "%.%.@.Items") });
            fixture.Data["Items"] = Enumerable.Range(0, count).Select(i => AdapterItem("Count" + i)).ToArray();
            var r = graph.InvokeFromPlanPath("%.%.%.@.Plans", fixture.Jacket);
            Require(!r.Failure() && ReferenceEquals(r.Result, fixture.Jacket));
            Require(c.Slots.Count(s => s.StartsWith("Data.Count")) == count);
        });
        foreach (var ordered in new[] { false, true })
        Check("W6.Graph.ForEach.custom-template." + ordered, () =>
        {
            var c = Owner(); var graph = (GraphCondenser)c.GetFamily("Condenser").Graph.Grid["GraphCondenser"].Result;
            var fixture = GraphFixture(new[] { D("Name", "Register", "CondenserType", "Fab", "ForEachIn", "Items", "ForEachInTemplate", "%.%.@.{0}") });
            if (ordered) { var rows = new System.Collections.Specialized.OrderedDictionary(); rows.Add("Second", AdapterItem("B")); rows.Add("First", AdapterItem("A")); fixture.Data["Items"] = rows; }
            else fixture.Data["Items"] = new object[] { AdapterItem("B"), AdapterItem("A") };
            Require(!graph.InvokeFromPlanPath("%.%.%.@.Plans", fixture.Jacket).Failure());
            Require(string.Join(",", c.Slots.Where(s => s.StartsWith("Data."))) == "Data.B,Data.A");
        });
        foreach (var stage in new[] { "Path", "Context" })
        Check("W6.Graph.ForEach.failed-" + stage + "-no-child", () =>
        {
            var c = Owner(); var graph = (GraphCondenser)c.GetFamily("Condenser").Graph.Grid["GraphCondenser"].Result;
            var plan = D("Name", "Register", "CondenserType", "Fab", "ForEachIn", stage == "Path" ? "Missing" : "%.%.@.Items");
            if (stage == "Context") { Paths.Write(plan, "SourceWirePath", "Missing"); Paths.Write(plan, "SourceWirePathTemplate", "invalid"); }
            var fixture = GraphFixture(new[] { plan }); fixture.Data["Items"] = new object[] { AdapterItem("Never") };
            Require(!graph.InvokeFromPlanPath("%.%.%.@.Plans", fixture.Jacket).Failure() && c.GetRegistration("Data.Never") == null);
        });
        Check("W6.Graph.template-failure-no-child", () =>
        {
            var c = Owner(); var before = c.Slots.Count; var graph = (GraphCondenser)c.GetFamily("Condenser").Graph.Grid["GraphCondenser"].Result;
            var fixture = GraphFixture(new[] { D("Name", "Invalid", "CondenserType", "Fab", "ForEachIn", "Rows", "ForEachInTemplate", "missing-token") });
            var r = graph.InvokeFromPlanPath("%.%.%.@.Plans", fixture.Jacket); Require(!r.Failure() && c.Slots.Count == before);
        });
        Check("W6.Graph.hydration-leaf-failure-is-not-prestep-failure", () =>
        {
            var c = Owner(); var rejected = new Leaf { Mode = "Failure" }; c.GetFamily("Conduction").RegisterAdapter(rejected, "Invoke");
            var graph = (GraphCondenser)c.GetFamily("Condenser").Graph.Grid["GraphCondenser"].Result;
            var fixture = GraphFixture(new[] { D("Name", "Register", "CondenserType", "Fab", "ForEachIn", "%.%.@.Items", "HydrationPlan", "*") });
            fixture.Data["Items"] = new object[] { AdapterItem("AfterHydration") };
            Require(!graph.InvokeFromPlanPath("%.%.%.@.Plans", fixture.Jacket).Failure());
            Require(rejected.Calls > 0 && c.GetRegistration("Data.AfterHydration") != null, "Active source helper intentionally ignores delegated hydration failure");
        });
        Check("W6.Graph.unknown-type-no-dispatch", () =>
        {
            var c = Owner(); var graph = (GraphCondenser)c.GetFamily("Condenser").Graph.Grid["GraphCondenser"].Result; var fixture = GraphFixture(new[] { D("Name", "Unknown", "CondenserType", "NoSuchType") });
            Require(!graph.InvokeFromPlanPath("%.%.%.@.Plans", fixture.Jacket).Failure() && c.DispatchCount == 0);
        });
        Check("W6.Graph.source-recursion-excluded-no-later-root", () =>
        {
            var c = Owner(); var graph = (GraphCondenser)c.GetFamily("Condenser").Graph.Grid["GraphCondenser"].Result;
            var fixture = GraphFixture(new[] { D("Name", "Recurse", "CondenserType", "Hydration"), D("Name", "Later", "CondenserType", "Fab", "ForEachIn", "%.%.@.Items") }); fixture.Data["Items"] = new object[] { AdapterItem("Never") };
            Require(graph.InvokeFromPlanPath("%.%.%.@.Plans", fixture.Jacket).Failure() && c.GetRegistration("Data.Never") == null);
        });
        Check("W6.Graph.cycle-excluded-without-source-launch", () =>
        {
            var c = Owner(); var graph = (GraphCondenser)c.GetFamily("Condenser").Graph.Grid["GraphCondenser"].Result;
            var fixture = GraphFixture(new[] { D("Name", "A", "DependsOn", "B"), D("Name", "B", "DependsOn", "A") }); Require(graph.InvokeFromPlanPath("%.%.%.@.Plans", fixture.Jacket).Failure());
        });
        foreach (var shape in new[] { "MissingJacket", "MissingMember", "NullValue", "Valid" })
        Check("W6.G02.direct-source-boundary." + shape, () =>
        {
            var c = Owner(); var source = D("GraphPlans", Array.Empty<object>());
            object jacket = shape == "MissingJacket" ? null : shape == "MissingMember" ? D() : D("FlatFormulaSource", shape == "NullValue" ? null : source);
            c.Signal.Jacket = jacket; var resolved = Paths.ResolvePathFromDictionary(c.Signal, "%.FlatFormulaSource");
            if (shape is "MissingJacket" or "MissingMember") Require(resolved.Failure() && !Paths.TryRead(c.Signal, "%.FlatFormulaSource", out _));
            if (shape == "NullValue") Require(resolved.Failure() && Paths.TryRead(c.Signal, "%.FlatFormulaSource", out var rawNull) && rawNull == null, "Canonical SG rejects null; source metadata distinguishes present-null success from missing");
            if (shape == "Valid") Require(ReferenceEquals(resolved.Result, source));
            var graph = (GraphCondenser)c.GetFamily("Condenser").Graph.Grid["GraphCondenser"].Result;
            var r = graph.Invoke("ignored-input-path", D("FlatFormulaSource", D("Spoof", true)));
            Require(r.Failure() && !r.HasResult() && c.DispatchCount == 0 && c.FabRegistrationCount == 0 && ReferenceEquals(c.Signal.Jacket, jacket));
            var missing = shape is "MissingJacket" or "MissingMember";
            Require((r.GetProperty("SourceBoundary") == null) == missing);
            Require(r.Entries.Any(e => e.Message.Contains("Failed to resolve FlatFormulaSource")) == missing);
            Require(r.Entries.Any(e => e.Message.Contains("KnownUnsupportedSource")) == !missing);
        });
        var fail = results.Count(r => Paths.Read(r, "Pass") is false);
        if (results.Count == 0) throw new InvalidOperationException("No matching checks selected.");
        var report = D("Pass", results.Count - fail, "Fail", fail, "Total", results.Count, "Filter", selectedFilter, "Checks", results.ToArray(), "Core", typeof(Conductor).Assembly.Location,
            "CoreMvid", typeof(Conductor).Module.ModuleVersionId.ToString(), "LoadContext", AssemblyLoadContext.GetLoadContext(typeof(Conductor).Assembly).Name,
            "Limitations", new[] { "P10 blocked source characterization", "G03 reached original Feed Signal.Start4 capability failure; no working Invoke parity", "Source-only failure and recursive exclusions are capability limits, not matching runtime-failure implementations", "Controlled routes do not establish provider parity" });
        using (var stream = new FileStream(receipt, FileMode.CreateNew, FileAccess.Write)) { var bytes = Encoding.UTF8.GetBytes(V.Json(report, true)); stream.Write(bytes); }
        Console.WriteLine("Pass=" + (results.Count - fail) + " Fail=" + fail + " Total=" + results.Count);
        foreach (var row in results.Where(r => Paths.Read(r, "Pass") is false)) Console.WriteLine(V.String(row, "Id") + ": " + V.String(row, "Error"));
        return fail == 0 ? 0 : 1;
    }
    public static int Main(string[] args) => Run(args[0], args[1], args.Length > 2 && args[2] == "--deliberate", args.Length > 3 ? args[3] : null);
}
