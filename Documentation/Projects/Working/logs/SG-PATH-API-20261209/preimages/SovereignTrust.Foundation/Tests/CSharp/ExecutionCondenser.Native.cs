using System.Collections;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using SovereignTrust.Foundation.Utilities.Adapters.Condenser.Execution;
using EC = SovereignTrust.Foundation.Utilities.Adapters.Condenser.Execution.ExecutionContext;

static class ExecutionNativeTests
{
    static readonly List<object> results = new();
    static string[] selectedPrefixes = Array.Empty<string>();
    static Dictionary<string, object?> Bag(params object?[] pairs)
    { var b = new Dictionary<string, object?>(StringComparer.Ordinal); for (int i = 0; i < pairs.Length; i += 2) b.Add((string)pairs[i]!, pairs[i + 1]); return b; }
    static void Assert(bool condition, string assertion) { if (!condition) throw new Exception(assertion); }
    static void Throws(Action action, string assertion)
    { try { action(); } catch (ArgumentException) { return; } throw new Exception(assertion); }
    static void Check(string name, Action action)
    { if (selectedPrefixes.Length > 0 && !selectedPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal))) return; try { action(); results.Add(new { Name = name, Pass = true }); } catch (Exception e) { results.Add(new { Name = name, Pass = false, Assertion = e.Message }); } }
    static ExecutionAttemptOutcome Success(object? result = null) => new(ExecutionDisposition.Succeeded, result: result);
    static ExecutionAttemptOutcome Busy(TimeSpan? retry = null) => new(ExecutionDisposition.TransientFailure, ExecutionAcceptance.NotAccepted, ExecutionReplay.NotAcceptedOnly, retryAfter: retry, providerCode: "TestBusy");
    static ExecutionBinding Binding(Func<EC, CancellationToken, ExecutionAttemptOutcome> callback, string scope = "r", string classifier = "TerminalOnly") => new("http://localhost", scope, classifier, callback);
    static Dictionary<string, object?> Service(string name = "s", int capacity = 1, int queue = 100, string resource = "r", string authority = "http://localhost", string classifier = "TerminalOnly")
        => Bag("Name", name, "Authority", authority, "ResourceScope", resource, "MaxConcurrency", capacity, "QueueLimit", queue, "Classifier", classifier);
    static ServiceAdmissionRegistry Registry(params object[] definitions) { var r = new ServiceAdmissionRegistry(); r.Register(definitions.Length == 0 ? new object[] { Service() } : definitions); return r; }
    sealed class Clock : IExecutionClock
    {
        public long MonotonicMs { get; set; }
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.Parse("2026-11-20T00:00:00Z");
        public Action<int>? OnDelay;
        public List<int> Delays { get; } = new();
        public void Delay(int milliseconds, CancellationToken cancellation)
        { cancellation.ThrowIfCancellationRequested(); OnDelay?.Invoke(milliseconds); cancellation.ThrowIfCancellationRequested(); Delays.Add(milliseconds); MonotonicMs += milliseconds; }
    }
    static void WaitUntil(Func<bool> predicate, string assertion)
    { Assert(SpinWait.SpinUntil(predicate, 3000), assertion); }
    static Thread Start(Action action, List<Exception> errors)
    { var t = new Thread(() => { try { action(); } catch (Exception e) { lock (errors) errors.Add(e); } }); using (System.Threading.ExecutionContext.SuppressFlow()) t.Start(); return t; }
    static void Join(Thread thread, string assertion) => Assert(thread.Join(5000), assertion);
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static (WeakReference Payload, ExecutionSummary Summary, TaskCompletionSource<byte[]> Terminal) PendingAmbientProbe(ServiceAdmissionRegistry registry)
    {
        var ambient = new AsyncLocal<object?>();
        object payload = new byte[1024 * 1024];
        var weak = new WeakReference(payload);
        var terminal = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        ambient.Value = payload;
        var result = new ExecutionEngine(registry).Execute(Bag("Service", "s"), Binding((_, _) => new ExecutionAttemptOutcome(ExecutionDisposition.Unknown, cleanupComplete:false, cancellationAcknowledged:false, pendingTermination:terminal.Task)));
        ambient.Value = null;
        return (weak, result.Summary, terminal);
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static (WeakReference Payload, ExecutionSummary Summary) CompletedPayloadProbe(ServiceAdmissionRegistry registry)
    {
        object payload = new byte[1024 * 1024];
        var weak = new WeakReference(payload);
        var result = new ExecutionEngine(registry).Execute(Bag(), Binding((_, _) => new ExecutionAttemptOutcome(ExecutionDisposition.Succeeded, result:payload, finalSignal:new object[] {payload})));
        return (weak, result.Summary);
    }

    public static int Main(string[] args)
    {
        selectedPrefixes = args.Where(argument => argument.StartsWith("--prefix=", StringComparison.Ordinal)).Select(argument => argument["--prefix=".Length..]).ToArray();
        Check("Policy.DefaultAndDerived", () => {
            var p = ExecutionPolicy.Parse(Bag()); Assert(p.MaxAttempts == 1 && p.TotalTimeoutMs == 60000 && p.AttemptTimeoutMs == 30000 && p.QueueTimeoutMs == 10000 && p.Jitter == "Full" && p.RespectRetryAfter && p.Service == null, "empty policy defaults");
            p = ExecutionPolicy.Parse(Bag("TotalTimeoutMs", 7)); Assert(p.AttemptTimeoutMs == 7 && p.QueueTimeoutMs == 7, "omitted limits derive from total");
            p = ExecutionPolicy.Parse(JsonDocument.Parse("{\"MaxAttempts\":20,\"QueueTimeoutMs\":0}").RootElement); Assert(p.MaxAttempts == 20 && p.QueueTimeoutMs == 0, "typed JSON integers");
        });
        foreach (string member in new[] { "Version", "MaxAttempts", "TotalTimeoutMs", "AttemptTimeoutMs", "QueueTimeoutMs", "BaseDelayMs", "MaxDelayMs" })
        {
            foreach (object? value in new object?[] { null, "1", true, 1.0, -1, long.MaxValue })
            {
                string label = value == null ? "null" : value.GetType().Name + "." + value;
                Check("Policy." + member + ".Reject." + label, () => Throws(() => ExecutionPolicy.Parse(Bag(member, value)), "reject wrong type/range " + member));
            }
        }
        Check("Policy.SchemaBounds", () => {
            foreach (var bad in new[] { Bag("version", 1), Bag("Unknown", 1), Bag("Service", " "), Bag("Service", new string('s', 129)), Bag("Jitter", "full"), Bag("RespectRetryAfter", "true"), Bag("Version", 2), Bag("MaxAttempts", 0), Bag("MaxAttempts", 21), Bag("TotalTimeoutMs", 0), Bag("TotalTimeoutMs", 3600001), Bag("TotalTimeoutMs", 100, "AttemptTimeoutMs", 101), Bag("TotalTimeoutMs", 100, "QueueTimeoutMs", 101), Bag("BaseDelayMs", 500, "MaxDelayMs", 499) })
                Throws(() => ExecutionPolicy.Parse(bad), "strict policy bounds");
            Throws(() => ExecutionPolicy.Parse(JsonDocument.Parse("{\"MaxAttempts\":1.0}").RootElement), "floating JSON number rejected");
            Throws(() => ExecutionPolicy.Parse(JsonDocument.Parse("{\"MaxAttempts\":1,\"MaxAttempts\":2}").RootElement), "raw JsonElement duplicate visible/rejected");
        });
        Check("Policy.DelaySaturation", () => {
            var p = ExecutionPolicy.Parse(Bag("BaseDelayMs", 60000, "MaxDelayMs", 300000));
            Assert(p.DelayCap(1) == 60000 && p.DelayCap(2) == 120000 && p.DelayCap(4) == 300000 && p.DelayCap(int.MaxValue) == 300000, "overflow safe saturation");
        });
        Check("Service.StrictSchema", () => {
            foreach (var bad in new[] { Bag(), Bag("Name", "a", "Authority", "http://localhost", "ResourceScope", "r", "Scope", "CrossProcess"), Service(authority: "http://user:password@localhost"), Service(authority: "http://localhost/path"), Service(authority: "http://localhost/?x=1"), Service(authority: "file:///tmp/"), Service(capacity: 0), Service(queue: 10001), Service(classifier: "untrusted"), Service(resource: " ") })
                Throws(() => { using var r = Registry(bad); }, "strict service schema");
            Assert(ExecutionService.CanonicalAuthority("HTTP://LOCALHOST:80/") == "http://localhost", "canonical scheme/host/default port");
        });
        Check("Service.AliasesAndAtomicRegistration", () => {
            using var r = Registry(Service("a", authority: "HTTP://LOCALHOST:80/"), Service("b"));
            using var a = r.Acquire("a", 0, default).Lease!;
            Assert(r.Acquire("b", 0, default).Reason == "NestedAcquisition", "same call chain cannot acquire alias");
            Assert(r.Snapshot("a") == r.Snapshot("b") && r.Snapshot("a").Active == 1, "aliases share capacity");
            Throws(() => r.Register(new object[] { Service("c", resource: "other"), Service("d", capacity: 2) }), "conflicting definitions rejected");
            Throws(() => r.Resolve("c", "http://localhost", "other", "TerminalOnly"), "failed batch installs nothing");
            Throws(() => r.Register(new object[] { Service("a") }), "duplicate alias rejected");
            Throws(() => r.Resolve("a", "http://other", "r", "TerminalOnly"), "authority mismatch");
            Throws(() => r.Resolve("a", "http://localhost", "wrong", "TerminalOnly"), "scope mismatch");
            Throws(() => r.VerifyIdentity(Environment.ProcessId + 1, ServiceAdmissionRegistry.RuntimeClosureId, r.InstanceId), "wrong process");
            Throws(() => r.VerifyIdentity(Environment.ProcessId, Guid.NewGuid(), r.InstanceId), "wrong closure");
            Throws(() => r.VerifyIdentity(Environment.ProcessId, ServiceAdmissionRegistry.RuntimeClosureId, Guid.NewGuid()), "wrong registry");
        });
        Check("Engine.PolicyBeforeEntry", () => {
            using var r = Registry(); int calls = 0; var engine = new ExecutionEngine(r);
            var result = engine.Execute(Bag("MaxAttempts", 0), Binding((_, _) => { calls++; return Success(); }));
            Assert(result.Summary.Reason == "InvalidPolicy" && result.Summary.AttemptsStarted == 0 && calls == 0 && r.Snapshot("s").Active == 0, "invalid policy has no marker/lease");
            result = engine.Execute(Bag("Service", "missing"), Binding((_, _) => { calls++; return Success(); }));
            Assert(result.Summary.Reason == "InvalidService" && calls == 0, "unknown service no entry");
            result = engine.Execute(Bag(), new ExecutionBinding("http://localhost", "r", "TerminalOnly", (_, _) => { calls++; return Success(); }, false));
            Assert(result.Summary.Reason == "InvalidService" && calls == 0, "remote job lifetime rejected");
        });
        Check("Engine.RetryDiagnosticsResultAndOwner", () => {
            using var r = Registry(); var clock = new Clock(); int calls = 0, owner = Environment.CurrentManagedThreadId; Guid operation = Guid.Empty, token = Guid.Empty; var ids = new HashSet<Guid>();
            var result = new ExecutionEngine(r, clock).Execute(Bag("Service", "s", "MaxAttempts", 3, "Jitter", "None"), Binding((ctx, _) => {
                Assert(Environment.CurrentManagedThreadId == owner && ctx.OwnerManagedThreadId == owner, "owner thread preserved");
                if (calls == 0) { operation = ctx.OperationId; token = ctx.RetryOwnerToken; }
                Assert(ctx.OperationId == operation && ctx.RetryOwnerToken == token && ids.Add(ctx.AttemptId), "stable operation/owner, distinct attempts");
                return calls++ == 0 ? Busy() : Success(false);
            }));
            Assert(result.Success && result.FinalAttempt!.HasResult && result.FinalAttempt.Result is false && result.Diagnostics[0].Disposition == ExecutionDisposition.TransientFailure, "false result and isolated failed attempt");
            Assert(result.Summary.AttemptsStarted == 2 && result.Summary.AttemptsCompleted == 2 && result.Summary.RetryCount == 1 && result.Summary.DelayMs == 250 && r.Snapshot("s").Active == 0, "retry accounting/release");
        });
        Check("Engine.ResultShapes", () => {
            using var r = Registry();
            foreach (object? value in new object?[] { false, 0, "", Array.Empty<object>(), new[] { 1, 2 }, null }) {
                var result = new ExecutionEngine(r).Execute(Bag(), Binding((_, _) => Success(value)));
                Assert(result.Success && ReferenceEquals(result.FinalAttempt!.Result, value) && result.FinalAttempt.HasResult == (value != null), "opaque result is exact; null absent");
                Assert(result.Diagnostics[0].Result == null && !result.Diagnostics[0].HasResult && result.Summary.Diagnostics[0].Result == null, "successful payload stays solely in final operation result");
            }
        });
        Check("Engine.FailedDiagnosticsDiscardPayload", () => {
            using var r = Registry();
            var sentinel = new byte[] { 11, 22, 33, 44 };
            var original = new InvalidOperationException("native original failure");
            foreach (var disposition in new[] { ExecutionDisposition.TerminalFailure, ExecutionDisposition.TransientFailure, ExecutionDisposition.Unknown, ExecutionDisposition.Cancelled }) {
                var signalWithPrivateGraph = new object();
                var outcome = new ExecutionAttemptOutcome(disposition, result: sentinel, finalSignal: signalWithPrivateGraph, error: original, hadFailureSignal:true);
                Assert(!outcome.HasResult && outcome.Result == null, "failed outcome cannot retain raw response/body result");
                var result = new ExecutionEngine(r).Execute(Bag(), Binding((_, _) => outcome));
                Assert(!result.Success && result.Diagnostics.Count == 1 && result.Diagnostics[0].Result == null && result.Summary.Diagnostics[0].Result == null, "both diagnostic owners discard failed payload");
                Assert(ReferenceEquals(result.Diagnostics[0].Error, original), "original native exception reference remains intact");
                Assert(ReferenceEquals(result.FinalAttempt!.FinalSignal, signalWithPrivateGraph) && result.Diagnostics[0].FinalSignal == null && result.Summary.Diagnostics[0].FinalSignal == null && result.Diagnostics[0].HadFailureSignal, "only final operation owns failure Signal; diagnostics retain a scalar flag without its graph/pointer/jacket");
            }
        });
        Check("Engine.ReplayConjunction", () => {
            using var r = Registry();
            foreach (var outcome in new[] {
                new ExecutionAttemptOutcome(ExecutionDisposition.TerminalFailure, status: 409),
                new ExecutionAttemptOutcome(ExecutionDisposition.TerminalFailure, status: 429),
                new ExecutionAttemptOutcome(ExecutionDisposition.TransientFailure, ExecutionAcceptance.Unknown, ExecutionReplay.NotAcceptedOnly),
                new ExecutionAttemptOutcome(ExecutionDisposition.Unknown, ExecutionAcceptance.Unknown, ExecutionReplay.Idempotent),
                new ExecutionAttemptOutcome(ExecutionDisposition.TransientFailure, ExecutionAcceptance.NotAccepted, ExecutionReplay.Never),
                new ExecutionAttemptOutcome(ExecutionDisposition.TransientFailure, ExecutionAcceptance.Unknown, ExecutionReplay.IdempotencyKey),
                new ExecutionAttemptOutcome(ExecutionDisposition.TransientFailure, ExecutionAcceptance.NotAccepted, ExecutionReplay.NotAcceptedOnly, cancellationAcknowledged: false)
            }) {
                int count = 0; var result = new ExecutionEngine(r, new Clock()).Execute(Bag("MaxAttempts", 3), Binding((_, _) => { count++; return outcome; }));
                Assert(count == 1 && !result.Success && result.Summary.RetryCount == 0, "status/severity/uncertainty never grant replay");
            }
            foreach (var replay in new[] { ExecutionReplay.Idempotent, ExecutionReplay.IdempotencyKey }) {
                int count = 0; var result = new ExecutionEngine(r, new Clock()).Execute(Bag("MaxAttempts", 2), Binding((_, _) => ++count == 1 ? new ExecutionAttemptOutcome(ExecutionDisposition.TransientFailure, replay: replay, stableIdempotencyKey: true) : Success()));
                Assert(result.Success && count == 2, "trusted idempotency supports replay");
            }
        });
        Check("Engine.AcceptedStops", () => {
            using var r = Registry(); var handle = new object(); int count = 0;
            var result = new ExecutionEngine(r).Execute(Bag("Service", "s", "MaxAttempts", 20), Binding((_, _) => { count++; return new ExecutionAttemptOutcome(ExecutionDisposition.Accepted, ExecutionAcceptance.Accepted, result: handle); }));
            Assert(result.Success && count == 1 && ReferenceEquals(result.FinalAttempt!.Result, handle) && r.Snapshot("s").Active == 0, "accepted handle once and request lease released");
        });
        Check("Engine.NestedOwnerBeforeWait", () => {
            using var r = Registry(); var engine = new ExecutionEngine(r); int nestedEntries = 0;
            var result = engine.Execute(Bag("Service", "s"), Binding((_, _) => {
                var nested = engine.Execute(Bag(), Binding((_, _) => { nestedEntries++; return Success(); }));
                Assert(nested.Summary.Reason == "NestedOwner" && nested.Summary.AttemptsStarted == 0, "nested retry owner rejected"); return Success();
            })); Assert(result.Success && nestedEntries == 0, "nested call no deadlock/entry");
        });
        Check("Engine.BudgetsJitterRetryAfter", () => {
            using var r = Registry(); var clock = new Clock(); int count = 0;
            var result = new ExecutionEngine(r, clock, max => max - 1).Execute(Bag("MaxAttempts", 3, "BaseDelayMs", 10, "MaxDelayMs", 50), Binding((_, _) => ++count < 3 ? Busy(TimeSpan.FromMilliseconds(15)) : Success()));
            Assert(result.Success && clock.Delays.SequenceEqual(new[] { 15, 20 }) && result.Summary.DelayMs == 35, "RetryAfter lower bound and full jitter upper endpoint");
            clock = new Clock(); count = 0;
            result = new ExecutionEngine(r, clock, _ => 0).Execute(Bag("MaxAttempts", 2, "TotalTimeoutMs", 100), Binding((_, _) => { count++; return Busy(TimeSpan.FromMilliseconds(101)); }));
            Assert(!result.Success && result.Summary.Reason == "DeadlineExceeded" && count == 1 && clock.Delays.Count == 0, "over-budget RetryAfter never shortened");
            clock = new Clock(); count = 0;
            result = new ExecutionEngine(r, clock, _ => 0).Execute(Bag("MaxAttempts", 2, "RespectRetryAfter", false), Binding((_, _) => ++count == 1 ? Busy(TimeSpan.MaxValue) : Success()));
            Assert(result.Success && count == 2 && clock.Delays.Single() == 0, "caller may narrow RetryAfter handling");
            result = new ExecutionEngine(r, new Clock()).Execute(Bag(), Binding((_, _) => throw new Exception("must not enter")), callerTimeoutMs: 0);
            Assert(result.Summary.Reason == "DeadlineExceeded" && result.Summary.AttemptsStarted == 0, "caller deadline shortens total");
        });
        Check("RetryAfter.Parse", () => {
            var now = DateTimeOffset.Parse("2026-11-20T00:00:00Z");
            Assert(ExecutionHttpSender.ParseRetryAfter("3", now, out var d) == TimeSpan.FromSeconds(3) && d == null, "delta seconds");
            Assert(ExecutionHttpSender.ParseRetryAfter(now.AddSeconds(5).ToString("r"), now, out d) == TimeSpan.FromSeconds(5), "date converts once");
            Assert(ExecutionHttpSender.ParseRetryAfter("999999999999999999999999999999999", now, out d) == TimeSpan.MaxValue && d == null, "excessive valid delta cannot become ignored malformed value");
            Assert(ExecutionHttpSender.ParseRetryAfter(" 2 ", now, out d) == TimeSpan.FromSeconds(2), "HTTP optional whitespace");
            Throws(() => ExecutionPolicy.Parse(Bag("BaseDelayMs", 20000)), "default MaxDelay must also satisfy BaseDelay lower bound");
            foreach (string text in new[] { "-1", "garbage", "1.5", now.AddDays(-1).ToString("r") }) Assert(ExecutionHttpSender.ParseRetryAfter(text, now, out d) == null && d == "InvalidRetryAfter", "malformed/negative ignored");
        });
        Check("Engine.AttemptDeadlineAndExhaustion", () => {
            using var r = Registry(); var clock = new Clock(); int count = 0; var error = new InvalidOperationException("original");
            var result = new ExecutionEngine(r, clock).Execute(Bag("MaxAttempts", 3, "AttemptTimeoutMs", 5), Binding((_, _) => { count++; clock.MonotonicMs += 6; return Success("late"); }));
            Assert(!result.Success && result.Summary.Reason == "AttemptTimeout" && result.FinalAttempt!.Disposition == ExecutionDisposition.Unknown && count == 1 && !result.FinalAttempt.HasResult && result.Diagnostics[0].Result == null, "late success cannot bypass attempt budget or retain response diagnostics");
            clock = new Clock(); count = 0;
            result = new ExecutionEngine(r, clock, _ => 0).Execute(Bag("MaxAttempts", 20), Binding((_, _) => { count++; return Busy(); }));
            Assert(!result.Success && result.Summary.Reason == "AttemptsExhausted" && count == 20 && result.Summary.Attempts.Count == 20 && result.Summary.RetryCount == 19, "bounded twenty-attempt diagnostics and exhaustion");
            result = new ExecutionEngine(r).Execute(Bag(), Binding((_, _) => throw error));
            Assert(!result.Success && ReferenceEquals(result.FinalAttempt!.Error, error), "original exception retained in-process");
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel(); count = 0;
            result = new ExecutionEngine(r).Execute(Bag(), Binding((_, _) => { count++; return Success(); }), cancelled.Token);
            Assert(result.Summary.Reason == "Cancelled" && count == 0 && result.Summary.AttemptsStarted == 0, "pre-cancelled operation has no provider marker");
        });
        Check("Engine.ThreeNativeOwnersSharedRegistry", () => {
            using var r = Registry(Service(queue: 2)); var errors = new List<Exception>(); using var firstEntered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
            int active = 0, maximum = 0, sends = 0; var threads = new HashSet<int>(); var registryIds = new HashSet<Guid>(); var successes = new HashSet<int>(); var workers = new List<Thread>();
            for(int i = 0; i < 3; i++) {
                int item = i;
                workers.Add(Start(() => {
                    int ownCalls = 0;
                    var result = new ExecutionEngine(r, new Clock(), _ => 0).Execute(Bag("Service", "s", "MaxAttempts", 2), Binding((ctx, _) => {
                        int current = Interlocked.Increment(ref active); maximum = Math.Max(maximum, current); Interlocked.Increment(ref sends);
                        lock(threads) { threads.Add(ctx.OwnerManagedThreadId); registryIds.Add(ctx.RegistryInstanceId); }
                        try { if(item == 0 && ownCalls++ == 0) { firstEntered.Set(); Assert(release.Wait(3000), "three-owner lease barrier"); return Busy(); } lock(successes) Assert(successes.Add(item), "no duplicate side effect"); return Success(item); }
                        finally { Interlocked.Decrement(ref active); }
                    })); Assert(result.Success, "native owner completes successfully");
                }, errors));
                if(i == 0) Assert(firstEntered.Wait(3000), "owner0 holds lease");
            }
            WaitUntil(() => r.Snapshot("s").Waiting == 2, "two independent native owners queued"); release.Set(); foreach(var worker in workers) Join(worker, "native owner terminal");
            Assert(errors.Count == 0 && maximum == 1 && sends == 4 && successes.Count == 3 && threads.Count == 3 && registryIds.SetEquals(new[] { r.InstanceId }) && r.Snapshot("s") == (0,0,0), "three native owners one shared capacity/registry and four attempts; real runspace proof remains separate");
        });
        Check("Registry.FifoAndQueueBounds", () => {
            using var r = Registry(Service(queue: 2)); var errors = new List<Exception>(); var order = new List<int>();
            var first = r.Acquire("s", 0, default).Lease!;
            var one = Start(() => { using var lease = r.Acquire("s", 2000, default).Lease!; Assert(lease != null, "first waiter admitted"); lock(order) order.Add(1); }, errors);
            WaitUntil(() => r.Snapshot("s").Waiting == 1, "waiter1 queued");
            var two = Start(() => { using var lease = r.Acquire("s", 2000, default).Lease!; Assert(lease != null, "second waiter admitted"); lock(order) order.Add(2); }, errors);
            WaitUntil(() => r.Snapshot("s").Waiting == 2, "waiter2 queued");
            string? full = null; var three = Start(() => full = r.Acquire("s", 100, default).Reason, errors); Join(three, "full probe exit");
            Assert(full == "QueueFull", "bounded waiting queue"); first.Dispose(); Join(one, "waiter1 exit"); Join(two, "waiter2 exit");
            Assert(order.SequenceEqual(new[] { 1, 2 }) && errors.Count == 0 && r.Snapshot("s") == (0, 0, 0), "FIFO and no leaked leases");
        });
        Check("Registry.QueueZeroTimeoutAndCancellation", () => {
            using var r = Registry(Service(queue: 0)); var first = r.Acquire("s", 0, default).Lease!; var errors = new List<Exception>();
            string? reason = null; var t = Start(() => reason = r.Acquire("s", 100, default).Reason, errors); Join(t, "queue0 full exit"); Assert(reason == "QueueFull", "queue0 permits active/no waiting");
            t = Start(() => reason = r.Acquire("s", 0, default).Reason, errors); Join(t, "immediate timeout exit"); Assert(reason == "QueueTimeout", "zero wait immediate timeout"); first.Dispose();
            using var r2 = Registry(); using var active = r2.Acquire("s", 0, default).Lease!; using var cancel = new CancellationTokenSource();
            t = Start(() => reason = r2.Acquire("s", 2000, cancel.Token).Reason, errors); WaitUntil(() => r2.Snapshot("s").Waiting == 1, "cancel waiter queued"); cancel.Cancel(); Join(t, "cancelled waiter exit");
            Assert(reason == "Cancelled" && r2.Snapshot("s").Waiting == 0, "cancel removes ticket");
            t = Start(() => reason = r2.Acquire("s", 20, default).Reason, errors); Join(t, "timed waiter exit"); Assert(reason == "QueueTimeout" && r2.Snapshot("s").Waiting == 0 && errors.Count == 0, "timeout removes ticket");
        });
        Check("Registry.QuarantineLateCompletion", () => {
            using var r = Registry(); var terminal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); int entries = 0;
            var result = new ExecutionEngine(r).Execute(Bag("Service", "s", "MaxAttempts", 3), Binding((_, _) => { entries++; return new ExecutionAttemptOutcome(ExecutionDisposition.Unknown, cleanupComplete: false, cancellationAcknowledged: false, pendingTermination: terminal.Task); }));
            Assert(result.Summary.FinalDisposition == "Fatal" && result.Summary.Reason == "CleanupUncertain" && !result.Summary.CleanupComplete && result.Summary.AttemptsCompleted == 0 && r.Snapshot("s") == (1, 0, 1), "uncertain request retains active quarantine");
            var blocked = new ExecutionEngine(r).Execute(Bag("Service", "s"), Binding((_, _) => { entries++; return Success(); }));
            Assert(blocked.Summary.Reason == "CleanupUncertain" && entries == 1, "peer not admitted during quarantine"); terminal.SetResult(); WaitUntil(() => r.Snapshot("s") == (0, 0, 0), "actual completion releases quarantine once");
            Assert(new ExecutionEngine(r).Execute(Bag("Service", "s"), Binding((_, _) => Success())).Success, "entry recovers only after actual termination");
        });
        Check("Engine.CompletionHandleDoesNotOwnResponse", () => {
            using var r = Registry();
            var terminal = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var sentinel = new byte[] { 19, 29, 39 };
            object signal = new();
            var succeeded = new ExecutionEngine(r).Execute(Bag(), Binding((_, _) => new ExecutionAttemptOutcome(ExecutionDisposition.Succeeded, result: sentinel, finalSignal: signal)));
            Assert(ReferenceEquals(succeeded.FinalAttempt!.Result, sentinel) && ReferenceEquals(succeeded.FinalAttempt.FinalSignal, signal), "successful final operation retains exact result and Signal");
            Assert(succeeded.Diagnostics[0].Result == null && succeeded.Diagnostics[0].FinalSignal == null, "diagnostic copy retains neither successful payload nor Signal");
            bool cancellationRequested = false;
            var pending = new ExecutionEngine(r).Execute(Bag("Service", "s"), Binding((_, token) => {
                token.Register(() => cancellationRequested = true);
                return new ExecutionAttemptOutcome(ExecutionDisposition.Unknown, cleanupComplete: false, cancellationAcknowledged: false, pendingTermination: terminal.Task);
            }));
            Task handle = pending.Diagnostics[0].PendingTermination!;
            Assert(handle is not Task<byte[]> && !ReferenceEquals(handle, terminal.Task) && !handle.IsCompleted && cancellationRequested && r.Snapshot("s") == (1,0,1), "completion-only handle keeps cancellation/quarantine until actual termination without owning response bytes");
            terminal.SetResult(sentinel);
            WaitUntil(() => handle.IsCompleted && r.Snapshot("s") == (0,0,0), "actual termination releases exactly once and completes diagnostic handle");
            Assert(handle.AsyncState == null && !handle.IsFaulted && !handle.IsCanceled, "completion handle exposes termination state only");
        });
        Check("Engine.DiagnosticsDoNotRootPayloadOrAmbientRequest", () => {
            using var r = Registry();
            var completed=CompletedPayloadProbe(r);
            var pending=PendingAmbientProbe(r);
            for(int i=0;i<3;i++){GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();}
            Assert(!completed.Payload.IsAlive && !pending.Payload.IsAlive, "bounded summary/termination handle cannot root successful payload/Signal graph or ambient prepared request while pending");
            Assert(r.Snapshot("s") == (1,0,1) && !pending.Summary.Diagnostics[0].PendingTermination!.IsCompleted, "privacy projection cannot fake termination or release active ownership");
            pending.Terminal.SetResult(new byte[] { 41, 51 });
            WaitUntil(()=>r.Snapshot("s") == (0,0,0),"privacy handle releases ownership only after actual termination");
            GC.KeepAlive(completed.Summary);GC.KeepAlive(pending.Summary);
        });
        Check("Engine.IndependentServicesAndAliasCapacity", () => {
            using var r = Registry(Service("a"), Service("alias"), Service("b", resource: "other")); var errors = new List<Exception>();
            using var release = new ManualResetEventSlim(); using var entered = new CountdownEvent(2);
            Thread Worker(string alias, string scope) => Start(() => {
                var result = new ExecutionEngine(r).Execute(Bag("Service", alias), Binding((_, _) => { entered.Signal(); Assert(release.Wait(3000), "independent release"); return Success(); }, scope)); Assert(result.Success, "independent operation success");
            }, errors);
            var a = Worker("a", "r"); var b = Worker("b", "other"); Assert(entered.Wait(3000), "different service keys overlap");
            Assert(r.Snapshot("a").Active == 1 && r.Snapshot("alias").Active == 1 && r.Snapshot("b").Active == 1, "aliases share same active count; independent key active");
            release.Set(); Join(a, "service a exit"); Join(b, "service b exit"); Assert(errors.Count == 0, "workers no failures");
        });
        Check("Engine.RetryRejoinsTail", () => {
            using var r = Registry(); var errors = new List<Exception>(); var order = new List<string>(); using var firstEntered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
            var a = Start(() => {
                int count = 0; var result = new ExecutionEngine(r, new Clock(), _ => 0).Execute(Bag("Service", "s", "MaxAttempts", 2), Binding((_, _) => {
                    lock(order) order.Add("a" + ++count); if(count == 1) { firstEntered.Set(); Assert(release.Wait(3000), "busy release"); return Busy(); } return Success();
                })); Assert(result.Success, "retry eventually succeeds");
            }, errors);
            Assert(firstEntered.Wait(3000), "first holds lease");
            var b = Start(() => { var result = new ExecutionEngine(r).Execute(Bag("Service", "s"), Binding((_, _) => { lock(order) order.Add("b"); return Success(); })); Assert(result.Success, "peer succeeds"); }, errors);
            WaitUntil(() => r.Snapshot("s").Waiting == 1, "fresh peer queued"); release.Set(); Join(a, "retry exit"); Join(b, "peer exit");
            Assert(order.SequenceEqual(new[] { "a1", "b", "a2" }) && errors.Count == 0, "retry behind existing ready peer");
        });
        Check("Engine.CancellationQueuedAndDelay", () => {
            using var r = Registry(); using var active = r.Acquire("s", 0, default).Lease!; using var cancel = new CancellationTokenSource(); var errors = new List<Exception>(); ExecutionResult? result = null; int entries = 0;
            var waiter = Start(() => result = new ExecutionEngine(r).Execute(Bag("Service", "s"), Binding((_, _) => { entries++; return Success(); }), cancel.Token), errors);
            WaitUntil(() => r.Snapshot("s").Waiting == 1, "engine queued"); cancel.Cancel(); Join(waiter, "engine cancel exit"); Assert(result!.Summary.Reason == "Cancelled" && entries == 0 && r.Snapshot("s").Waiting == 0, "queued cancellation prevents dispatch");
            using var delayCancel = new CancellationTokenSource(); var clock = new Clock { OnDelay = _ => delayCancel.Cancel() };
            result = new ExecutionEngine(r, clock).Execute(Bag("MaxAttempts", 3), Binding((_, _) => { entries++; return Busy(); }), delayCancel.Token);
            Assert(result.Summary.Reason == "Cancelled" && entries == 1 && result.Summary.AttemptsStarted == 1, "backoff cancellation no replay");
        });
        Check("Registry.DisposeDoesNotForceRelease", () => {
            var r = Registry(); var active = r.Acquire("s", 0, default).Lease!; var errors = new List<Exception>(); string? reason = null;
            var waiter = Start(() => reason = r.Acquire("s", 2000, default).Reason, errors); WaitUntil(() => r.Snapshot("s").Waiting == 1, "shutdown waiter queued"); r.Dispose(); Join(waiter, "shutdown waiter exit");
            Assert(reason == "Cancelled" && r.Snapshot("s") == (1, 0, 0), "shutdown cancels tickets and retains active ownership"); active.Dispose(); active.Dispose(); Assert(r.Snapshot("s") == (0, 0, 0), "exactly once active release after shutdown");
        });
        Check("Registry.ShutdownCancelsAndDrainsActive", () => {
            using var r = Registry(); var errors = new List<Exception>(); using var entered = new ManualResetEventSlim(); ExecutionResult? result = null;
            var worker = Start(() => result = new ExecutionEngine(r).Execute(Bag("Service", "s"), Binding((_, token) => { entered.Set(); Assert(token.WaitHandle.WaitOne(3000), "active shutdown cancellation delivered"); token.ThrowIfCancellationRequested(); return Success(); })), errors);
            Assert(entered.Wait(3000), "shutdown active entry"); Assert(r.Shutdown(3000), "acknowledged active work drains"); Join(worker, "shutdown worker terminal");
            Assert(result!.Summary.Reason == "Cancelled" && result.Summary.CleanupComplete && r.Snapshot("s") == (0,0,0) && errors.Count == 0, "active cancellation ownership/cleanup");
        });
        Check("Engine.UncertainCancellationOwnership", () => {
            using var r = Registry(); var terminal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); bool cancellationRequested = false;
            var result = new ExecutionEngine(r).Execute(Bag("Service", "s"), Binding((_, token) => {
                token.Register(() => cancellationRequested = true);
                return new ExecutionAttemptOutcome(ExecutionDisposition.Unknown, cleanupComplete:false, cancellationAcknowledged:false, pendingTermination:terminal.Task);
            }));
            Assert(cancellationRequested && result.Summary.Reason == "CleanupUncertain" && !r.Shutdown(0), "uncertain work explicitly cancelled; shutdown cannot fake drain");
            terminal.SetResult(); WaitUntil(() => r.Snapshot("s") == (0,0,0), "cancelled uncertain ownership ultimately released"); Assert(r.Shutdown(0), "shutdown observes actual final completion");
        });
        Check("RestBinding.ExactIdentityAndMetadata", () => {
            var uri = new Uri("http://LOCALHOST:80/a%2Fb?x=%2F");
            var methods = new[] { "get", "POST" };
            var headers = new Dictionary<string, string> { ["X-Test"] = "original" };
            ExecutionRestResponseMetadata? observed = null;
            var binding = new ExecutionRestResourceBinding("s", "r", uri, "NativeTest", methods, true, true, (_, metadata) => {
                observed = metadata;
                headers["X-Test"] = "changed";
                return new ExecutionRestClassification(ExecutionDisposition.Succeeded);
            });
            methods[0] = "HEAD";
            Assert(binding.Methods.SequenceEqual(new[] { "GET", "POST" }) && binding.Allows("GET") && !binding.Allows("get") && ReferenceEquals(binding.ResourceUri, uri), "method snapshot, ordinal lookup and original URI identity");
            Assert(binding.ResourceKey == "http://localhost/a%2Fb?x=%2F", "canonical authority preserves escaped exact path/query");
            using var registry = new ServiceAdmissionRegistry();
            registry.RegisterRest(new object[] { Service(classifier:"NativeTest") }, new[] { binding });
            Assert(ReferenceEquals(registry.ResolveRestBinding("s", uri, "GET", "NativeTest", binding), binding), "registered original binding resolves by identity");
            Throws(() => registry.ResolveRestBinding("s", new Uri("http://localhost/other"), "GET", "NativeTest"), "different exact resource rejected");
            Throws(() => registry.ResolveRestBinding("s", uri, "HEAD", "NativeTest"), "undeclared method rejected");
            var replacement = new ExecutionRestResourceBinding("s", "r", uri, "NativeTest", new[] { "GET" }, true, true, (_, _) => new(ExecutionDisposition.Succeeded));
            Throws(() => registry.ResolveRestBinding("s", uri, "GET", "NativeTest", replacement), "replacement binding identity rejected");
            binding.Classify("GET", new ExecutionHttpResponse(200, headers, new byte[] { 1 }));
            Assert(observed!.Status == 200 && observed.Headers["x-test"] == "original" && observed.GetType().GetProperties().Select(p => p.Name).OrderBy(n => n).SequenceEqual(new[] { "Headers", "Status" }), "classifier receives case-insensitive metadata snapshot without response body");
            Throws(() => new ExecutionRestResourceBinding("s", "r", uri, "TerminalOnly", new[] { "GET" }, false, false, (_, _) => new(ExecutionDisposition.Succeeded)), "TerminalOnly native declaration rejected");
            Throws(() => new ExecutionRestResourceBinding("s", "r", uri, "NativeTest", new[] { "get", "GET" }, false, false, (_, _) => new(ExecutionDisposition.Succeeded)), "normalized duplicate methods rejected");
        });
        Check("RestBinding.ClassificationAndReplay", () => {
            var uri = new Uri("http://localhost/exact");
            var response = new ExecutionHttpResponse(200, new Dictionary<string, string>(), new byte[] { 1 });
            ExecutionRestResourceBinding Bind(bool read, bool post, Func<string, ExecutionRestResponseMetadata, ExecutionRestClassification> classify)
                => new("s", "r", uri, "NativeTest", new[] { "GET", "POST" }, read, post, classify);
            var binding = Bind(true, true, (_, _) => new(ExecutionDisposition.Succeeded));
            var get = binding.Classify("GET", response); var post = binding.Classify("POST", response);
            Assert(ReferenceEquals(get.Result, response) && get.Replay == ExecutionReplay.Idempotent && post.Replay == ExecutionReplay.NotAcceptedOnly, "declared read and POST replay differ; successful response identity preserved");
            binding = Bind(false, false, (_, _) => new(ExecutionDisposition.Accepted, ExecutionAcceptance.Accepted));
            Assert(ReferenceEquals(binding.Classify("POST", response).Result, response) && binding.Classify("GET", response).Replay == ExecutionReplay.Never, "accepted response retained and absent declarations never grant replay");
            var busy = new ExecutionHttpResponse(429, response.Headers, response.Body);
            binding = Bind(true, true, (_, _) => new(ExecutionDisposition.TransientFailure, ExecutionAcceptance.NotAccepted, "Busy", TimeSpan.FromSeconds(1)));
            var failure = binding.Classify("POST", busy);
            Assert(failure.Result == null && failure.Replay == ExecutionReplay.NotAcceptedOnly && failure.ProviderCode == "Busy" && failure.RetryAfter == TimeSpan.FromSeconds(1), "transient result suppressed while trusted metadata retained");
            binding = Bind(true, true, (_, _) => new(ExecutionDisposition.Succeeded));
            Assert(binding.Classify("GET", busy).ProviderCode == "ClassificationFailure", "non2xx cannot be classified as success");
            var original = new InvalidOperationException("classifier failure");
            foreach (var classifier in new Func<string, ExecutionRestResponseMetadata, ExecutionRestClassification>[] { (_, _) => null!, (_, _) => throw original }) {
                failure = Bind(true, true, classifier).Classify("POST", busy);
                Assert(failure.Disposition == ExecutionDisposition.TerminalFailure && failure.Replay == ExecutionReplay.Never && failure.ProviderCode == "ClassificationFailure" && failure.Status == 429 && failure.CleanupComplete && failure.Result == null, "invalid/throwing classifier is terminal without replay or payload");
            }
            Assert(ReferenceEquals(failure.Error, original), "classifier exception reference preserved");
            Throws(() => new ExecutionRestClassification(ExecutionDisposition.Cancelled), "unsupported classification disposition rejected");
            Throws(() => new ExecutionRestClassification(ExecutionDisposition.Succeeded, providerCode:"bad code"), "provider code guard preserved");
            Throws(() => new ExecutionRestClassification(ExecutionDisposition.Succeeded, retryAfter:TimeSpan.FromMilliseconds(-1)), "negative retry hint rejected");
        });
        Check("Http.UnsupportedAndImmutableBody", () => {
            var uri = new Uri("http://127.0.0.1:1/");
            using var registry = Registry(); int schedulerEntries = 0, senderEntries = 0;
            void PreparePost(bool omitBody) {
                var prepared = omitBody ? new ExecutionHttpRequest("POST", uri) : new ExecutionHttpRequest("POST", uri, body: null);
                schedulerEntries++;
                new ExecutionEngine(registry).Execute(Bag("Service", "s"), Binding((_, _) => { senderEntries++; return Success(prepared); }));
            }
            Throws(() => PreparePost(true), "omitted POST body rejected before scheduler/admission/sender");
            Throws(() => PreparePost(false), "explicit null POST body rejected before scheduler/admission/sender");
            Assert(schedulerEntries == 0 && senderEntries == 0 && registry.Snapshot("s") == (0,0,0), "invalid POST never enters scheduler, acquires capacity or invokes sender");
            Assert(new ExecutionHttpRequest("GET", uri).CopyBody() == null && new ExecutionHttpRequest("HEAD", uri, body: null).CopyBody() == null, "bodyless GET/HEAD remain supported");
            Assert(new ExecutionHttpRequest("POST", uri, "").CopyBody() is { Length: 0 } && new ExecutionHttpRequest("POST", uri, Array.Empty<byte>()).CopyBody() is { Length: 0 }, "explicit immutable empty string/byte[] POST bodies remain supported");
            foreach(string method in new[] { "PUT", "DELETE", "PATCH", "OPTIONS" }) Throws(() => new ExecutionHttpRequest(method, uri), "unsupported method rejected");
            Throws(() => new ExecutionHttpRequest("GET", uri, "body"), "GET body rejected");
            Throws(() => new ExecutionHttpRequest("POST", uri, new object()), "unmaterialized body rejected");
            Throws(() => new ExecutionHttpRequest("POST", uri, "", form:true), "form rejected");
            Throws(() => new ExecutionHttpRequest("GET", uri, sourcePath:true), "infile rejected");
            Throws(() => new ExecutionHttpRequest("GET", uri, targetPath:true), "outfile rejected");
            Throws(() => new ExecutionHttpRequest("GET", uri, streaming:true), "stream rejected");
            var bytes = new byte[] {1,2}; var request = new ExecutionHttpRequest("POST", uri, bytes); bytes[0] = 99; var copy = request.CopyBody()!; copy[1] = 99;
            Assert(request.CopyBody()!.SequenceEqual(new byte[] {1,2}), "caller/attempt cannot mutate prepared body");
        });
        Check("Http.LoopbackTerminalOnlyAndBusyContract", () => HttpLoopback());
        Check("Http.ActiveCancellation", () => HttpCancellation());
        Check("Http.TotalTimeoutExplicitCancellation", () => {
            using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var r = new ServiceAdmissionRegistry(); using var cancellation = new CancellationTokenSource();
            var context = new EC(Guid.NewGuid(), Guid.NewGuid(), 1, r, 60000, () => 0, cancellation.Cancel);
            var result = ExecutionHttpSender.Send(new ExecutionHttpRequest("POST", new Uri($"http://127.0.0.1:{port}/"), "once"), context, cancellation.Token);
            Assert(cancellation.IsCancellationRequested, "total wait timeout explicitly cancels even before attempt timer");
            if(!result.CleanupComplete) { try { result.PendingTermination!.Wait(3000); } catch(AggregateException) {} Assert(result.PendingTermination!.IsCompleted, "timed-out transport terminal after cancellation"); }
            listener.Stop();
        });
        if (results.Count == 0) throw new InvalidOperationException("No matching native component cases.");
        int failed = results.Count(x => (bool)x.GetType().GetProperty("Pass")!.GetValue(x)! == false);
        Console.WriteLine(JsonSerializer.Serialize(new { Scope = "EC-B1 native components only; no production/runspace/ST acceptance", Pass = results.Count - failed, Fail = failed, Total = results.Count, Cases = results, SelectedPrefixes = selectedPrefixes, NativeAssembly = typeof(ExecutionAttemptOutcome).Assembly.Location, NativeSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(typeof(ExecutionAttemptOutcome).Assembly.Location))) }));
        return failed == 0 ? 0 : 1;
    }

    static void HttpLoopback()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); int port = ((IPEndPoint)listener.LocalEndpoint).Port; int sends = 0;
        using var stop = new CancellationTokenSource(10000); var bodies = new List<string>();
        var server = Task.Run(async () => {
            for(int i=0;i<3;i++) {
                using var socket = await listener.AcceptTcpClientAsync(stop.Token); using var stream = socket.GetStream(); using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, true);
                string? line; int length = 0; await reader.ReadLineAsync(stop.Token);
                while(!string.IsNullOrEmpty(line = await reader.ReadLineAsync(stop.Token))) if(line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(line.Split(':')[1]);
                var body = new char[length]; int read = 0;
                while (read < length) { int charsRead = await reader.ReadAsync(body.AsMemory(read), stop.Token); if(charsRead == 0) throw new EndOfStreamException(); read += charsRead; }
                lock(bodies) bodies.Add(new string(body));
                int n = Interlocked.Increment(ref sends); string response = n < 3 ? "HTTP/1.1 409 Conflict\r\nContent-Length: 4\r\nConnection: close\r\n\r\nbusy" : "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(response), stop.Token);
            }
        });
        try {
            using var r = new ServiceAdmissionRegistry(); var request = new ExecutionHttpRequest("POST", new Uri($"http://127.0.0.1:{port}/generate"), "fixed-body"); int owner = Environment.CurrentManagedThreadId;
            ExecutionBinding Bind(bool trusted) => new($"http://127.0.0.1:{port}", "r", "TerminalOnly", (ctx, token) => ExecutionHttpSender.Send(request, ctx, token, trusted ? response => {
                Assert(Environment.CurrentManagedThreadId == owner, "classification owner thread"); return response.Status == 409 ? Busy() : Success(Encoding.UTF8.GetString(response.Body));
            } : null));
            var result = new ExecutionEngine(r).Execute(Bag("MaxAttempts", 3), Bind(false));
            Assert(!result.Success && result.Summary.AttemptsStarted == 1 && sends == 1 && result.FinalAttempt!.Status == 409, "generic409 terminal, exactly one HTTP request");
            result = new ExecutionEngine(r, new Clock(), _ => 0).Execute(Bag("MaxAttempts", 3), Bind(true));
            Assert(result.Success && result.Summary.AttemptsStarted == 2 && sends == 3 && result.FinalAttempt!.Result is "ok", "trusted loopback busy contract retries once");
            Assert(bodies.Count == 3 && bodies.All(x => x == "fixed-body"), "immutable POST body preserved on all actual sends");
            Assert(server.Wait(3000), "loopback server terminal");
        } finally { stop.Cancel(); listener.Stop(); try { server.Wait(3000); } catch(AggregateException) {} Assert(server.IsCompleted, "loopback listener task cleanup"); }
    }
    static void HttpCancellation()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource(5000); using var caller = new CancellationTokenSource(); int sends = 0;
        var server = Task.Run(async () => { using var socket = await listener.AcceptTcpClientAsync(stop.Token); Interlocked.Increment(ref sends); caller.Cancel(); await Task.Delay(Timeout.Infinite, stop.Token); });
        try {
            using var r = Registry(Service(authority: $"http://127.0.0.1:{port}")); var request = new ExecutionHttpRequest("POST", new Uri($"http://127.0.0.1:{port}/"), "once");
            var result = new ExecutionEngine(r).Execute(Bag("Service", "s", "MaxAttempts", 3, "TotalTimeoutMs", 2000), new ExecutionBinding($"http://127.0.0.1:{port}", "r", "TerminalOnly", (ctx, token) => ExecutionHttpSender.Send(request, ctx, token)), caller.Token);
            Assert(result.Summary.Reason == "Cancelled" && result.Summary.AttemptsStarted == 1 && sends == 1 && result.Summary.CleanupComplete && r.Snapshot("s") == (0,0,0), "active native HTTP cancellation acknowledged, no replay/lease leak");
        } finally { stop.Cancel(); listener.Stop(); try { server.Wait(3000); } catch(AggregateException) {} Assert(server.IsCompleted, "cancelled listener terminal"); }
    }
}
