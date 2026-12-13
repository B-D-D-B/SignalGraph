using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Collections.Concurrent;
using System.Diagnostics;
using SignalGraph;
using V = SignalGraph.ValueData;
namespace SovereignTrust.Foundation.Utilities.Threading;
public sealed class PhaseWorkerPool
{
    public Func<string, object, object> Host { get; set; }
    public Action<object, string> ContextRestorer { get; set; }
    public int NativeSubmitted { get; private set; }
    public PhaseTaskRegistry Owner { get; set; }
    public List<PhaseTask> RetainedJobs { get; } = new();
    public object RetainedPool { get; private set; }
    public ReadinessGate RetainedReadiness { get; private set; }
    public object[] ReadyProof { get; private set; } = Array.Empty<object>();
    public sealed class ReadinessGate : IDisposable
    {
        public ManualResetEventSlim Release { get; } = new(false);
        public ConcurrentDictionary<string, object> Arrivals { get; } = new();
        public ConcurrentDictionary<string, string> Errors { get; } = new();
        public void Arrive(string id, Guid runspaceId, object proof)
        {
            if (runspaceId == Guid.Empty || !Arrivals.TryAdd(id, V.Dictionary("HolderId", id, "RunspaceId", runspaceId, "Proof", proof)))
            {
                throw new InvalidOperationException("Invalid or duplicate readiness holder.");
            }
        }
        public void Fail(string id, string error) => Errors.TryAdd(id, error);
        public void Dispose() => Release.Dispose();
    }
    // Iteration-only validation: ordinary generic pools retain their existing policy.
    internal static bool ConsistentIterationOutcome(Signal worker, int index)
    {
        var outcome = worker?.GetProperty("IterationOutcome") ?? worker?.Result;
        if (outcome == null || new[] { "Index", "Attempted", "AttemptKnown", "Completed", "FailureKind", "CleanupComplete", "FailureContext" }.Any(key => !V.Members(outcome).Any(member => member.Key.Equals(key, StringComparison.OrdinalIgnoreCase))))
        {
            return false;
        }
        if (Paths.Read(outcome, "Index") is not int actual || actual != index ||
            Paths.Read(outcome, "Attempted") is not bool attempted || Paths.Read(outcome, "AttemptKnown") is not bool known ||
            Paths.Read(outcome, "Completed") is not bool completed || Paths.Read(outcome, "CleanupComplete") is not bool clean ||
            Paths.Read(outcome, "FailureKind") is not string kind)
        {
            return false;
        }
        return new[] { "None", "Item", "Fatal" }.Contains(kind) && completed == (kind == "None") &&
            (!completed || (attempted && clean)) && (clean || kind == "Fatal") &&
            (known || (!attempted && !completed && kind == "Fatal")) && worker.Failure() == !completed;
    }
    public Signal Run(Signal parent, object environment, object[] work, string command, int throttle, object context = null, string module = null, bool inline = false, bool stopFatal = false)
    {
        var operation = Signal.Start("Invoke-STRunspacePool", parent);
        var collectedResults = new List<object>();
        var activeJobs = new List<PhaseTask>();
        object poolHandle = null;
        object poolSetup = null;
        PhaseTask pendingTask = null;
        var submittedIndexes = new List<int>();
        var readinessHolders = new List<PhaseTask>();
        ReadinessGate readinessGate = null;
        try
        {
            if (throttle < 1 || throttle > 1024)
            {
                throw new ArgumentOutOfRangeException(nameof(throttle));
            }
            var indexes = work.Select(item => Convert.ToInt32(Paths.Read(item, "Index"))).ToArray();
            if (indexes.Distinct().Count() != indexes.Length)
            {
                operation.LogMessage("Critical", "Runspace work item indexes must be unique.");
                return operation;
            }
            if (Host == null)
            {
                throw new InvalidOperationException("Native worker host is not configured.");
            }
            poolSetup = V.Dictionary("Environment", environment, "Module", module, "Throttle", throttle);
            if (!inline)
            {
                poolHandle = Host("PoolOpen", poolSetup);
            }
            if (!inline && work.Length > 0)
            {
                int desiredHolders = Math.Min(throttle, work.Length);
                readinessGate = new ReadinessGate();
                for (int i = 0; i < desiredHolders; i++)
                {
                    var holder = new PhaseTask
                    {
                        TaskId = Guid.NewGuid().ToString(),
                        TaskName = "PoolReadiness",
                        Payload = V.Dictionary("Pool", poolHandle, "Readiness", readinessGate, "Module", Paths.Read(poolSetup, "Module"))
                    };
                    readinessHolders.Add(holder);
                    Host("ReadyOpen", holder);
                    CheckReadiness();
                }
                while (readinessGate.Arrivals.Count < desiredHolders)
                {
                    CheckReadiness();
                    Thread.Sleep(50);
                }
                CheckReadiness();
                ReadyProof = readinessGate.Arrivals.Values.ToArray();
                if (ReadyProof.Length != desiredHolders || ReadyProof.Select(proof => Paths.Read(proof, "RunspaceId")).Distinct().Count() != desiredHolders)
                {
                    throw new InvalidOperationException("Readiness holders did not occupy distinct runspaces.");
                }
                ReleaseHolders();
                if (RetainedJobs.Count > 0 || operation.Failure())
                {
                    throw new InvalidOperationException("Readiness cleanup or invocation failed; business dispatch suppressed.");
                }
            }
            int nextWorkIndex = 0;
            bool stopSubmitting = false;
            while (nextWorkIndex < work.Length || activeJobs.Count > 0)
            {
                while (!stopSubmitting && nextWorkIndex < work.Length && activeJobs.Count < (inline ? 1 : throttle))
                {
                    var item = work[nextWorkIndex++];
                    int index = Convert.ToInt32(Paths.Read(item, "Index"));
                    var task = new PhaseTask
                    {
                        TaskId = Guid.NewGuid().ToString(),
                        TaskName = command,
                        State = "Queued",
                        CreatedUtc = DateTime.UtcNow,
                        Inline = inline,
                        Payload = V.Dictionary("Environment", environment, "WorkItem", item, "Context", context, "Command", command, "Module", module, "Pool", poolHandle, "PoolSelection", Paths.Read(poolSetup, "Selection"), "PoolSelectionResolved", Paths.Read(poolSetup, "SelectionResolved", false), "SerializeWork", false),
                        Host = Host
                    };
                    pendingTask = task;
                    submittedIndexes.Add(index);
                    NativeSubmitted++;
                    Host("Prepare", task);
                    task.VerifyFailureContext();
                    if (inline)
                    {
                        task.CompletionEnvelope = Host("Inline", task);
                        if (OwnsHandles(task))
                        {
                            throw new InvalidOperationException("Inline worker retained unexpected handles.");
                        }
                        Collect(task, index);
                        pendingTask = null;
                    }
                    else
                    {
                        Host("Open", task);
                        task.State = "Running";
                        activeJobs.Add(task);
                        pendingTask = null;
                    }
                }
                foreach (var task in activeJobs.ToArray())
                {
                    if (!V.Truth(Host("Completed", task)))
                    {
                        continue;
                    }
                    int index = Convert.ToInt32(Paths.Read(task.Payload, "WorkItem.Index"));
                    try
                    {
                        var received = Host("End", task);
                        task.CompletionEnvelope = Paths.Read(received, "Envelope");
                        task.Error = V.String(received, "Error", null);
                        Collect(task, index);
                    }
                    finally
                    {
                        try
                        {
                            Host("Dispose", task);
                            activeJobs.Remove(task);
                        }
                        catch
                        {
                            if (!RetainedJobs.Contains(task))
                            {
                                RetainedJobs.Add(task);
                            }
                            throw;
                        }
                    }
                }
                if (stopSubmitting)
                {
                    break;
                }
                if (activeJobs.Count > 0)
                {
                    Thread.Sleep(50);
                }
            }
            void Collect(PhaseTask task, int index)
            {
                try
                {
                    var decodedEnvelope = PhaseCompletionEnvelope.Decode(task.CompletionEnvelope, index, ContextRestorer);
                    collectedResults.Add(decodedEnvelope);
                    if (!string.IsNullOrWhiteSpace(task.Error))
                    {
                        Paths.Write(decodedEnvelope, "Error", string.Join(System.Environment.NewLine, new[] { V.String(decodedEnvelope, "Error"), task.Error }.Where(error => !string.IsNullOrWhiteSpace(error))));
                    }
                    var workerSignal = Paths.Read(decodedEnvelope, "WorkerSignal") as Signal;
                    bool hasFailure = V.Truth(Paths.Read(decodedEnvelope, "InitializationFailed")) || V.Truth(Paths.Read(decodedEnvelope, "WorkerFailed")) || !string.IsNullOrWhiteSpace(task.Error) || !string.IsNullOrWhiteSpace(V.String(decodedEnvelope, "Error"));
                    if (hasFailure)
                    {
                        operation.LogMessage("Critical", task.Error ?? V.String(decodedEnvelope, "Error", "Worker '" + command + "' index " + index + " failed. See returned signal diagnostics."));
                    }
                    bool fatalOutcome = V.Truth(Paths.Read(decodedEnvelope, "InitializationFailed")) || workerSignal == null || Equals(workerSignal.GetProperty("IterationFatal"), true) || Equals(workerSignal.GetProperty("CleanupComplete"), false) || V.String(workerSignal.Result, "FailureKind") == "Fatal" || !string.IsNullOrWhiteSpace(V.String(decodedEnvelope, "Error"));
                    if (stopFatal && !ConsistentIterationOutcome(workerSignal, index))
                    {
                        operation.LogMessage("Critical", "Iteration " + index + " returned no consistent outcome.");
                        fatalOutcome = true;
                    }
                    if (stopFatal && fatalOutcome)
                    {
                        stopSubmitting = true;
                    }
                }
                catch (Exception error)
                {
                    collectedResults.Add(V.Dictionary("Index", index, "InitializationFailed", true, "WorkerFailed", true, "InitializationSignal", null, "WorkerSignal", null, "Error", error.Message));
                    operation.LogMessage("Critical", error.Message, null, error);
                    if (stopFatal)
                    {
                        stopSubmitting = true;
                    }
                }
            }
        }
        catch (Exception error)
        {
            if (poolHandle == null)
            {
                poolHandle = Paths.Read(poolSetup, "AllocatedPool");
            }
            if (pendingTask != null && OwnsHandles(pendingTask) && !activeJobs.Contains(pendingTask))
            {
                activeJobs.Add(pendingTask);
            }
            operation.LogMessage("Critical", "Runspace pool failed: " + error.Message, null, error);
            operation.AddProperty("IterationFatal", true);
        }
        finally
        {
            ReleaseHolders();
            foreach (var task in activeJobs)
            {
                if (RetainedJobs.Contains(task))
                {
                    continue;
                }
                try
                {
                    Host("StopJob", task);
                    Host("Dispose", task);
                }
                catch (Exception error)
                {
                    RetainedJobs.Add(task);
                    operation.LogMessage("Critical", "Worker cleanup failed; ownership retained: " + error.Message, null, error);
                    operation.AddProperty("IterationFatal", true);
                    operation.AddProperty("CleanupComplete", false);
                }
            }
            if (poolHandle != null && RetainedJobs.Count == 0)
            {
                try
                {
                    Host("PoolClose", poolHandle);
                }
                catch (Exception error)
                {
                    RetainedPool = poolHandle;
                    operation.LogMessage("Critical", "Pool cleanup failed; ownership retained: " + error.Message, null, error);
                    operation.AddProperty("IterationFatal", true);
                    operation.AddProperty("CleanupComplete", false);
                }
            }
            if (RetainedJobs.Count > 0)
            {
                RetainedPool = poolHandle;
                operation.AddProperty("IterationFatal", true);
                operation.AddProperty("CleanupComplete", false);
            }
            if (RetainedPool == null && RetainedJobs.Count == 0)
            {
                Owner?.Pools.Remove(this);
            }
            operation.AddProperty("SubmittedIndices", submittedIndexes.ToArray());
            operation.AddProperty("PoolReadinessProof", ReadyProof);
        }
        operation.SetResult(collectedResults.OrderBy(result => Convert.ToInt32(Paths.Read(result, "Index"))).ToArray());
        return operation;
        void CheckReadiness()
        {
            if (readinessGate.Errors.Count > 0)
            {
                throw new InvalidOperationException("Readiness failed: " + string.Join("; ", readinessGate.Errors.Values));
            }
            foreach (var holder in readinessHolders)
            {
                if (V.Truth(Host("Completed", holder)))
                {
                    throw new InvalidOperationException("Readiness holder ended before release: " + V.Text(Host("ReadyError", holder)));
                }
            }
        }
        void ReleaseHolders()
        {
            if (readinessGate == null)
            {
                return;
            }
            readinessGate.Release.Set();
            var timer = Stopwatch.StartNew();
            foreach (var holder in readinessHolders.ToArray())
            {
                if (RetainedJobs.Contains(holder))
                {
                    continue;
                }
                try
                {
                    if (OwnsHandles(holder))
                    {
                        while (holder.Handle != null && !V.Truth(Host("Completed", holder)) && timer.ElapsedMilliseconds < 30000)
                        {
                            Thread.Sleep(10);
                        }
                        if (holder.Handle != null && !V.Truth(Host("Completed", holder)))
                        {
                            Host("BeginStop", holder);
                            Paths.Write(holder.Payload, "StopBudgetMs", Math.Max(0, 30000 - timer.ElapsedMilliseconds));
                            if (!V.Truth(Host("ReadyWaitStop", holder)))
                            {
                                throw new TimeoutException("Readiness stop/join exceeded shared 30000 ms cleanup budget.");
                            }
                            if (!V.Text(Host("InvocationState", holder)).Equals("Stopped", StringComparison.Ordinal))
                            {
                                throw new InvalidOperationException("Readiness stop state is not Stopped; ownership retained.");
                            }
                        }
                        Exception endError = null;
                        if (holder.Handle != null)
                        {
                            try
                            {
                                Host("ReadyEnd", holder);
                            }
                            catch (Exception error)
                            {
                                endError = error;
                            }
                        }
                        Host("Dispose", holder);
                        holder.PowerShell = holder.Runspace = holder.Handle = holder.StopHandle = null;
                        if (endError != null)
                        {
                            operation.LogMessage("Critical", "Readiness invocation failed: " + endError.Message, null, endError);
                            operation.AddProperty("IterationFatal", true);
                        }
                    }
                    readinessHolders.Remove(holder);
                }
                catch (Exception error)
                {
                    RetainedJobs.Add(holder);
                    operation.LogMessage("Critical", "Readiness cleanup failed; ownership retained: " + error.Message, null, error);
                    operation.AddProperty("IterationFatal", true);
                    operation.AddProperty("CleanupComplete", false);
                }
            }
            if (readinessHolders.Count == 0)
            {
                readinessGate.Dispose();
                readinessGate = null;
            }
            else
            {
                RetainedReadiness = readinessGate;
            }
        }
    }
    static bool OwnsHandles(PhaseTask task) => task.PowerShell != null || task.Runspace != null || task.Handle != null || task.StopHandle != null;
}
