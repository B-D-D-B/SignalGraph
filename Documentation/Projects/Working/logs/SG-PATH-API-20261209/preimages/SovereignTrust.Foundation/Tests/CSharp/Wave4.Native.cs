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
    static readonly List<object> checks = new(); static int failed;
    static void Require(bool value, string message = "Assertion failed") { if (!value) throw new Exception(message); }
    static void Check(string name, Action body) { try { body(); checks.Add(new { Id = name, Pass = true }); } catch (Exception e) { failed++; checks.Add(new { Id = name, Pass = false, Error = e.ToString() }); Console.Error.WriteLine("W4_ASSERT " + name + ": " + e.Message); } }
    static Signal Item() { var s = Signal.Start("Item"); s.CreateGraph(); return s; }
    public sealed class Fixture : IAdapterInvoker
    {
        public static Fixture Start(NativeMappedFamily family, Conductor owner) => new();
        public int Calls; public readonly List<object> Plans = new(); public Func<object, Signal, Signal> Run;
        public string LastSlot, LastActivity; public Signal LastConduction, LastItem; public object LastPlan;
        public Signal Invoke(string s, string a, Signal c, object p, Signal i) { Calls++; Plans.Add(p); LastSlot = s; LastActivity = a; LastConduction = c; LastPlan = p; LastItem = i; if (Run != null) return Run(p, i); var result = Signal.Start("Fixture"); result.SetResult(Paths.Read(p, "Config.Content")); return result; }
    }
    sealed class ThrowingHydrationFamily : NativeMappedFamily, IAdapterInvoker
    {
        public ThrowingHydrationFamily(Conductor owner) : base(owner, "Condenser") { }
        public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
            => throw new InvalidOperationException("hydration-invocation-marker");
    }
    static Conductor Owner() { var c = new Conductor(); c.MetadataConverter = o => o as IDictionary; c.InitializeMappedAdapters(_ => typeof(Fixture), null, null); return c; }
    static object D(params object[] values) => V.Dictionary(values);
    static object Step(string name, object content) => D("Name", name, "Adapter", "Storage.Probe", "Activity", "Read", "ExitAfterAdapter", true, "Config", D("Content", content));
    static object IterationPlan(object[] items) => D("Name", "Loop", "Adapter", "Condenser.Plan", "Path", "*.#.Steps.@", "Config", D("IterationArray", items, "Activity", "InvokePhase", "SkipRename", true, "Threading", D("Enabled", false)));
    static void CharacterizeMemory()
    {
        var observerField = typeof(ExecutionCondenser).GetField("TestStepObserver", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        foreach (var mode in new[] { "advance", "disabled", "returned-failure", "adapter-throw", "postprocess" })
        Check("memory-lifecycle-" + mode, () =>
        {
            var owner = Owner(); var target = Item(); var events = new List<string>();
            var memoryState = new object(); var stepState = new object();
            var begun = new List<object>(); var ended = new List<object>();
            var observed = new List<(object Step, Signal Result)>();
            var leaf = new Fixture { Run = (_, _) =>
            {
                events.Add("Adapter");
                if (mode == "adapter-throw") throw new InvalidOperationException("adapter-marker");
                var result = Signal.Start("CharacterizedLeaf");
                if (mode == "returned-failure") result.LogMessage("Critical", "returned-marker");
                else result.SetResult("{\"Value\":false}");
                return result;
            } };
            owner.GetFamily("Storage").RegisterAdapter(leaf, "Probe");
            var first = Step("First", 1); var last = Step("Last", 2);
            if (mode == "disabled") Paths.Write(first, "IsEnabled", false);
            if (mode == "postprocess") { Paths.Write(first, "ExitAfterAdapter", false); Paths.Write(first, "Format", "Json"); Paths.Write(first, "Key", "Stored"); }
            var phase = D("Steps", new[] { first, last });
            var priorObserver = observerField.GetValue(null);
            owner.SerialLifecycle = (action, request) =>
            {
                events.Add(action);
                if (action == "MemoryBegin") return memoryState;
                if (action == "StepBegin") { begun.Add(Paths.Read(request, "Plan")); return stepState; }
                if (action is "StepPrepare" or "StepPrepared" or "Enabled" or "StepEnd") Require(ReferenceEquals(Paths.Read(request, "State"), stepState), "step state identity");
                if (action == "StepEnd") ended.Add(Paths.Read(request, "Plan"));
                if (action == "MemoryEnd") Require(ReferenceEquals(Paths.Read(request, "State"), memoryState), "memory state identity");
                return null;
            };
            observerField.SetValue(null, (Action<Signal, object, Signal, Signal>)((i, s, r, o) => { Require(ReferenceEquals(i, target)); events.Add("Observe"); observed.Add((s, r)); }));
            try
            {
                var result = new MemoryCondenser(owner).Invoke("Memory", "Generate", owner.Signal, phase, target);
                bool failure = mode is "returned-failure" or "adapter-throw";
                Require(result.Failure() == failure && leaf.Calls == (failure || mode == "disabled" ? 1 : 2), "dispatch/stop outcome");
                Require(observed.Count == begun.Count && ended.Count == begun.Count, "cleanup cardinality");
                Require(ReferenceEquals(observed[0].Step, begun[0]), "observer must see original executed step");
                Require(ReferenceEquals(ended[0], failure ? begun[0] : begun[1]), "StepEnd must see current advanced step");
                if (!failure) Require(ended[^1] == null, "last StepEnd sees exhausted step");
                Require(events.IndexOf("Observe") < events.IndexOf("StepEnd") && events[^1] == "MemoryEnd", "finally order");
                Require(events.IndexOf("StepPrepare") < events.IndexOf("StepPrepared") && events.IndexOf("StepPrepared") < events.IndexOf("Enabled"), "preparation order");
                if (mode == "disabled") Require(observed[0].Result == null && events.IndexOf("StepEnd") < events.IndexOf("Adapter"), "disabled continue must clean up before next dispatch");
                else Require(observed[0].Result != null && observed[0].Result.Failure() == failure, "observed adapter result");
                if (mode == "postprocess") Require(observed[0].Result.Result is string && !ReferenceEquals(observed[0].Result, ((Graph)target.Pointer).Grid["Stored"]), "observer must not see postprocess result");
                if (failure) Require(!events.Contains("Harvest") && !events.Contains("Failure"), "mapped leaf failure returns without step catch or harvest");
                if (mode == "adapter-throw") Require(result.Entries.Any(e => e.Message.Contains("adapter-marker")), "mapped exception diagnostic");
            }
            finally { observerField.SetValue(null, priorObserver); owner.SerialLifecycle = null; }
        });
        foreach (var throwAt in new[] { "StepBegin", "Observe", "StepEnd", "MemoryEnd" })
        Check("memory-hook-throw-" + throwAt, () =>
        {
            var owner = Owner(); var events = new List<string>(); var priorObserver = observerField.GetValue(null);
            owner.GetFamily("Storage").RegisterAdapter(new Fixture(), "Probe");
            owner.SerialLifecycle = (action, _) => { events.Add(action); if (action == throwAt) throw new InvalidOperationException("hook-marker"); return null; };
            observerField.SetValue(null, (Action<Signal, object, Signal, Signal>)((i, s, r, o) => { events.Add("Observe"); if (throwAt == "Observe") throw new InvalidOperationException("hook-marker"); }));
            try
            {
                Signal result = null; Exception escaped = null;
                try { result = new MemoryCondenser(owner).Invoke("Memory", "Generate", owner.Signal, D("Steps", new[] { Step("One", 1) }), Item()); }
                catch (Exception error) { escaped = error; }
                Require(events[^1] == "MemoryEnd", "MemoryEnd must run");
                Require((escaped != null) == (throwAt == "MemoryEnd"), "only MemoryEnd exception escapes");
                if (escaped != null) Require(escaped.Message == "hook-marker");
                else Require(result.Failure() && result.Entries.Any(e => e.Message == "hook-marker"), "outer catch logs hook exception");
                Require(events.Contains("Observe") == (throwAt != "StepBegin"), "StepBegin is outside step try");
                Require(events.Contains("StepEnd") == (throwAt is "StepEnd" or "MemoryEnd"), "observer exception skips StepEnd");
                Require(!events.Contains("Failure"), "hook exception must bypass inner failure handler");
            }
            finally { observerField.SetValue(null, priorObserver); owner.SerialLifecycle = null; }
        });
        foreach (bool throwHydration in new[] { false, true })
        Check("memory-deferred-reference-restore-" + throwHydration, () =>
        {
            var owner = Owner(); var events = new List<string>(); var target = Item(); var suspension = new object();
            var leaf = new Fixture(); owner.GetFamily("Storage").RegisterAdapter(leaf, "Probe");
            var families = (IDictionary)typeof(Conductor).GetField("mapped", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(owner)!;
            var condenserFamily = families["Condenser"]; object originalStep = null; object hydratedStep = null; object config = null; bool restored = false;
            var first = Step("Deferred", true); Paths.Write(first, "DeferredHydrationPlan", "@");
            owner.SerialLifecycle = (action, request) =>
            {
                events.Add(action);
                if (action == "StepBegin" && originalStep == null) originalStep = Paths.Read(request, "Plan");
                if (action == "StepPrepare") { config = Paths.Read(Paths.Read(request, "Plan"), "Config"); return config; }
                if (action == "HydrationSuspend")
                {
                    Require(ReferenceEquals(Paths.Read(Paths.Read(request, "Value"), "Config"), config), "hydration config identity");
                    if (throwHydration) families["Condenser"] = new ThrowingHydrationFamily(owner);
                    return suspension;
                }
                if (action == "HydrationRestore") { families["Condenser"] = condenserFamily; restored = true; Require(ReferenceEquals(Paths.Read(request, "State"), suspension)); }
                if (action == "CloneContext") { Require(ReferenceEquals(Paths.Read(request, "Plan"), originalStep), "CloneContext precedes replacement"); hydratedStep = Paths.Read(request, "Value"); }
                if (action == "StepPrepared") Require(restored && ReferenceEquals(Paths.Read(request, "Plan"), hydratedStep) && ReferenceEquals(Paths.Read(request, "Value"), config), "prepared uses hydrated reference and original config");
                return null;
            };
            try
            {
                var result = new MemoryCondenser(owner).Invoke("Memory", "Generate", owner.Signal, D("Steps", new[] { first }), target);
                Require(restored && events.IndexOf("HydrationSuspend") < events.IndexOf("HydrationRestore"), "suspend/restore pair");
                Require(result.Failure() == throwHydration && leaf.Calls == (throwHydration ? 0 : 1), "hydration outcome/dispatch");
                if (throwHydration) Require(!events.Contains("CloneContext") && !events.Contains("StepPrepared") && events.Contains("Failure"), "thrown invocation must reach step catch");
                else Require(hydratedStep != null && events.IndexOf("HydrationRestore") < events.IndexOf("CloneContext") && events.IndexOf("CloneContext") < events.IndexOf("StepPrepared"), "replacement order");
                Require(events[^1] == "MemoryEnd");
            }
            finally { families["Condenser"] = condenserFamily; owner.SerialLifecycle = null; }
        });
        foreach (var mode in new[] { "invalid", "lowercase", "inline", "explicit" })
        Check("memory-policy-route-" + mode, () =>
        {
            var owner = Owner(); var leaf = new Fixture(); owner.GetFamily("Storage").RegisterAdapter(leaf, "Probe");
            var events = new List<string>(); Signal observedResult = null; var priorObserver = observerField.GetValue(null);
            owner.SerialLifecycle = (action, _) => { events.Add(action); return null; };
            observerField.SetValue(null, (Action<Signal, object, Signal, Signal>)((i, s, r, o) => observedResult = r));
            var step = Step("Policy", 1);
            Paths.Write(step, "Config." + (mode == "lowercase" ? "execution" : "Execution"), mode == "invalid" || mode == "lowercase" ? D("MaxAttempts", 0) : D());
            if (mode == "explicit") step = D("Name", "Policy", "Adapter", "Condenser.Execution", "Activity", "Execute", "Config", D("Execution", D(), "Operation", Step("Unsupported", 1)));
            try
            {
                var result = new MemoryCondenser(owner).Invoke("Memory", "Generate", owner.Signal, D("Steps", new[] { step }), Item());
                Require(result.Failure() == (mode != "lowercase") && leaf.Calls == (mode == "lowercase" ? 1 : 0), "exact policy route/effects");
                Require(events.Contains("StepPrepare") == (mode != "invalid"), "invalid policy precedes preparation");
                if (mode != "lowercase")
                {
                    var summary = result.GetProperty("ExecutionSummary");
                    Require(V.String(summary, "Reason") == "InvalidPolicy" && Convert.ToInt32(Paths.Read(summary, "AttemptsStarted")) == 0, "summary reason/attempts");
                    Require(observedResult != null && ReferenceEquals(summary, observedResult.GetProperty("ExecutionSummary")), "observed policy/adapter summary identity");
                }
                else Require(result.GetProperty("ExecutionSummary") == null);
            }
            finally { observerField.SetValue(null, priorObserver); owner.SerialLifecycle = null; }
        });
        Check("memory-strict-enabled-truth", () =>
        {
            Require(!MemoryCondenser.TestAllTrue(Array.Empty<object>(), "invalid"), "empty precedes operator validation");
            bool invalid = false; try { MemoryCondenser.TestAllTrue(true, "invalid"); } catch (ArgumentException) { invalid = true; }
            Require(invalid && MemoryCondenser.TestAllTrue(new object[] { true, " TRUE " }, " and "));
            Require(V.Truth(1) && !MemoryCondenser.TestAllTrue(1, "And"), "enabled is textual true, not generic truth");
        });
        Check("memory-keyed-stage-failure", () =>
        {
            var owner = Owner(); var target = Item(); var events = new List<string>(); var leaf = new Fixture();
            owner.GetFamily("Storage").RegisterAdapter(leaf, "Probe");
            var step = Step("MissingPath", "{\"Present\":1}"); Paths.Write(step, "ExitAfterAdapter", false); Paths.Write(step, "Format", "Json"); Paths.Write(step, "Key", "Stored"); Paths.Write(step, "Path", "Missing"); Paths.Write(step, "HydrationPlan", "@");
            Signal beforeStage = null;
            owner.SerialLifecycle = (action, request) => { events.Add(action); if (action == "Postprocess") { events.Add("Stage:" + V.String(request, "Value")); beforeStage = ((Graph)target.Pointer).Grid["Stored"]; } return null; };
            try
            {
                var result = new MemoryCondenser(owner).Invoke("Memory", "Generate", owner.Signal, D("Steps", new[] { step, Step("Never", 2) }), target);
                Require(result.Failure() && leaf.Calls == 1 && beforeStage != null && ReferenceEquals(((Graph)target.Pointer).Grid["Stored"], beforeStage), "failed stage must not replace keyed success");
                Require(events.Contains("Stage:Path") && !events.Contains("Stage:HydrationPlan") && !events.Contains("Harvest"), "stage failure stops pipeline/harvest");
            }
            finally { owner.SerialLifecycle = null; }
        });
    }
    static void CharacterizePlan()
    {
        Check("plan-filter-native-boundaries", () =>
        {
            foreach (var value in new object[] { false, 'x', 1, 1L, 1f, 1d, 1m, "false" })
            {
                var criterion = PlanCondenser.ResolveIterationEquals(D("Path", " Flag ", "Operator", " equals ", "Value", value));
                Require(ReferenceEquals(Paths.Read(criterion, "Value"), value) && V.String(criterion, "Path") == "Flag", "native scalar and normalized path");
            }
            foreach (var value in new object[] { null, new object[0], D("Nested", true) })
            {
                bool rejected = false;
                try { PlanCondenser.ResolveIterationEquals(D("Path", "Flag", "Operator", "Equals", "Value", value)); } catch (ArgumentException) { rejected = true; }
                Require(rejected, "structured/null Equals value rejected");
            }
            var owner = new PlanCondenser(Owner());
            var criteria = new[] { D("Path", "Missing,'Flag'", "Default", false) };
            var filtered = owner.TestIterationFilter(Signal.Start("Filter"), D("Flag", true), criteria, "And");
            Require(!filtered.Failure() && filtered.Result is true, "comma candidate and quoted member");
            var fallback = owner.TestIterationFilter(Signal.Start("Fallback"), D("Flag", null), new[] { D("Path", "Flag", "Default", true) }, "And");
            Require(!fallback.Failure() && fallback.Result is true, "null uses legacy default");
            var failure = owner.TestIterationFilter(Signal.Start("NoShortCircuit"), D("Flag", false), new[] { D("Path", "Flag", "Default", false), D("Path", "Rows[Id='x'].Flag", "Default", false) }, "And");
            Require(failure.Failure() && failure.Entries.Any(e => e.Message.Contains("array key")), "later malformed path still evaluated after false");
        });
        Check("plan-order-native-boundaries", () =>
        {
            var owner = new PlanCondenser(Owner());
            var rows = new[] { D("Id", "A", "Key", 2d), D("Id", "B", "Key", 1m), D("Id", "C", "Key", 2L), D("Id", "N", "Key", null) };
            var plan = IterationPlan(rows); Paths.Write(plan, "Config.OrderBy", "Key"); Paths.Write(plan, "Config.Limit", 3L);
            string before = V.Json(plan);
            Require(string.Join(",", owner.SelectIterations(plan, Signal.Start("Order")).Select(r => V.String(r, "Id"))) == "A,C,B", "Double/Decimal/integer stable default descending then Int64 limit");
            Require(V.Json(plan) == before, "selection leaves input unchanged");
            Paths.Write(plan, "Config.IterationArray", new[] { D("Key", 1f) });
            bool singleRejected = false; try { owner.SelectIterations(plan, Signal.Start("Single")); } catch (ArgumentException) { singleRejected = true; }
            Require(singleRejected, "Single ordering key remains unsupported");
            Paths.Write(plan, "Config.IterationArray", rows); Paths.Write(plan, "Config.Limit", 1d);
            bool doubleLimitRejected = false; try { owner.SelectIterations(plan, Signal.Start("Limit")); } catch (ArgumentException) { doubleLimitRejected = true; }
            Require(doubleLimitRejected, "numeric-looking Double limit remains unsupported");
        });
        Check("plan-selected-identity-before-rename", () =>
        {
            var conductor = Owner(); var target = Item(); var source = new[] { Step("Original", false) };
            ((Graph)target.Pointer).RegisterResultAsSignal("Steps", source);
            var plan = D("Name", "Parent", "Path", "*.#.Steps.@", "Config", D()); var state = new object(); object selected = null;
            conductor.SerialLifecycle = (action, request) =>
            {
                if (action == "SelectedPrepare") { Require(!ReferenceEquals(Paths.Read(request, "Value"), source), "prepare receives cloned data"); return state; }
                if (action == "SelectedComplete")
                {
                    Require(ReferenceEquals(Paths.Read(request, "State"), state) && ReferenceEquals(Paths.Read(Paths.Read(request, "Value"), "Source"), source), "selected state/source identity");
                    selected = Paths.Read(Paths.Read(request, "Value"), "Steps");
                    Require(V.String(V.Items(selected)[0], "Name") == "Original", "complete precedes rename");
                }
                return null;
            };
            try
            {
                var result = new PlanCondenser(conductor).ResolveInsertPhaseSteps(conductor.Signal, conductor.Signal, plan, target);
                Require(!result.Failure() && ReferenceEquals(result.Result, selected) && V.String(V.Items(result.Result)[0], "Name") == "Parent_Original");
                Require(V.String(source[0], "Name") == "Original", "selected rename isolates source");
            }
            finally { conductor.SerialLifecycle = null; }
        });
        foreach (var mode in new[] { "exports", "missing", "PhaseBegin", "PhaseEnd" })
        Check("plan-phase-lifecycle-" + mode, () =>
        {
            var conductor = Owner(); var target = Item(); var graph = (Graph)target.Pointer;
            graph.RegisterResultAsSignal("First", false); graph.RegisterResultAsSignal("Second", 0);
            var phase = D("Steps", Array.Empty<object>()); var state = new object(); var events = new List<string>();
            conductor.SerialLifecycle = (action, request) =>
            {
                events.Add(action);
                if (action == "PhaseEnd") Require(ReferenceEquals(Paths.Read(request, "State"), state), "phase state identity");
                if (action == mode) throw new InvalidOperationException("phase-hook-marker");
                return action == "PhaseBegin" ? state : null;
            };
            try
            {
                Signal result = null; Exception escaped = null;
                try { result = new PlanCondenser(conductor).InvokePhase(conductor.Signal, phase, target, mode == "missing" ? new[] { "Absent" } : new[] { "Second", "First" }); }
                catch (Exception error) { escaped = error; }
                Require((escaped != null) == (mode is "PhaseBegin" or "PhaseEnd"), "phase begin/end escape boundaries");
                Require(events.Contains("PhaseEnd") == (mode != "PhaseBegin"), "PhaseBegin remains outside try");
                if (mode == "exports")
                {
                    var exports = V.Items(Paths.Read(result.Result, "ExportedResults"));
                    Require(!result.Failure() && V.String(exports[0], "Key") == "Second" && Paths.Read(exports[0], "Result") is 0 && Paths.Read(exports[1], "Result") is false, "ordered typed exports");
                }
                if (mode == "missing") Require(result.Failure() && result.Entries.Any(e => e.Message.Contains("Absent")), "missing export fails");
            }
            finally { conductor.SerialLifecycle = null; }
        });
        foreach (var policy in new[] { "Stop", "Continue", "StateContinue", "Fatal", "Unknown" })
        Check("plan-serial-policy-summary-" + policy, () =>
        {
            var conductor = Owner(); var target = Item(); Fixture leaf = null;
            leaf = new Fixture { Run = (_, _) => { var result = Signal.Start("PolicyLeaf"); if (leaf.Calls == 1) result.LogMessage("Critical", "item-failure"); else result.SetResult(true); return result; } };
            conductor.GetFamily("Storage").RegisterAdapter(leaf, "Probe"); ((Graph)target.Pointer).RegisterResultAsSignal("Steps", new[] { Step("Leaf", 1) });
            var plan = IterationPlan(new object[] { 1, 2 }); Paths.Write(plan, "Config.OnIterationFailure", policy == "Continue" ? "Continue" : "Stop");
            var events = new List<string>(); var outcomes = new List<object>();
            conductor.SerialLifecycle = (action, request) =>
            {
                if (ReferenceEquals(Paths.Read(request, "Plan"), plan)) events.Add(action);
                if (action == "PlanBegin" && ReferenceEquals(Paths.Read(request, "Plan"), plan) && policy == "StateContinue") return D("Execution", D("Action", "Continue"));
                if (action == "IterationEnd")
                {
                    var data = Paths.Read(request, "Value");
                    if (policy is "Fatal" or "Unknown") Paths.Write(data, "FailureKind", "Fatal");
                    var outcome = D("Index", Paths.Read(data, "Index"), "Attempted", policy == "Unknown" ? false : Paths.Read(data, "Attempted"), "AttemptKnown", policy != "Unknown", "Completed", !((Signal)Paths.Read(request, "Op")).Failure(), "FailureKind", Paths.Read(data, "FailureKind"), "CleanupComplete", Paths.Read(data, "CleanupComplete"));
                    outcomes.Add(outcome); return outcome;
                }
                return null;
            };
            try
            {
                var result = new PlanCondenser(conductor).Invoke("Plan", "IteratePhase", conductor.Signal, plan, target);
                int expected = policy is "Continue" or "StateContinue" ? 2 : 1; var summary = result.GetProperty("IterationSummary");
                Require(result.Failure() && leaf.Calls == expected && Convert.ToInt32(Paths.Read(summary, "Selected")) == 2, "policy effects/aggregate failure");
                int attempted = policy == "Unknown" ? 0 : expected; int unknown = policy == "Unknown" ? 1 : 0;
                Require(Convert.ToInt32(Paths.Read(summary, "Attempted")) == attempted && Convert.ToInt32(Paths.Read(summary, "Succeeded")) == expected - 1 && Convert.ToInt32(Paths.Read(summary, "Failed")) == attempted - (expected - 1) && Convert.ToInt32(Paths.Read(summary, "Unstarted")) == 2 - attempted - unknown && Convert.ToInt32(Paths.Read(summary, "Unknown")) == unknown, "summary counters");
                Require(ReferenceEquals(V.Items(Paths.Read(summary, "Outcomes"))[0], outcomes[0]) && Equals(result.GetProperty("IterationFatal"), true) == (policy is "Fatal" or "Unknown"), "outcome/fatal identity");
                Require(events[0] == "PlanBegin" && events[1] == "IterationSelected" && events[^1] == "PlanEnd", "coordinator hook order");
            }
            finally { conductor.SerialLifecycle = null; }
        });
        Check("plan-empty-before-threading-validation", () =>
        {
            var conductor = Owner(); var events = new List<string>(); var plan = IterationPlan(Array.Empty<object>()); Paths.Write(plan, "Config.Threading.Enabled", "invalid");
            conductor.SerialLifecycle = (action, _) => { events.Add(action); return null; };
            try { var result = new PlanCondenser(conductor).Invoke("Plan", "IteratePhase", conductor.Signal, plan, Item()); Require(!result.Failure() && Convert.ToInt32(Paths.Read(result.GetProperty("IterationSummary"), "Selected")) == 0 && string.Join(",", events) == "PlanBegin,IterationSelected,PlanEnd"); }
            finally { conductor.SerialLifecycle = null; }
        });
        Check("plan-iteration-alternate-item-custom-outcome", () =>
        {
            var conductor = Owner(); var source = Item(); var alternate = Item(); var state = D("Item", alternate); var values = new object[] { false }; var custom = D("Index", 0, "Attempted", true, "AttemptKnown", false, "Completed", true, "FailureKind", "None", "CleanupComplete", true);
            var leaf = new Fixture(); conductor.GetFamily("Storage").RegisterAdapter(leaf, "Probe"); ((Graph)alternate.Pointer).RegisterResultAsSignal("Steps", new[] { Step("Leaf", 1) });
            var plan = IterationPlan(values); object clone = null; var events = new List<string>();
            conductor.SerialLifecycle = (action, request) =>
            {
                if (action is "IterationBegin" or "IterationContext" or "IterationEnd") events.Add(action);
                if (action == "IterationBegin") { Require(ReferenceEquals(Paths.Read(request, "Item"), source)); return state; }
                if (action == "IterationContext") { clone = Paths.Read(request, "Plan"); Require(ReferenceEquals(Paths.Read(request, "Item"), alternate) && ReferenceEquals(Paths.Read(request, "State"), state)); }
                if (action == "IterationEnd") { var data = Paths.Read(request, "Value"); Require(ReferenceEquals(Paths.Read(request, "State"), state) && Paths.Read(data, "ResultSignal") is Signal && V.String(data, "FailureKind") == "None"); return custom; }
                return null;
            };
            try
            {
                var result = new PlanCondenser(conductor).InvokeIteration(conductor.Signal, source, plan, values[0], 0, "Chosen", values);
                var iteration = ((Graph)alternate.Pointer).Grid["Chosen"];
                Require(!result.Failure() && ReferenceEquals(result.Result, custom) && ReferenceEquals(result.GetProperty("IterationOutcome"), custom), "hook outcome used by identity");
                Require(leaf.Calls == 1 && ReferenceEquals(leaf.LastItem, alternate) && iteration.Result is false && Equals(iteration.GetProperty("IterationIndex"), 0) && ReferenceEquals(iteration.GetProperty("IterationArray"), values), "alternate graph/iteration context");
                Require(!ReferenceEquals(clone, plan) && V.String(clone, "Activity") == "InvokePhase" && !Paths.TryRead(plan, "Activity", out _) && string.Join(",", events) == "IterationBegin,IterationContext,IterationEnd", "clone isolation and lifecycle");
            }
            finally { conductor.SerialLifecycle = null; }
        });
        foreach (var throwAt in new[] { "none", "IterationBegin", "IterationEnd", "PlanBegin", "PlanEnd" })
        Check("plan-failure-hook-boundary-" + throwAt, () =>
        {
            var conductor = Owner(); var events = new List<string>();
            conductor.SerialLifecycle = (action, _) => { events.Add(action); if (action == throwAt) throw new InvalidOperationException("plan-hook-marker"); return null; };
            try
            {
                Signal result = null; Exception escaped = null;
                try
                {
                    var owner = new PlanCondenser(conductor);
                    result = throwAt.StartsWith("Plan") ? owner.Invoke("Plan", null, conductor.Signal, D(), Item()) : owner.InvokeIteration(conductor.Signal, Item(), D("Adapter", "Invalid", "Config", D("Activity", "InvokePhase")), 1, 0, "Attempt", new object[] { 1 });
                }
                catch (Exception error) { escaped = error; }
                Require((escaped != null) == (throwAt is "IterationEnd" or "PlanEnd"), "finally hook escapes, begin is caught");
                Require(events.Contains(throwAt.StartsWith("Plan") ? "PlanEnd" : "IterationEnd"), "end hook runs after earlier failure");
                if (throwAt == "none") { var outcome = result.GetProperty("IterationOutcome"); Require(result.Failure() && Paths.Read(outcome, "Attempted") is false && V.String(outcome, "FailureKind") == "Fatal" && Paths.Read(outcome, "CleanupComplete") is true, "invalid adapter after registration is nonattempted Fatal"); }
            }
            finally { conductor.SerialLifecycle = null; }
        });
        Check("plan-copy-property-summary-precedence", () =>
        {
            var owner = Owner(); var item = Item(); var failed = new ExecutionCondenser(owner).Invoke("Execution", "Execute", owner.Signal, D(), item);
            var constructor = typeof(SovereignTrust.Foundation.Utilities.Adapters.Condenser.Execution.ExecutionSummary).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single();
            var successful = constructor.Invoke(new object[] { Guid.NewGuid(), "Succeeded", "test", 0, 0L, 0L, 0L, null, true, new List<SovereignTrust.Foundation.Utilities.Adapters.Condenser.Execution.ExecutionAttemptSummary>(), null });
            var from = Signal.Start("Success"); from.AddProperty("ExecutionSummary", successful); var marker = new object(); from.AddProperty("FailureHandling", marker);
            var to = Signal.Start("Destination"); var failureSummary = failed.GetProperty("ExecutionSummary"); to.AddProperty("ExecutionSummary", failureSummary);
            PlanCondenser.CopyProperties(from, to); Require(ReferenceEquals(to.GetProperty("ExecutionSummary"), failureSummary) && ReferenceEquals(to.GetProperty("FailureHandling"), marker), "success cannot replace earlier failure; other properties copied");
            PlanCondenser.CopyProperties(failed, from); Require(ReferenceEquals(from.GetProperty("ExecutionSummary"), failureSummary), "later failure can replace success");
        });
        Check("plan-async-and-threading-handoff", () =>
        {
            var conductor = Owner(); var owner = new PlanCondenser(conductor); var events = new List<string>();
            conductor.SerialLifecycle = (action, _) => { events.Add(action); return null; };
            try
            {
                var asyncResult = owner.Invoke("Plan", "GetPhaseStatus", conductor.Signal, D(), Item());
                Require(asyncResult.Failure() && owner.NativeAsyncInvocations == 1 && string.Join(",", events) == "PlanBegin,PlanEnd", "async partial handles missing task ID exactly once");
                events.Clear(); var target = Item(); var leaf = new Fixture(); conductor.GetFamily("Storage").RegisterAdapter(leaf, "Probe"); ((Graph)target.Pointer).RegisterResultAsSignal("Steps", new[] { Step("Leaf", 1) });
                ((Graph)conductor.Signal.Pointer).RegisterResultAsSignal("EnvironmentDetails", D("Config", D("SupportParallelism", false)));
                var plan = IterationPlan(new object[] { 1, 2 }); Paths.Write(plan, "Config.Threading.Enabled", true);
                var result = owner.Invoke("Plan", "IteratePhase", conductor.Signal, plan, target);
                Require(!result.Failure() && leaf.Calls == 2 && Convert.ToInt32(Paths.Read(result.GetProperty("IterationSummary"), "Succeeded")) == 2 && owner.NativeAsyncInvocations == 1, "unsupported parallelism serial fallback uses shared iteration code");
            }
            finally { conductor.SerialLifecycle = null; }
        });
    }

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
        Check("native-st-forwarding-five-contexts", () =>
        {
            var leaf = new Fixture { Run = (p, i) => { var result = Signal.Start("Forwarded", i); result.SetResult(p); return result; } };
            c.GetFamily("Conduction").RegisterAdapter(leaf, "ST"); var p = D("Name", "Nested");
            var result = c.InvokeFamily("Condenser", "Conduction", "ST", conduction, p, item);
            Require(!result.Failure() && !result.HasResult() && leaf.Calls == 1, "Conduction forwarding intentionally discards the leaf result");
            Require(leaf.LastSlot == "ST" && leaf.LastActivity == "ST" && ReferenceEquals(leaf.LastConduction, conduction)
                && ReferenceEquals(leaf.LastPlan, p) && ReferenceEquals(leaf.LastItem, item), "five forwarded contexts");
        });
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
        CharacterizeMemory();
        CharacterizePlan();
        var root = Path.Combine(Path.GetDirectoryName(receipt)!, "files-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root); var secondary = Path.Combine(root, "secondary"); Directory.CreateDirectory(secondary);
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
        File.WriteAllText(receipt, V.Json(D("Pass", checks.Count - failed, "Fail", failed, "Total", checks.Count, "Checks", checks.ToArray().Select(o => o.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(o))).ToArray(), "Core", typeof(Conductor).Assembly.Location, "CoreSha256", Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(Conductor).Assembly.Location)))), true));
        Console.WriteLine($"Wave4 {checks.Count - failed}/{failed}/{checks.Count}"); return failed == 0 ? 0 : 1;
    }
    public static int Main(string[] args) => Run(args[0], args.Length > 1 && args[1] == "--deliberate");
}
