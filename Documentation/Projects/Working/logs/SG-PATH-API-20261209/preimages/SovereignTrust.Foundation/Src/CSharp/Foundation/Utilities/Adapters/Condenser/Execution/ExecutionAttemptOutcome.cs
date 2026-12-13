#nullable enable
using System;
using System.Threading.Tasks;

namespace SovereignTrust.Foundation.Utilities.Adapters.Condenser.Execution;

public enum ExecutionDisposition { Succeeded, TransientFailure, TerminalFailure, Accepted, Unknown, Cancelled }
public enum ExecutionAcceptance { NotAccepted, Accepted, Unknown }
public enum ExecutionReplay { Never, Idempotent, IdempotencyKey, NotAcceptedOnly }

/// <summary>Produced only by trusted native bindings; declarative metadata is never deserialized into this type.</summary>
public sealed class ExecutionAttemptOutcome
{
    public ExecutionDisposition Disposition { get; }
    public ExecutionAcceptance Acceptance { get; }
    public ExecutionReplay Replay { get; }
    public string? ProviderCode { get; }
    public int? Status { get; }
    public TimeSpan? RetryAfter { get; }
    public bool CleanupComplete { get; }
    public bool CancellationAcknowledged { get; }
    public bool HasResult { get; }
    // Opaque in-process result/Signal and exception references never enter scalar diagnostics.
    internal object? Result { get; }
    internal object? FinalSignal { get; }
    internal Exception? Error { get; }
    internal Task? PendingTermination { get; }
    internal bool StableIdempotencyKey { get; }
    internal string? RetryAfterDiagnostic { get; }
    internal bool HadFailureSignal { get; }

    internal ExecutionAttemptOutcome(ExecutionDisposition disposition, ExecutionAcceptance acceptance = ExecutionAcceptance.Unknown,
        ExecutionReplay replay = ExecutionReplay.Never, object? result = null, object? finalSignal = null,
        string? providerCode = null, int? status = null, TimeSpan? retryAfter = null,
        bool cleanupComplete = true, bool cancellationAcknowledged = true, Exception? error = null,
        Task? pendingTermination = null, bool stableIdempotencyKey = false, string? retryAfterDiagnostic = null, bool hadFailureSignal = false)
    {
        if (!cleanupComplete && pendingTermination == null)
        {
            throw new ArgumentException("Uncertain cleanup requires actual termination ownership.");
        }
        if (cleanupComplete && pendingTermination != null && !pendingTermination.IsCompleted)
        {
            throw new ArgumentException("Active work cannot claim cleanup.");
        }
        Disposition = disposition;
        Acceptance = acceptance;
        Replay = replay;
        Result = disposition is ExecutionDisposition.Succeeded or ExecutionDisposition.Accepted ? result : null;
        HasResult = Result != null;
        FinalSignal = finalSignal;
        ProviderCode = providerCode;
        Status = status;
        RetryAfter = retryAfter >= TimeSpan.Zero ? retryAfter : null;
        RetryAfterDiagnostic = retryAfter < TimeSpan.Zero ? "InvalidRetryAfter" : retryAfterDiagnostic;
        CleanupComplete = cleanupComplete;
        CancellationAcknowledged = cancellationAcknowledged;
        Error = error;
        PendingTermination = pendingTermination == null ? null : CompletionOnly(pendingTermination);
        StableIdempotencyKey = stableIdempotencyKey;
        HadFailureSignal = hadFailureSignal;
    }
    // A Task<TResponse> owns its result after completion. Retain only termination state,
    // while the source continuation remains attached until the actual work terminates.
    private static Task CompletionOnly(Task source)
    {
        if (System.Threading.ExecutionContext.IsFlowSuppressed())
        {
            return ObserveTermination(source);
        }
        using (System.Threading.ExecutionContext.SuppressFlow())
        {
            return ObserveTermination(source);
        }
    }
    private static Task ObserveTermination(Task source)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = source.ContinueWith(static (completedTask, completionState) =>
        {
            _ = completedTask.Exception;
            ((TaskCompletionSource)completionState!).TrySetResult();
        }, completion, System.Threading.CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return completion.Task;
    }
    internal static void OnTermination(Task source, Action terminated)
    {
        // Native cleanup owns only the explicitly supplied accounting/CTS callback.
        // Never capture owner AsyncLocals (which can contain a prepared request).
        void Attach() => _ = source.ContinueWith(static (completedTask, terminationCallback) =>
        {
            _ = completedTask.Exception;
            ((Action)terminationCallback!)();
        }, terminated, System.Threading.CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        if (System.Threading.ExecutionContext.IsFlowSuppressed())
        {
            Attach();
        }
        else
        {
            using (System.Threading.ExecutionContext.SuppressFlow())
            {
                Attach();
            }
        }
    }
    internal ExecutionAttemptOutcome DiagnosticCopy() => new(Disposition, Acceptance, Replay,
        providerCode: ProviderCode, status: Status, retryAfter: RetryAfter, cleanupComplete: CleanupComplete,
        cancellationAcknowledged: CancellationAcknowledged, error: Error, pendingTermination: PendingTermination,
        stableIdempotencyKey: StableIdempotencyKey, retryAfterDiagnostic: RetryAfterDiagnostic, hadFailureSignal: HadFailureSignal);
    internal bool CanReplay => Disposition == ExecutionDisposition.TransientFailure && CleanupComplete && CancellationAcknowledged &&
        (Replay == ExecutionReplay.Idempotent || Replay == ExecutionReplay.IdempotencyKey && StableIdempotencyKey ||
         Replay == ExecutionReplay.NotAcceptedOnly && Acceptance == ExecutionAcceptance.NotAccepted);
}
