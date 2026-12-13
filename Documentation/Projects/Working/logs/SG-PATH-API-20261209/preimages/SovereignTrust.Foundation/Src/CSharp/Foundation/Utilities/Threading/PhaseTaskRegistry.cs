using System;
using System.Collections;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using SignalGraph;
using SovereignTrust.Foundation.Utilities.Graph;
using V = SignalGraph.ValueData;
namespace SovereignTrust.Foundation.Utilities.Threading;

// A registry belongs to the selected host/runtime. This exact view is also exposed to failure cleanup.
public sealed class PhaseTaskRegistry
{
    public Hashtable Tasks { get; } = Hashtable.Synchronized(new Hashtable(StringComparer.OrdinalIgnoreCase));
    public Func<string, object, object> Host { get; set; }
    public Action<object, string> ContextRestorer { get; set; }
    public Guid Identity { get; } = Guid.NewGuid();
    public int NativeStarts { get; private set; }
    public int NativeUpdates { get; private set; }
    public System.Collections.Generic.List<PhaseWorkerPool> Pools { get; } = new();
    public PhaseWorkerPool CreatePool()
    {
        var pool = new PhaseWorkerPool { Host = Host, ContextRestorer = ContextRestorer, Owner = this };
        Pools.Add(pool);
        return pool;
    }
    public void Execute(PhaseTask task, bool inline = false)
    {
        if (task.FailureContext == null)
        {
            Primitive(task, "Prepare");
        }
        task.VerifyFailureContext();
        task.Inline = inline;
        Launch(task);
    }
    object Primitive(PhaseTask task, string action) => (task.Host ?? Host ?? throw new InvalidOperationException("Native worker host is not configured."))(action, task);
    PhaseTask[] Items(string[] ids = null) => Tasks.Values.Cast<PhaseTask>().Where(task => ids == null || ids.Contains(task.TaskId, StringComparer.OrdinalIgnoreCase)).ToArray();
    static bool OwnsHandles(PhaseTask task) => task.PowerShell != null || task.Runspace != null || task.Handle != null || task.StopHandle != null;
    public Signal Start(Signal parent, object payload, string name = "BackgroundTask", string owner = "Default", int max = 4, bool inline = false)
    {
        var operation = Signal.Start("Start-STBackgroundTask", parent);
        PhaseTask task = null;
        try
        {
            if (max < 1 || max > 1024)
            {
                throw new ArgumentOutOfRangeException(nameof(max));
            }
            var update = Update(operation); // Source start refreshes tasks but retains its independent start result.
            task = new PhaseTask
            {
                TaskId = Guid.NewGuid().ToString(),
                TaskName = name,
                OwnerId = owner,
                MaxConcurrent = max,
                CreatedUtc = DateTime.UtcNow,
                State = "Queued",
                Payload = payload,
                Inline = inline,
                Host = Host
            };
            Primitive(task, "Prepare");
            task.VerifyFailureContext();
            Tasks[task.TaskId] = task;
            NativeStarts++;
            if (inline || Items().Count(candidate => candidate.State == "Running") < max)
            {
                Launch(task);
            }
            operation.SetResult(task.Status());
        }
        catch (Exception error)
        {
            if (task != null)
            {
                task.State = "Failed";
                task.Error = error.ToString();
                task.CompletedUtc = DateTime.UtcNow;
                if (OwnsHandles(task))
                {
                    task.CleanupFailed = true;
                    Tasks[task.TaskId] = task;
                }
            }
            operation.LogMessage("Critical", "Failed to start background task: " + error.Message, null, error);
        }
        return operation;
    }
    void Launch(PhaseTask task)
    {
        task.VerifyFailureContext();
        task.StartedUtc = DateTime.UtcNow;
        if (task.Inline)
        {
            task.CompletionEnvelope = Primitive(task, "Inline");
            if (OwnsHandles(task))
            {
                throw new InvalidOperationException("Inline task retained unexpected handles; ownership retained.");
            }
            Complete(task, null);
            return;
        }
        Primitive(task, "Open");
        task.State = "Running";
    }
    void Complete(PhaseTask task, object received)
    {
        if (received != null)
        {
            task.CompletionEnvelope = Paths.Read(received, "Envelope");
            task.Error = V.String(received, "Error", null);
        }
        task.State = task.CompletionEnvelope == null || V.Truth(Paths.Read(task.CompletionEnvelope, "Failed")) || !string.IsNullOrWhiteSpace(task.Error) ? "Failed" : "Completed";
        if (task.CompletionEnvelope == null)
        {
            task.Error ??= "Background task returned no completion envelope.";
        }
        else if (task.State == "Failed")
        {
            task.Error ??= V.String(task.CompletionEnvelope, "Error", null);
        }
        task.CompletedUtc = DateTime.UtcNow;
    }
    public Signal Update(Signal parent = null, string[] ids = null)
    {
        var operation = Signal.Start("Update-STBackgroundTasks", parent);
        NativeUpdates++;
        try
        {
            return UpdateCore(operation, ids);
        }
        catch (Exception error)
        {
            operation.LogMessage("Critical", "Failed to update background tasks: " + error.Message, null, error);
            return operation;
        }
    }
    Signal UpdateCore(Signal operation, string[] ids)
    {
        foreach (var task in Items(ids))
        {
            if (task.StopHandle != null)
            {
                operation.LogMessage("Critical", "Background task '" + task.TaskId + "' has an unresolved stop operation; ownership retained.");
                continue;
            }
            if (task.State != "Running" || task.Handle == null)
            {
                continue;
            }
            try
            {
                if (!V.Truth(Primitive(task, "Completed")))
                {
                    continue;
                }
                Complete(task, Primitive(task, "End"));
            }
            catch (Exception error)
            {
                task.State = "Failed";
                task.Error = error.ToString();
                task.CompletedUtc = DateTime.UtcNow;
            }
            try
            {
                Primitive(task, "Dispose");
                task.PowerShell = task.Runspace = task.Handle = task.StopHandle = null;
            }
            catch (Exception error)
            {
                task.CleanupFailed = true;
                operation.LogMessage("Critical", "Background task '" + task.TaskId + "' cleanup failed; ownership retained.", null, error);
            }
        }
        int runningCount = Items().Count(candidate => candidate.State == "Running");
        foreach (var task in Items(ids).Where(candidate => candidate.State == "Queued").OrderBy(candidate => candidate.CreatedUtc))
        {
            if (task.StopHandle != null)
            {
                operation.LogMessage("Critical", "Queued background task '" + task.TaskId + "' has an unresolved stop operation; ownership retained.");
                continue;
            }
            if (runningCount >= task.MaxConcurrent)
            {
                continue;
            }
            try
            {
                Launch(task);
                runningCount++;
            }
            catch (Exception error)
            {
                task.State = "Failed";
                task.Error = error.ToString();
                task.CompletedUtc = DateTime.UtcNow;
                if (OwnsHandles(task))
                {
                    task.CleanupFailed = true;
                }
            }
        }
        operation.SetResult(Items().Select(task => task.Status()).ToArray());
        return operation;
    }
    public Signal Get(string id, Signal parent = null)
    {
        var operation = Signal.Start("Get-STBackgroundTask", parent);
        Update(operation);
        if (Tasks[id] is PhaseTask task)
        {
            operation.SetResult(task.Status());
        }
        else
        {
            operation.LogMessage("Critical", "Background task '" + id + "' was not found.");
        }
        return operation;
    }
    public Signal Receive(string id, Signal parent = null, bool wait = false, bool remove = false, bool acknowledge = false, int timeout = 0, string[] updateIds = null)
    {
        var operation = Signal.Start("Receive-STBackgroundTask", parent);
        try
        {
            if (timeout < 0 || timeout > 300000)
            {
                throw new ArgumentOutOfRangeException(nameof(timeout));
            }
            if (Tasks[id] is not PhaseTask task)
            {
                throw new ArgumentException("Background task '" + id + "' was not found.");
            }
            var timer = Stopwatch.StartNew();
            while (true)
            {
                if (operation.MergeSignalAndVerifyFailure(Update(operation, updateIds)))
                {
                    return operation;
                }
                if (task.StopHandle != null || task.CleanupFailed || task.State is not ("Queued" or "Running") && OwnsHandles(task))
                {
                    throw new InvalidOperationException("Background task '" + id + "' has uncertain cleanup; ownership retained.");
                }
                if (task.State != "Queued" && task.State != "Running" || !wait)
                {
                    break;
                }
                if (timeout > 0 && timer.ElapsedMilliseconds >= timeout)
                {
                    throw new TimeoutException("Background task '" + id + "' timed out after " + timeout + " ms in state '" + task.State + "'.");
                }
                Thread.Sleep(timeout > 0 ? (int)Math.Min(100, Math.Max(1, timeout - timer.ElapsedMilliseconds)) : 100);
            }
            operation.SetResult(V.Dictionary("Status", task.Status(), "CompletionEnvelope", task.State is "Queued" or "Running" ? null : task.CompletionEnvelope, "Error", task.Error));
            if (task.State == "Failed" || task.State == "Cancelled" && !(acknowledge && task.CancellationAcknowledged))
            {
                operation.LogMessage("Critical", "Background task '" + id + "' finished with state '" + task.State + "'. " + task.Error);
            }
            if (remove && task.State != "Queued" && task.State != "Running")
            {
                Tasks.Remove(id);
            }
        }
        catch (Exception error)
        {
            operation.LogMessage("Critical", error.Message, null, error);
        }
        return operation;
    }
    public Signal Wait(string owner, Signal parent = null, bool remove = false, bool merge = false, int timeout = 0)
    {
        var operation = Signal.Start("Wait-STBackgroundTasks", parent);
        var receivedResults = new System.Collections.Generic.List<object>();
        var timer = Stopwatch.StartNew();
        if (timeout < 0 || timeout > 300000)
        {
            operation.LogMessage("Critical", "TimeoutMilliseconds must be 0..300000.");
            return operation;
        }
        foreach (var task in Items().Where(candidate => string.IsNullOrWhiteSpace(owner) || string.Equals(candidate.OwnerId, owner, StringComparison.OrdinalIgnoreCase)))
        {
            int remaining = timeout == 0 ? 0 : (int)Math.Max(1, timeout - timer.ElapsedMilliseconds);
            if (timeout > 0 && timer.ElapsedMilliseconds >= timeout)
            {
                operation.MergeSignal(Update(operation));
                if (Items().Any(candidate => candidate.OwnerId == task.OwnerId && candidate.State is "Queued" or "Running"))
                {
                    operation.LogMessage("Critical", "Background tasks timed out after " + timeout + " ms.");
                    return operation;
                }
            }
            var receivedResponse = Receive(task.TaskId, operation, true, remove, merge, remaining);
            operation.MergeSignal(receivedResponse);
            if (receivedResponse.Failure())
            {
                return operation;
            }
            if (receivedResponse.HasResult())
            {
                receivedResults.Add(receivedResponse.Result);
                if (merge)
                {
                    var completionEnvelope = Paths.Read(receivedResponse.Result, "CompletionEnvelope");
                    var initializationSignal = SignalSnapshotCodec.FromSignalRecord(Paths.Read(completionEnvelope, "InitializationSignal"), ContextRestorer);
                    var workerSignal = SignalSnapshotCodec.FromSignalRecord(Paths.Read(completionEnvelope, "WorkerSignal"), ContextRestorer);
                    if (initializationSignal != null)
                    {
                        operation.MergeSignal(initializationSignal);
                    }
                    if (workerSignal != null)
                    {
                        operation.MergeSignal(workerSignal);
                    }
                    var error = V.String(completionEnvelope, "Error");
                    if (!string.IsNullOrWhiteSpace(error))
                    {
                        operation.LogMessage("Critical", error);
                    }
                }
            }
        }
        operation.SetResult(receivedResults.ToArray());
        return operation;
    }
    public Signal Stop(string id, Signal parent = null)
    {
        var operation = Signal.Start("Stop-STBackgroundTask", parent);
        if (Tasks[id] is not PhaseTask task)
        {
            operation.LogMessage("Critical", "Background task '" + id + "' was not found.");
            return operation;
        }
        var priorState = task.State;
        bool alreadyTerminal = priorState is "Completed" or "Failed" or "Cancelled";
        try
        {
            if (alreadyTerminal && (task.CleanupFailed || OwnsHandles(task)))
            {
                throw new InvalidOperationException("Terminal task cleanup is unresolved.");
            }
            if (priorState == "Queued" && task.StopHandle != null)
            {
                throw new InvalidOperationException("Queued task has an unresolved stop operation; ownership retained.");
            }
            if (!alreadyTerminal && priorState != "Queued")
            {
                if (priorState != "Running" || task.PowerShell == null || task.Runspace == null || task.Handle == null)
                {
                    throw new InvalidOperationException("Unsupported or incomplete active state.");
                }
                if (task.StopHandle == null && V.Truth(Primitive(task, "Completed")))
                {
                    throw new InvalidOperationException("Background task has completed but is pending finalization; use GetPhaseStatus or AwaitPhase.");
                }
                var timer = Stopwatch.StartNew();
                if (task.StopHandle == null)
                {
                    Primitive(task, "BeginStop");
                }
                if (!V.Truth(Primitive(task, "WaitStop")))
                {
                    throw new TimeoutException("Stop operation did not complete within 30000 ms.");
                }
                if (!V.Text(Primitive(task, "InvocationState")).Equals("Stopped", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("Stop operation state is not Stopped.");
                }
                Primitive(task, "CloseAsync");
                while (true)
                {
                    var state = V.Text(Primitive(task, "RunspaceState"));
                    if (state == "Closed")
                    {
                        break;
                    }
                    if (state == "Broken")
                    {
                        throw new InvalidOperationException("Runspace became broken during CloseAsync.");
                    }
                    if (timer.ElapsedMilliseconds >= 30000)
                    {
                        throw new TimeoutException("CloseAsync did not close within remaining 30000 ms budget.");
                    }
                    Thread.Sleep((int)Math.Min(100, Math.Max(1, 30000 - timer.ElapsedMilliseconds)));
                }
                Primitive(task, "DisposeClosed");
                task.PowerShell = task.Runspace = task.Handle = task.StopHandle = null;
            }
            if (!alreadyTerminal)
            {
                task.State = "Cancelled";
                task.CompletedUtc = DateTime.UtcNow;
                task.CancellationAcknowledged = true;
            }
            operation.SetResult(new PhaseStopStatus
            {
                TaskId = task.TaskId,
                TaskName = task.TaskName,
                OwnerId = task.OwnerId,
                State = task.State,
                CreatedUtc = task.CreatedUtc,
                StartedUtc = task.StartedUtc,
                CompletedUtc = task.CompletedUtc,
                PriorState = priorState,
                StopRequested = !alreadyTerminal,
                StopCompleted = !alreadyTerminal,
                RunspaceClosed = alreadyTerminal ? null : true,
                AlreadyTerminal = alreadyTerminal
            });
        }
        catch (Exception error)
        {
            operation.LogMessage("Critical", "Failed to stop background task '" + id + "'; ownership retained: " + error.Message, null, error);
        }
        return operation;
    }
}
