#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace SovereignTrust.Foundation.Utilities.Adapters.Condenser.Execution;

public sealed record ExecutionAttemptSummary(Guid AttemptId, int Ordinal, ExecutionDisposition Disposition,
    ExecutionAcceptance Acceptance, ExecutionReplay Replay, string? ProviderCode, int? Status,
    long ElapsedMs, bool CleanupComplete, bool CancellationAcknowledged, string? Diagnostic);

public sealed class ExecutionSummary
{
    public int Version => 1;
    public Guid OperationId { get; }
    public string FinalDisposition { get; }
    public string Reason { get; }
    public int AttemptsStarted { get; }
    public int AttemptsCompleted { get; }
    public int RetryCount => Math.Max(0, AttemptsStarted - 1);
    public long ElapsedMs { get; }
    public long QueueMs { get; }
    public long DelayMs { get; }
    public string? Service { get; }
    public bool CleanupComplete { get; }
    public IReadOnlyList<ExecutionAttemptSummary> Attempts { get; }
    internal IReadOnlyList<ExecutionAttemptOutcome> Diagnostics { get; }
    internal ExecutionSummary(Guid operationId, string disposition, string reason, int started, long elapsed,
        long queue, long delay, string? service, bool cleanup, IList<ExecutionAttemptSummary> attempts, IList<ExecutionAttemptOutcome>? diagnostics = null)
    {
        OperationId = operationId;
        FinalDisposition = disposition;
        Reason = reason;
        AttemptsStarted = started;
        AttemptsCompleted = 0;
        foreach (var attempt in attempts)
        {
            if (attempt.CleanupComplete)
            {
                AttemptsCompleted++;
            }
        }
        ElapsedMs = elapsed;
        QueueMs = queue;
        DelayMs = delay;
        Service = service;
        CleanupComplete = cleanup;
        Attempts = new ReadOnlyCollection<ExecutionAttemptSummary>(new List<ExecutionAttemptSummary>(attempts));
        Diagnostics = new ReadOnlyCollection<ExecutionAttemptOutcome>(diagnostics == null ? new List<ExecutionAttemptOutcome>() : new List<ExecutionAttemptOutcome>(diagnostics));
    }
}

internal sealed class ExecutionResult
{
    internal ExecutionSummary Summary { get; }
    internal ExecutionAttemptOutcome? FinalAttempt { get; }
    internal IReadOnlyList<ExecutionAttemptOutcome> Diagnostics { get; }
    internal bool Success => Summary.FinalDisposition is "Succeeded" or "Accepted";
    internal ExecutionResult(ExecutionSummary summary, ExecutionAttemptOutcome? final, IList<ExecutionAttemptOutcome> diagnostics)
    {
        Summary = summary;
        FinalAttempt = final;
        Diagnostics = new ReadOnlyCollection<ExecutionAttemptOutcome>(new List<ExecutionAttemptOutcome>(diagnostics));
    }
}
