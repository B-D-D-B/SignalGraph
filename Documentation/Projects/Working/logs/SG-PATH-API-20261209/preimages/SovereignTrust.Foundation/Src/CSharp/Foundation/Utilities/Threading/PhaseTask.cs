using SignalGraph;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using SovereignTrust.Foundation.Utilities.Conduction;
using V = SignalGraph.ValueData;
namespace SovereignTrust.Foundation.Utilities.Threading;
public sealed class PhaseTask : PhaseTaskStatus
{
    public int MaxConcurrent { get; set; }
    public object Payload { get; set; }
    // Legacy opaque host-handle names; no PowerShell binder is provided.
    public object PowerShell { get; set; }
    public object Runspace { get; set; }
    public object Handle { get; set; }
    public object StopHandle { get; set; }
    public object CompletionEnvelope { get; set; }
    public string Error { get; set; }
    public bool CleanupFailed { get; set; }
    public bool CancellationAcknowledged { get; set; }
    public bool Inline { get; set; }
    public Func<string, object, object> Host { get; set; }
    public WorkerFailureContext FailureContext { get; private set; }
    readonly object failureContextGate = new();
    Guid? boundFailureRuntime;
    public void PrepareFailureContext(object scope, object[] proofs)
    {
        lock (failureContextGate)
        {
            if (FailureContext != null)
            {
                throw new InvalidOperationException("Task failure context was already sealed.");
            }
            if (scope != null && scope is not string)
            {
                throw new ArgumentException("Optional failure scope must be a string or null.");
            }
            if (string.IsNullOrWhiteSpace(TaskId))
            {
                throw new InvalidOperationException("A native task identity is required.");
            }
            FailureContext = new WorkerFailureContext(TaskId, Convert.ToInt32(Paths.Read(Payload, "WorkItem.Index")), (string)scope, proofs);
        }
    }
    public void VerifyFailureContext()
    {
        if (FailureContext == null || TaskId != FailureContext.TaskId || Convert.ToInt32(Paths.Read(Payload, "WorkItem.Index")) != FailureContext.WorkerIndex)
        {
            throw new InvalidOperationException("Native task failure context identity mismatch.");
        }
    }
    public void BindFailureContext(EnvironmentRuntime runtime, string taskId, object work, object context)
    {
        if (runtime == null)
        {
            throw new ArgumentNullException(nameof(runtime));
        }
        lock (failureContextGate)
        {
            VerifyFailureContext();
            int index = Convert.ToInt32(Paths.Read(work, "Index"));
            if (!V.Truth(Paths.Read(Payload, "SerializeWork")) && (!ReferenceEquals(work, Paths.Read(Payload, "WorkItem")) || !ReferenceEquals(context, Paths.Read(Payload, "Context"))))
            {
                throw new InvalidOperationException("Native task business references changed before binding.");
            }
            if (taskId != TaskId || index != FailureContext.WorkerIndex || boundFailureRuntime.HasValue && boundFailureRuntime.Value != runtime.CreationIdentifier)
            {
                throw new InvalidOperationException("Native task failure context binding mismatch.");
            }
            runtime.BindWorkerFailureContext(FailureContext, work, context);
            boundFailureRuntime = runtime.CreationIdentifier;
        }
    }
    public PhaseTaskStatus Status() => new()
    {
        TaskId = TaskId,
        TaskName = TaskName,
        OwnerId = OwnerId,
        State = State,
        CreatedUtc = CreatedUtc,
        StartedUtc = StartedUtc,
        CompletedUtc = CompletedUtc
    };
}

// Immutable diagnostic facts only: no holder, business context, Signal or Graph reference.
public sealed class WorkerFailureContext
{
    public string ScopeId { get; }
    public string TaskId { get; }
    public int WorkerIndex { get; }
    public IReadOnlyList<string> Proofs { get; }
    internal WorkerFailureContext(string taskId, int index, string scope, object[] proofs)
    {
        TaskId = taskId;
        WorkerIndex = index;
        ScopeId = scope;
        var proofSnapshot = new List<string>();
        foreach (var rawProof in proofs ?? Array.Empty<object>())
        {
            var proof = rawProof as string;
            if (proof == null || proof.Length != 64)
            {
                throw new ArgumentException("Expected an already filtered failure proof.");
            }
            foreach (var character in proof)
            {
                if (!(character >= '0' && character <= '9' || character >= 'A' && character <= 'F'))
                {
                    throw new ArgumentException("Expected an uppercase failure proof.");
                }
            }
            if (proofSnapshot.Count == 256)
            {
                throw new ArgumentException("Failure proof snapshot exceeds the existing cap.");
            }
            proofSnapshot.Add(proof);
        }
        Proofs = new ReadOnlyCollection<string>(proofSnapshot);
    }
}
