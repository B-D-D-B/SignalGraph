using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using SignalGraph;
using SovereignTrust.Foundation.Utilities.Conduction;
using SovereignTrust.Foundation.Utilities.Graph;
using SovereignTrust.Foundation.Utilities.Threading;
using ValueData = SignalGraph.ValueData;
namespace SovereignTrust.Foundation.Classes.Adapters.Condenser;

public sealed partial class PlanCondenser
{
    public int NativeAsyncInvocations { get; private set; }
    public int NativeWorkerInvocations { get; private set; }
    static string Owner(Signal item) => "Item:" + RuntimeHelpers.GetHashCode(item);
    object Environment(Signal conduction) => Paths.Required(conduction, "*.#.EnvironmentDetails.@");
    static bool Boolean(object owner, string path, bool fallback = false)
    {
        var value = Paths.Read(owner, path, fallback) ?? fallback;
        if (value is not bool booleanValue)
        {
            throw new ArgumentException(path + " must be a boolean.");
        }
        return booleanValue;
    }

    public Signal CompletePhaseTask(string id, Signal item, Signal parent = null, string collision = "Error", int timeout = 0, bool remove = false)
        => CompletePhaseTask(Conductor.Tasks, id, item, parent, collision, timeout, remove);

    public static Signal CompletePhaseTask(PhaseTaskRegistry registry, string id, Signal item, Signal parent, string collision, int timeout, bool remove)
    {
        var operationSignal = SignalGraph.Signal.Start("Complete-PlanPhaseTask", parent);
        try
        {
            if (!new[] { "Error", "PreserveParent", "OverwriteParent" }.Contains(collision, StringComparer.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Config.ResultCollisionAction must be Error, PreserveParent, or OverwriteParent.");
            }
            var received = registry.Receive(id, operationSignal, true, remove, false, timeout);
            if (!received.HasResult())
            {
                operationSignal.MergeSignal(received);
                return operationSignal;
            }
            var envelope = Paths.Read(received.Result, "CompletionEnvelope");
            if (envelope == null)
            {
                operationSignal.MergeSignal(received);
                throw new ArgumentException("Background phase task '" + id + "' did not return a completion envelope.");
            }
            var initializationSignal = SignalSnapshotCodec.FromSignalRecord(Paths.Read(envelope, "InitializationSignal"), registry.ContextRestorer);
            var workerSignal = SignalSnapshotCodec.FromSignalRecord(Paths.Read(envelope, "WorkerSignal"), registry.ContextRestorer);
            if (initializationSignal != null)
            {
                operationSignal.MergeSignal(initializationSignal);
            }
            if (workerSignal != null)
            {
                CopyProperties(workerSignal, operationSignal);
                operationSignal.MergeSignal(workerSignal);
            }
            operationSignal.MergeSignal(received);
            if (ValueData.Truth(Paths.Read(envelope, "Failed")) || operationSignal.Failure())
            {
                var error = ValueData.String(envelope, "Error");
                if (!string.IsNullOrWhiteSpace(error))
                {
                    operationSignal.LogMessage("Critical", error);
                }
                return operationSignal;
            }
            if (item.Pointer is not Graph graph)
            {
                throw new ArgumentException("AwaitPhase ItemSignal does not have a Graph pointer.");
            }
            foreach (var record in ValueData.Items(Paths.Read(workerSignal?.Result, "ExportedResults")))
            {
                var key = ValueData.String(record, "Key");
                if (graph.Grid.Contains(key))
                {
                    if (collision.Equals("Error", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ArgumentException("Cannot import background phase result '" + key + "' because the parent graph already contains that key.");
                    }
                    if (collision.Equals("PreserveParent", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }
                var imported = SignalGraph.Signal.Start(ValueData.String(record, "Name"), item);
                var metadata = Paths.Read(record, "Meta");
                if (metadata != null)
                {
                    imported.SetMeta(metadata);
                }
                if (ValueData.Truth(Paths.Read(record, "HasResult")))
                {
                    imported.SetResult(Paths.Read(record, "Result"));
                }
                if (operationSignal.MergeSignalAndVerifyFailure(graph.RegisterSignal(key, imported)))
                {
                    return operationSignal;
                }
            }
            operationSignal.SetResult(Paths.Read(received.Result, "Status"));
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", error.Message, null, error);
        }
        return operationSignal;
    }
    Signal InvokeAsync(string activity, Signal conduction, object plan, Signal item)
    {
        NativeAsyncInvocations++;
        var operationSignal = SignalGraph.Signal.Start("PlanCondenser.Invoke", item);
        object planState = null;
        try
        {
            planState = Hook("PlanBegin", operationSignal, conduction, plan, item, value: activity);
            if (activity.Equals("InvokePhaseAsync", StringComparison.OrdinalIgnoreCase))
            {
                var selectedSteps = ResolveInsertPhaseSteps(operationSignal, conduction, plan, item);
                if (operationSignal.MergeSignalAndVerifyFailure(selectedSteps) || !selectedSteps.HasResult())
                {
                    return operationSignal;
                }
                var environment = Environment(conduction);
                if (!Boolean(environment, "Config.SupportParallelism"))
                {
                    throw new ArgumentException("InvokePhaseAsync requires Environment Config.SupportParallelism to be true.");
                }
                var snapshot = SignalSnapshotCodec.Export(item, operationSignal);
                if (operationSignal.MergeSignalAndVerifyFailure(snapshot) || !snapshot.HasResult())
                {
                    return operationSignal;
                }
                var phase = ValueData.Dictionary("Name", ValueData.String(plan, "Name"), "Config", Paths.Read(plan, "Config"), "Steps", ValueData.Items(selectedSteps.Result));
                Hook("PhaseContext", selectedSteps, conduction, phase, item);
                var workerContext = ValueData.Dictionary(
                    "FailureScopeId", conduction.Id,
                    "FailureNodeProofs", Hook("TransferProofs", operationSignal, conduction, phase, item),
                    "SnapshotJson", snapshot.Result,
                    "ReturnKeys", ValueData.Items(Paths.Read(plan, "Config.ReturnKeys")),
                    "FailureExecution", item.GetProperty("FailureExecution"));
                int maxBackgroundPhases = Convert.ToInt32(Paths.Read(plan, "Config.MaxBackgroundPhases", Paths.Read(environment, "Config.MaxBackgroundPhases", 4)));
                var started = Conductor.Tasks.Start(operationSignal,
                    ValueData.Dictionary(
                        "Environment", environment,
                        "WorkItem", ValueData.Dictionary("Index", 0, "Phase", phase),
                        "Context", workerContext,
                        "Command", "Invoke-PlanPhaseWorker",
                        "Module", null,
                        "SerializeWork", true),
                    ValueData.String(plan, "Config.TaskName", ValueData.String(plan, "Name")), Owner(item), maxBackgroundPhases, Boolean(plan, "Config.DebugInline"));
                operationSignal.MergeSignal(started);
                if (started.HasResult())
                {
                    operationSignal.SetResult(started.Result);
                }
                return operationSignal;
            }

            int timeout = 0;
            if (activity.StartsWith("Await", StringComparison.OrdinalIgnoreCase)
                && Paths.TryMember(Paths.Read(plan, "Config"), "TimeoutMilliseconds", out var configuredTimeout))
            {
                if (configuredTimeout is not int && configuredTimeout is not long
                    || Convert.ToInt64(configuredTimeout) < 1 || Convert.ToInt64(configuredTimeout) > 300000)
                {
                    throw new ArgumentException("Config.TimeoutMilliseconds must be a native Int32 or Int64 from 1 through 300000.");
                }
                timeout = Convert.ToInt32(configuredTimeout);
            }
            var path = activity.Equals("AwaitAllPhases", StringComparison.OrdinalIgnoreCase) ? null : Paths.Read(plan, "Path");
            var taskId = path is string rawTaskId ? rawTaskId : ValueData.String(path, "TaskId");
            string collision = ValueData.String(plan, "Config.ResultCollisionAction", "Error");
            Signal result;
            if (activity.StartsWith("Await", StringComparison.OrdinalIgnoreCase)
                && !new[] { "Error", "PreserveParent", "OverwriteParent" }.Contains(collision, StringComparer.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Config.ResultCollisionAction must be Error, PreserveParent, or OverwriteParent.");
            }
            if (activity.Equals("AwaitAllPhases", StringComparison.OrdinalIgnoreCase))
            {
                var waited = Conductor.Tasks.Wait(Owner(item), operationSignal, false, false, timeout);
                operationSignal.MergeSignal(waited);
                if (waited.Failure())
                {
                    return operationSignal;
                }
                foreach (var received in ValueData.Items(waited.Result))
                {
                    var completed = CompletePhaseTask(ValueData.String(received, "Status.TaskId"), item, operationSignal, collision, 0, true);
                    CopyProperties(completed, operationSignal);
                    if (operationSignal.MergeSignalAndVerifyFailure(completed))
                    {
                        return operationSignal;
                    }
                }
                operationSignal.SetResult(ValueData.Items(waited.Result).Select(received => Paths.Read(received, "Status")).ToArray());
                return operationSignal;
            }
            if (string.IsNullOrWhiteSpace(taskId))
            {
                throw new ArgumentException(activity + " requires a task ID in Plan.Path.");
            }
            if (activity.Equals("AwaitPhase", StringComparison.OrdinalIgnoreCase))
            {
                result = CompletePhaseTask(taskId, item, operationSignal, collision, timeout, true);
            }
            else if (activity.Equals("GetPhaseStatus", StringComparison.OrdinalIgnoreCase))
            {
                result = Conductor.Tasks.Get(taskId, operationSignal);
            }
            else
            {
                result = Conductor.Tasks.Stop(taskId, operationSignal);
            }
            CopyProperties(result, operationSignal);
            operationSignal.MergeSignal(result);
            if (result.HasResult())
            {
                operationSignal.SetResult(result.Result);
            }
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", error.Message, null, error);
        }
        finally
        {
            Hook("PlanEnd", operationSignal, conduction, plan, item, state: planState);
        }
        return operationSignal;
    }
    void ParallelIterations(Signal operationSignal, Signal conduction, object plan, Signal item, object state, object[] values, List<object> outcomes)
    {
        var environment = Environment(conduction);
        bool parallelismSupported = Boolean(environment, "Config.SupportParallelism");
        bool reuseItemSignalGrid = Boolean(plan, "Config.Threading.ReuseItemSignalGrid");
        bool debugInline = Boolean(plan, "Config.Threading.DebugInline");
        int warmup = Convert.ToInt32(Paths.Read(plan, "Config.Threading.Warmup", 0));
        if (warmup < 0)
        {
            throw new ArgumentException("Plan.Config.Threading.Warmup cannot be less than 0.");
        }
        int environmentMaxParallelism = Convert.ToInt32(Paths.Read(environment, "Config.MaxParallelism", 1));
        int maxThreads = Math.Max(1, Convert.ToInt32(Paths.Read(plan, "Config.Threading.MaxThreads", environmentMaxParallelism)));
        _ = Convert.ToInt32(Paths.Read(plan, "Config.Threading.DebugWorkItemIndex", warmup));
        int serialCount = parallelismSupported ? Math.Min(warmup, values.Length) : values.Length;
        string iterationName = ValueData.String(plan, "Config.IterationName", "Iteration");
        string failurePolicy = ValueData.String(state, "Execution.Action", ValueData.String(plan, "Config.OnIterationFailure", "Stop"));
        for (int index = 0; index < serialCount; index++)
        {
            var iterationResult = InvokeIteration(conduction, item, plan, values[index], index, iterationName, values);
            operationSignal.MergeSignal(iterationResult);
            CopyProperties(iterationResult, operationSignal);
            var outcome = iterationResult.GetProperty("IterationOutcome");
            outcomes.Add(outcome);
            if (ValueData.String(outcome, "FailureKind") == "Fatal"
                || failurePolicy.Equals("Stop", StringComparison.OrdinalIgnoreCase) && !ValueData.Truth(Paths.Read(outcome, "Completed")))
            {
                return;
            }
        }
        if (!parallelismSupported || serialCount == values.Length)
        {
            return;
        }

        var work = Enumerable.Range(serialCount, values.Length - serialCount)
            .Select(index => (object)ValueData.Dictionary("Index", index, "Value", values[index], "Plan", ClonePlan(plan))).ToArray();
        var workerContext = ValueData.Dictionary(
            "FailureScopeId", conduction.Id,
            "FailureNodeProofs", Hook("TransferProofs", operationSignal, conduction, plan, item),
            "SourceItemSignal", item,
            "IterationName", iterationName,
            "IterationArray", values,
            "ReuseItemSignalGrid", reuseItemSignalGrid,
            "FailureExecution", item.GetProperty("FailureExecution"));
        var pool = Conductor.Tasks.CreatePool();
        var poolResult = pool.Run(operationSignal, environment, work, "Invoke-PlanIterationWorker", maxThreads, workerContext, null, debugInline, true);
        operationSignal.MergeSignal(poolResult);
        CopyProperties(poolResult, operationSignal);
        bool cleanupSafe = pool.RetainedJobs.Count == 0 && pool.RetainedPool == null && !Equals(poolResult.GetProperty("CleanupComplete"), false);
        foreach (var record in ValueData.Items(poolResult.Result))
        {
            var initializationSignal = Paths.Read(record, "InitializationSignal") as Signal;
            var workerSignal = Paths.Read(record, "WorkerSignal") as Signal;
            if (initializationSignal != null)
            {
                operationSignal.MergeSignal(initializationSignal);
            }
            if (workerSignal != null)
            {
                operationSignal.MergeSignal(workerSignal);
                CopyProperties(workerSignal, operationSignal);
                var outcome = workerSignal.GetProperty("IterationOutcome") ?? workerSignal.Result;
                if (outcome != null && PhaseWorkerPool.ConsistentIterationOutcome(workerSignal, Convert.ToInt32(Paths.Read(record, "Index"))))
                {
                    bool envelopeFatal = initializationSignal == null
                        || initializationSignal.Failure()
                        || ValueData.Truth(Paths.Read(record, "InitializationFailed"))
                        || !string.IsNullOrWhiteSpace(ValueData.String(record, "Error"))
                        || ValueData.Truth(Paths.Read(record, "WorkerFailed")) != workerSignal.Failure()
                        || !cleanupSafe;
                    if (envelopeFatal)
                    {
                        operationSignal.LogMessage("Critical", "Iteration " + Paths.Read(record, "Index") + " envelope or pool cleanup failed.");
                        operationSignal.AddProperty("IterationFatal", true);
                        outcome = ValueData.Dictionary(
                            "Index", Paths.Read(outcome, "Index"),
                            "Attempted", Paths.Read(outcome, "Attempted"),
                            "AttemptKnown", Paths.Read(outcome, "AttemptKnown"),
                            "Completed", false,
                            "FailureKind", "Fatal",
                            "CleanupComplete", ValueData.Truth(Paths.Read(outcome, "CleanupComplete")) && cleanupSafe,
                            "FailureContext", Paths.Read(outcome, "FailureContext"));
                    }
                    outcomes.Add(outcome);
                    continue;
                }
            }
            // A real failed initializer proves nonentry; a missing worker alone does not.
            bool knownNonentry = workerSignal == null && initializationSignal != null && initializationSignal.Failure()
                && Paths.Read(record, "InitializationFailed") is true;
            outcomes.Add(ValueData.Dictionary(
                "Index", Paths.Read(record, "Index"),
                "Attempted", false,
                "AttemptKnown", knownNonentry && cleanupSafe,
                "Completed", false,
                "FailureKind", "Fatal",
                "CleanupComplete", knownNonentry && cleanupSafe,
                "FailureContext", null));
            operationSignal.AddProperty("IterationFatal", true);
        }
        // Submitted work without a collected envelope is unknown, never proven unstarted.
        foreach (var submittedIndex in ValueData.Items(poolResult.GetProperty("SubmittedIndices")))
        {
            int index = Convert.ToInt32(submittedIndex);
            if (!outcomes.Any(outcome => Convert.ToInt32(Paths.Read(outcome, "Index")) == index))
            {
                outcomes.Add(ValueData.Dictionary(
                    "Index", index,
                    "Attempted", false,
                    "AttemptKnown", false,
                    "Completed", false,
                    "FailureKind", "Fatal",
                    "CleanupComplete", false,
                    "FailureContext", null));
                operationSignal.AddProperty("IterationFatal", true);
            }
        }
    }
    public static Signal RunWorker(EnvironmentRuntime runtime, object work, object context, bool phaseWorker)
    {
        var resolved = runtime.Conductor.GetFamily("Condenser").ResolveSlot("PlanCondenser");
        if (resolved.Failure() || resolved.Result is not PlanCondenser owner)
        {
            throw new InvalidOperationException("Selected native Plan owner is required.");
        }
        return owner.RunWorkerCore(runtime, work, context, phaseWorker);
    }

    Signal RunWorkerCore(EnvironmentRuntime runtime, object work, object context, bool phaseWorker)
    {
        NativeWorkerInvocations++;
        int index = Convert.ToInt32(Paths.Read(work, "Index"));
        var conduction = runtime.ConductionSignal;
        var plan = Paths.Read(work, phaseWorker ? "Phase" : "Plan");
        var operationSignal = SignalGraph.Signal.Start((phaseWorker ? "Invoke-PlanPhaseWorker:" : "Invoke-PlanIterationWorker:") + index, conduction);
        Signal item = null;
        var boundary = ValueData.Dictionary(
            "Runtime", runtime,
            "Index", index,
            "Context", context,
            "FailureContext", null,
            "Kind", phaseWorker ? "PhaseWorker" : "IterationWorker");
        try
        {
            Paths.WriteMember(boundary, "FailureContext", runtime.GetWorkerFailureContext(work, context));
            Hook("WorkerPrepare", operationSignal, conduction, plan, conduction, value: boundary);
            if (phaseWorker)
            {
                var imported = SignalSnapshotCodec.Import(ValueData.String(context, "SnapshotJson"), conduction, "BackgroundPhaseItem:" + index);
                if (operationSignal.MergeSignalAndVerifyFailure(imported) || !imported.HasResult())
                {
                    return operationSignal;
                }
                item = (Signal)imported.Result;
                if (item.Meta is not System.Collections.IDictionary)
                {
                    item.SetMeta(ValueData.Dictionary(ValueData.Members(item.Meta).SelectMany(member => new[] { (object)member.Key, member.Value }).ToArray()));
                }
            }
            else
            {
                if (conduction.Pointer is not Graph graph)
                {
                    throw new ArgumentException("Worker runtime does not have a Graph pointer.");
                }
                var sourceItem = Paths.Read(context, "SourceItemSignal") as Signal ?? throw new ArgumentException("Iteration SourceItemSignal is required.");
                if (ValueData.Truth(Paths.Read(context, "ReuseItemSignalGrid")))
                {
                    var fork = GraphUtilities.NewSignalPointerFork(sourceItem, "IterationItem:" + index, conduction, graph, ForkCollisionAction.PreserveTarget, null, true, true);
                    if (operationSignal.MergeSignalAndVerifyFailure(fork) || !fork.HasResult())
                    {
                        return operationSignal;
                    }
                    item = (Signal)fork.Result;
                }
                else
                {
                    item = SignalGraph.Signal.Start("IterationItem:" + index, conduction);
                    item.SetPointer(graph);
                    if (sourceItem.Jacket != null)
                    {
                        item.SetJacket(sourceItem.Jacket);
                    }
                    if (sourceItem.Result != null)
                    {
                        item.SetResult(sourceItem.Result);
                    }
                }
            }
            item.AddProperty("FailureExecution", Paths.Read(context, "FailureExecution"));
            var workerResult = phaseWorker
                ? InvokePhase(conduction, plan, item, ValueData.Items(Paths.Read(context, "ReturnKeys")).Select(ValueData.Text).ToArray())
                : InvokeIteration(conduction, item, plan, Paths.Read(work, "Value"), index, ValueData.String(context, "IterationName"), ValueData.Items(Paths.Read(context, "IterationArray")));
            CopyProperties(workerResult, operationSignal);
            operationSignal.MergeSignal(workerResult);
            if (phaseWorker)
            {
                if (workerResult.HasResult())
                {
                    operationSignal.SetResult(workerResult.Result);
                }
            }
            else
            {
                var outcome = workerResult.GetProperty("IterationOutcome");
                if (outcome != null)
                {
                    operationSignal.AddProperty("IterationOutcome", outcome);
                    operationSignal.SetResult(outcome);
                }
            }
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", (phaseWorker ? "Background phase worker failed: " : "Iteration worker " + index + " failed: ") + error.Message, null, error);
        }
        finally
        {
            Hook("WorkerEnd", operationSignal, conduction, plan, item ?? conduction, value: boundary);
            if (!phaseWorker && !operationSignal.HasResult())
            {
                var outcome = ValueData.Dictionary(
                    "Index", index,
                    "Attempted", false,
                    "AttemptKnown", false,
                    "Completed", false,
                    "FailureKind", "Fatal",
                    "CleanupComplete", false,
                    "FailureContext", null);
                operationSignal.AddProperty("IterationOutcome", outcome);
                operationSignal.SetResult(outcome);
            }
        }
        return operationSignal;
    }
}
