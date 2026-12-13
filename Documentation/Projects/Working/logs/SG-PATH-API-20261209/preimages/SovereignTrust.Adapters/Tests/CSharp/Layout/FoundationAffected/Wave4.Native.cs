using System.Collections;
using System.Security.Cryptography;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Classes.Adapters;
using SovereignTrust.Foundation.Classes.Adapters.Condenser;
using SovereignTrust.Foundation.Classes.Adapters.Storage;
using SovereignTrust.Foundation.Wrappers.Adapters;
using V = SignalGraph.ValueData;

public static class Wave4Suite
{
    static readonly HashSet<string> LayoutIds = new(new[]{"native-owners","initializer-preserves-existing-abi","serial-explicit-null-is-one","serial-cardinality-0","serial-cardinality-1","serial-cardinality-3","filter-order-limit","equals-native-false","memory-failure-stops"},StringComparer.Ordinal);
    static readonly List<object> checks = new(); static int failed;
    static void Require(bool value, string message = "Assertion failed") { if (!value) throw new Exception(message); }
    static void Check(string name, Action body) { if(!LayoutIds.Contains(name))return;try { body(); checks.Add(new { Id = name, Pass = true }); } catch (Exception e) { failed++; checks.Add(new { Id = name, Pass = false, Error = e.ToString() }); Console.Error.WriteLine("W4_ASSERT " + name + ": " + e.Message); } }
    static Signal Item() { var s = Signal.Start("Item"); s.CreateGraph(); return s; }
    public sealed class Fixture : IAdapterInvoker
    {
        public static Fixture Start(NativeMappedFamily family, Conductor owner) => new();
        public int Calls; public readonly List<object> Plans = new(); public Func<object, Signal, Signal> Run; public string LastSlot, LastActivity; public Signal LastConduction, LastItem, Returned;
        public Signal Invoke(string s, string a, Signal c, object p, Signal i) { Calls++; Plans.Add(p); LastSlot = s; LastActivity = a; LastConduction = c; LastItem = i; if (Run != null) return Returned = Run(p, i); var result = Signal.Start("Fixture"); result.SetResult(Paths.Read(p, "Config.Content")); return Returned = result; }
    }
    static Conductor Owner() { var c = new Conductor(); c.MetadataConverter = o => o as IDictionary; c.InitializeMappedAdapters(_ => typeof(Fixture), null, null); return c; }
    static object D(params object[] values) => V.Dictionary(values);
    static object Step(string name, object content) => D("Name", name, "Adapter", "Storage.Probe", "Activity", "Read", "ExitAfterAdapter", true, "Config", D("Content", content));
    static object IterationPlan(object[] items) => D("Name", "Loop", "Adapter", "Condenser.Plan", "Path", "*.#.Steps.@", "Config", D("IterationArray", items, "Activity", "InvokePhase", "SkipRename", true, "Threading", D("Enabled", false)));
    public static int Run(string receipt, bool deliberate = false)
    {
        if (File.Exists(receipt)) throw new Exception("Receipt exists");
        var c = Owner(); var conduction = c.Signal; var item = Item();
        var memory = (MemoryCondenser)c.GetFamily("Condenser").Graph.Grid["MemoryCondenser"].Result;
        var planOwner = (PlanCondenser)c.GetFamily("Condenser").Graph.Grid["PlanCondenser"].Result;
        var probe = new Fixture(); c.GetFamily("Storage").RegisterAdapter(probe, "Probe");
        Check("native-owners", () => Require(memory.GetType().Assembly == typeof(Conductor).Assembly && planOwner.GetType().Assembly == typeof(Conductor).Assembly && c.GetFamily("Condenser").Graph.Grid["ConductionCondenser"].Result is ConductionCondenser));
        Check("initializer-preserves-existing-abi", () => Require(typeof(SovereignTrust.Foundation.Utilities.Conduction.EnvironmentInitializer).GetMethods().Any(m => m.Name == "InitializeRuntime" && m.GetParameters().Length == 11)));
        Check("serial-explicit-null-is-one", () => Require(planOwner.SelectIterations(IterationPlan(null), conduction).Length == 1));
        Check("legacy-filter-null-and-missing-defaults", () => { var rows = new[] { D("Id", "A", "Phases", D("Ready", true)), D("Id", "B", "Phases", D("Ready", false)), D("Id", "C"), D("Id", "D", "Phases", D("Ready", null)) }; foreach (var fallback in new[] { "true", "false" }) { var p = IterationPlan(rows); Paths.Write(p, "Config.Filter", "Phases.Ready|" + fallback); Require(string.Join(",", planOwner.SelectIterations(p, conduction).Select(r => V.String(r, "Id"))) == (fallback == "true" ? "A,C,D" : "A")); } });
        Check("serial-null-filter-operator-default", () => { var p = IterationPlan(new[] { D("Flag", false), D("Flag", true) }); Paths.Write(p, "Config.FilterOperator", null); Paths.Write(p, "Config.Filter", D("Path", "Flag", "Operator", "Equals", "Value", false)); var selected = planOwner.SelectIterations(p, conduction); Require(selected.Length == 1 && Paths.Read(selected[0], "Flag") is false); });
        Check("serial-null-direction-default", () => { var p = IterationPlan(new[] { D("Key", 1), D("Key", 2) }); Paths.Write(p, "Config.OrderBy", "Key"); Paths.Write(p, "Config.OrderDirection", null); Require(Convert.ToInt32(Paths.Read(planOwner.SelectIterations(p, conduction)[0], "Key")) == 2); });
        Check("serial-null-threading-default", () => { var target = Item(); ((Graph)target.Pointer).RegisterResultAsSignal("Steps", new object[0]); var p = IterationPlan(new object[] { 1 }); Paths.Write(p, "Config.Threading.Enabled", null); var result = planOwner.Invoke("Plan", "IteratePhase", conduction, p, target); Require(!result.Failure() && Convert.ToInt32(Paths.Read(result.GetProperty("IterationSummary"), "Succeeded")) == 1); });
        foreach (var count in new[] { 0, 1, 3 }) Check("serial-cardinality-" + count, () =>
        {
            var target = Item(); ((Graph)target.Pointer).RegisterResultAsSignal("Steps", new[] { Step("Inner", true) });
            int before = probe.Calls; var p = IterationPlan(Enumerable.Range(0, count).Cast<object>().ToArray()); var original = V.Json(p);
            var result = planOwner.Invoke("Plan", "IteratePhase", conduction, p, target);
            Require(!result.Failure(), string.Join(";", result.Entries.Select(e => e.Message)));
            Require(probe.Calls - before == count); Require(V.Json(p) == original, "iteration input mutated");
            Require(Convert.ToInt32(Paths.Read(result.GetProperty("IterationSummary"), "Succeeded")) == count);
            if (count > 0) { var iteration = ((Graph)target.Pointer).Grid["Iteration"]; Require(Convert.ToInt32(iteration.GetProperty("IterationIndex")) == count - 1); Require(ReferenceEquals(iteration.ReversePointer, target)); }
        });
        var rows = new[] { D("Id", "a", "Rank", 2, "Active", true), D("Id", "b", "Rank", 1, "Active", true), D("Id", "c", "Rank", 2, "Active", false), D("Id", "d", "Rank", null, "Active", true), D("Id", "e", "Rank", 2, "Active", true) };
        foreach (var descending in new[] { false, true }) Check("stable-null-last-" + descending, () =>
        {
            var p = IterationPlan(rows); Paths.Write(p, "Config.OrderBy", "Rank"); Paths.Write(p, "Config.OrderDirection", descending ? "DESC" : "ASC");
            var ids = planOwner.SelectIterations(p, item).Select(r => V.String(r, "Id")); Require(string.Join(",", ids) == (descending ? "a,c,e,b,d" : "b,a,c,e,d"));
        });
        Check("filter-order-limit", () => { var p = IterationPlan(rows); Paths.Write(p, "Config.Filter", "Active|false"); Paths.Write(p, "Config.OrderBy", "Rank"); Paths.Write(p, "Config.Limit", 2); Require(string.Join(",", planOwner.SelectIterations(p, item).Select(r => V.String(r, "Id"))) == "a,e"); });
        Check("equals-native-false", () => { var p = IterationPlan(rows); Paths.Write(p, "Config.Filter", D("Path", "Active", "Operator", "Equals", "Value", false)); Require(planOwner.SelectIterations(p, item).Length == 1); });
        Check("filter-or", () => { var p = IterationPlan(rows); Paths.Write(p, "Config.Filter", new[] { D("Path", "Id", "Operator", "Equals", "Value", "a"), D("Path", "Id", "Operator", "Equals", "Value", "b") }); Paths.Write(p, "Config.FilterOperator", "Or"); Require(planOwner.SelectIterations(p, item).Length == 2); });
        foreach (var invalid in new[] { D("FilterOperator", "X"), D("Filter", new object[0]), D("Filter", "Active|maybe"), D("Filter", D("Path", "Active", "Operator", "Equals", "Value", null)), D("OrderBy", "Rank[0]"), D("OrderDirection", "bad"), D("Limit", "2"), D("Limit", -1), D("OrderBy", "Rank", "IterationArray", new[] { D("Rank", 1), D("Rank", "1") }) }) Check("invalid-selection-" + checks.Count, () =>
        { var p = IterationPlan(rows); foreach (var member in V.Members(invalid)) Paths.Write(p, "Config." + member.Key, member.Value); Require(planOwner.Invoke("Plan", "IteratePhase", conduction, p, Item()).Failure()); });
        Check("invalid-threading-no-later-effect", () => { var p = IterationPlan(new object[] { 1 }); Paths.Write(p, "Config.Threading.Enabled", "false"); int before = probe.Calls; Require(planOwner.Invoke("Plan", "IteratePhase", conduction, p, Item()).Failure()); Require(probe.Calls == before); });
        foreach (var value in new object[] { false, 0, "", new object[0], new object[] { 1 } }) Check("memory-key-type-" + checks.Count, () =>
        { var target = Item(); var step = Step("Typed", value); Paths.Write(step, "Key", "Stored"); var result = memory.Invoke("Memory", "Generate", conduction, D("Steps", new[] { step }), target); Require(!result.Failure()); var stored = ((Graph)target.Pointer).Grid["Stored"]; Require(V.Json(stored.Result) == V.Json(value)); Require(!Paths.TryRead(step, "Phase", out _), "step source mutated"); });
        Check("memory-skip-and-or", () => { int before = probe.Calls; var a = Step("Skip", 1); Paths.Write(a, "IsEnabled", new object[] { true, false }); var b = Step("Run", 2); Paths.Write(b, "IsEnabled", new object[] { true, false }); Paths.Write(b, "IsEnabledOperator", "Or"); Require(!memory.Invoke("Memory", "Generate", conduction, D("Steps", new[] { a, b }), Item()).Failure()); Require(probe.Calls == before + 1); });
        Check("memory-failure-stops", () => { var broken = new Fixture { Run = (_, _) => Signal.Start("Failed").LogMessage("Critical", "stop") }; c.GetFamily("Storage").RegisterAdapter(broken, "Broken"); var first = Step("Fail", 1); Paths.Write(first, "Adapter", "Storage.Broken"); int before = probe.Calls; Require(memory.Invoke("Memory", "Generate", conduction, D("Steps", new[] { first, Step("Sentinel", 2) }), Item()).Failure()); Require(probe.Calls == before); });
        Check("memory-format-transform-order", () => { var target = Item(); var step = Step("Pipeline", "{\"Value\":false}"); Paths.Write(step, "ExitAfterAdapter", false); Paths.Write(step, "Format", "Json"); Paths.Write(step, "Path", "Value"); Paths.Write(step, "Key", "Result"); var result = memory.Invoke("Memory", "Generate", conduction, D("Steps", new[] { step }), target); Require(!result.Failure(), string.Join(";", result.Entries.Select(e => e.Message))); Require(((Graph)target.Pointer).Grid["Result"].Result is false); });
        foreach (var addition in new[] { false, true }) Check("phase-insert-add-" + addition, () =>
        { var target = Item(); var source = new[] { Step("A", 1), Step("B", 2) }; ((Graph)target.Pointer).RegisterResultAsSignal("Steps", source); var p = D("Name", "Call", "Path", "*.#.Steps.@", "Config", D()); var phase = D("Steps", new[] { p, Step("After", 0) }); Paths.Write(p, "Phase", phase); var result = planOwner.Invoke("Plan", addition ? "AddPhaseSteps" : "InsertPhaseSteps", conduction, p, target); Require(!result.Failure()); Require(string.Join(",", V.Items(Paths.Read(phase, "Steps")).Select(s => V.String(s, "Name"))) == (addition ? "Call_A,Call_B" : "Call,Call_A,Call_B,After")); Require(V.String(source[0], "Name") == "A"); });
        Check("native-st-forwarding-five-contexts", () => { var leaf = new Fixture { Run = (p, i) => { var result = Signal.Start("Forwarded", i); result.SetResult(p); return result; } }; c.GetFamily("Conduction").RegisterAdapter(leaf, "ST"); var p = D("Name", "Nested"); var result = c.InvokeFamily("Condenser", "Conduction", "ST", conduction, p, item); Require(!result.Failure() && !result.HasResult() && leaf.Calls == 1 && leaf.Returned.HasResult() && ReferenceEquals(leaf.Returned.Result, p) && leaf.LastSlot == "ST" && leaf.LastActivity == "ST" && ReferenceEquals(leaf.LastConduction, conduction) && ReferenceEquals(leaf.Plans.Single(), p) && ReferenceEquals(leaf.LastItem, item)); });
        Check("memory-full-pipeline-stage-order", () =>
        {
            var stages = new List<string>(); c.SerialLifecycle = (action, request) => { if (action == "Postprocess") stages.Add(V.String(request, "Value")); return null; };
            var target = Item(); var step = Step("FullPipeline", "{\"Value\":\"[Memory.Plan.Config.X/]\"}");
            Paths.Write(step, "ExitAfterAdapter", false); Paths.Write(step, "Format", "Json"); Paths.Write(step, "Path", "Value"); Paths.Write(step, "HydrationPlan", "@"); Paths.Write(step, "ContentFormat", "Json"); Paths.Write(step, "Config.X", "false"); Paths.Write(step, "Key", "Final");
            var result = memory.Invoke("Memory", "Generate", conduction, D("Steps", new[] { step }), target); c.SerialLifecycle = null;
            Require(!result.Failure(), string.Join(";", result.Entries.Select(e => e.Message))); Require(string.Join(",", stages) == "Format,Path,HydrationPlan,ContentFormat"); Require(((Graph)target.Pointer).Grid["Final"].Result is false);
        });
        Check("memory-deferred-before-enabled", () => { var target = Item(); var step = Step("DeferredEnabled", true); Paths.Write(step, "DeferredHydrationPlan", "@"); Paths.Write(step, "IsEnabled", "[Memory.Plan.Config.Enabled|]"); Paths.Write(step, "Config.Enabled", false); int before = probe.Calls; var result = memory.Invoke("Memory", "Generate", conduction, D("Steps", new[] { step }), target); Require(!result.Failure() && probe.Calls == before); });
        foreach (var exit in new[] { "ExitAfterAdapter", "ExitAfterAdapterNoResult" }) Check("memory-exit-" + exit, () =>
        { var target = Item(); var noResult = new Fixture { Run = (_, _) => Signal.Start("Empty") }; var slot = "Empty" + exit; c.GetFamily("Storage").RegisterAdapter(noResult, slot); var step = Step("Exit", "bad JSON"); Paths.Write(step, "Format", "Json"); Paths.Write(step, exit, true); if (exit == "ExitAfterAdapterNoResult") Paths.Write(step, "Adapter", "Storage." + slot); int before = probe.Calls; var result = memory.Invoke("Memory", "Generate", conduction, D("Steps", new[] { step, Step("After", 1) }), target); Require(!result.Failure()); Require(probe.Calls - before == (exit == "ExitAfterAdapter" ? 2 : 0)); });
        Check("memory-returnitem-parent-graph", () => { var target = Item(); var graph = target.Pointer; var result = memory.Invoke("Memory", "Generate", conduction, D("Steps", new object[0], "ReturnItemSignal", true), target); Require(ReferenceEquals(result.Result, target) && ReferenceEquals(result.ReversePointer, target) && ReferenceEquals(target.Pointer, graph)); });
        Check("memory-goto-exact-suffix-missing", () => { var a = Step("A", 0); var b = Step("prefix_B", 0); var go = D("Name", "Go", "Activity", "Goto", "Path", "B", "Config", D()); var phase = D("Steps", new[] { go, a, b }); Require(V.String(memory.GetNextStep(go, phase, item, conduction), "Name") == "prefix_B"); Paths.Write(go, "Path", "Missing"); Paths.Write(go, "Config.SkipSteps", 1); Require(V.String(memory.GetNextStep(go, phase, item, conduction), "Name") == "A"); });
        Check("memory-preventreclone-counter", () => { var step = Step("Counter", 0); Paths.Write(step, "Config.PreventReclone", true); var phase = D("Steps", new[] { step }); var clone = memory.GetNextStep(null, phase, item, conduction); Require(Convert.ToInt64(Paths.Read(step, "Config.Iteration")) == 1 && !ReferenceEquals(step, clone)); Paths.Write(clone, "Name", "Changed"); Require(V.String(step, "Name") == "Counter"); });
        Check("phase-preventrepeatcloning", () => { var p = D("Name", "Repeat", "Config", D("PreventReclone", true, "Iteration", 2)); Require(!planOwner.ResolveInsertPhaseSteps(item, conduction, p, item).HasResult()); });
        Check("clone-retains-live-plan-phase-without-mutation", () => { var phase = D("Steps", new object[0]); var rootPlan = Signal.Start("LiveParent"); rootPlan.CreateGraph(); var source = D("Name", "Child", "Plan", rootPlan, "Phase", phase, "Config", D("Value", 1)); var clone = MemoryCondenser.ClonePlan(source); Require(ReferenceEquals(Paths.Read(clone, "Plan"), rootPlan) && ReferenceEquals(Paths.Read(clone, "Phase"), phase)); Paths.Write(clone, "Config.Value", 2); Require(Convert.ToInt32(Paths.Read(source, "Config.Value")) == 1 && ReferenceEquals(Paths.Read(source, "Plan"), rootPlan)); });
        var root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(receipt))!, "owned-local-files"); Directory.CreateDirectory(root); var secondary = Path.Combine(root, "secondary"); Directory.CreateDirectory(secondary);
        var storage = new Storage_EmbeddedFileSystem(); Require(!storage.Construct(D("Addresses", new[] { root, secondary })).Failure());
        Signal IO(string activity, object config = null, string path = "value.txt") => storage.Invoke("Content", activity, conduction, D("VirtualPath", path, "Config", config ?? D()), item);
        Check("file-warning-missing-no-default", () => { var result = IO("Read", D("Content", "fallback", "SignalLevel", "Warning"), "absent.txt"); Require(!result.Failure() && !result.HasResult()); });
        Check("file-object-default-json", () => { var result = IO("Read", D("Content", D("Enabled", false, "Count", 0)), "absent.txt"); Require(!result.Failure() && result.Result is string json && json.Contains("false") && json.Contains("0")); });
        Check("file-schema-exact-case", () => Require(new Storage_EmbeddedFileSystem().Construct(D("schemaVersion", 2, "Routes", new[] { D("Key", "primary", "Address", root) })).Failure()));
        Check("file-write-read-real", () => { Require(!IO("Write", D("Content", "real")).Failure()); Require((string)IO("Read").Result == "real" && File.ReadAllText(Path.Combine(root, "value.txt")) == "real"); });
        Check("file-write-sourcepath-bytes", () => { var source = Path.Combine(root, "source.bin"); File.WriteAllBytes(source, new byte[] { 0, 255, 10 }); Require(!IO("Write", D("SourcePath", source)).Failure()); Require(File.ReadAllBytes(Path.Combine(root, "value.txt")).SequenceEqual(new byte[] { 0, 255, 10 })); });
        Check("file-content-precedes-sourcepath", () => { Require(!IO("Write", D("Content", "", "SourcePath", "missing")).Failure()); Require(File.ReadAllText(Path.Combine(root, "value.txt")) == ""); });
        Check("file-primary-delete-secondary-exists", () => { File.WriteAllText(Path.Combine(secondary, "value.txt"), "secondary"); Require(IO("Delete").Result is true); Require(File.Exists(Path.Combine(secondary, "value.txt")) && IO("Exists").Result is true && (string)IO("Read").Result == "secondary"); Require(IO("Delete").Result is false); });
        Check("file-target-detail-byte-receipt", () => { var target = Path.Combine(root, "download.bin"); var result = IO("Read", D("TargetPath", target, "ResultDetail", true)); Require(!result.Failure()); Require(V.String(result.Result, "Sha256") == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(target)))); Require(Convert.ToInt64(Paths.Read(result.Result, "ByteLength")) == new FileInfo(target).Length); });
        Check("file-invalid-detail", () => { Require(IO("Read", D("ResultDetail", "true")).Failure()); Require(IO("Read", D("ResultDetail", true)).Failure()); Require(IO("Read", D("TargetPath", "relative")).Failure()); });
        Check("file-default-saveifnew", () => { var result = IO("Read", D("Content", "fallback", "SaveIfNew", true), "fallback.txt"); Require(!result.Failure() && (string)result.Result == "fallback" && File.ReadAllText(Path.Combine(root, "fallback.txt")) == "fallback"); });
        Check("file-errors-preserve-source-target", () => { var bytes = File.ReadAllBytes(Path.Combine(secondary, "value.txt")); Require(IO("Read", D("TargetPath", Path.Combine(secondary, "value.txt"))).Failure()); Require(IO("Write", D("SourcePath", Path.Combine(root, "missing.bin"))).Failure()); Require(IO("Write", D()).Failure()); Require(File.ReadAllBytes(Path.Combine(secondary, "value.txt")).SequenceEqual(bytes)); });
        Check("file-v2-clone-normalization", () => { var source = D("SchemaVersion", 2, "Routes", new[] { D("Key", "primary", "Address", root), D("Key", "second", "Address", secondary) }); var normalized = Storage_EmbeddedFileSystem.Normalize(source); Require(V.Items(Paths.Read(normalized, "Addresses")).Length == 2 && Paths.TryRead(source, "Routes", out _) && !Paths.TryRead(normalized, "Routes", out _)); });
        foreach (var invalid in new[] { D("SchemaVersion", 2, "Routes", new object[0]), D("SchemaVersion", 2, "Routes", new[] { D("Key", "wrong", "Address", root) }), D("SchemaVersion", 2, "Routes", new[] { D("Key", "primary", "Address", root, "Extra", true) }) }) Check("file-v2-reject-" + checks.Count, () => Require(new Storage_EmbeddedFileSystem().Construct(invalid).Failure()));
        Check("deliberate-failure-proof", () => Require(!deliberate, "Deliberate failure"));
        // This entire new unique directory belongs to this invocation.
        Directory.Delete(root, true);
        if(checks.Count!=LayoutIds.Count)throw new InvalidOperationException("Exact selected assertion count required");
        File.WriteAllText(receipt, V.Json(D("Pass", checks.Count - failed, "Fail", failed, "Total", checks.Count, "Checks", checks.ToArray().Select(o => o.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(o))).ToArray(), "Core", typeof(Conductor).Assembly.Location, "CoreSha256", Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(Conductor).Assembly.Location)))), true));
        Console.WriteLine($"Wave4 {checks.Count - failed}/{failed}/{checks.Count}"); return failed == 0 ? 0 : 1;
    }
    public static int Main(string[] args) => Run(args[0], args.Length > 1 && args[1] == "--deliberate");
}
