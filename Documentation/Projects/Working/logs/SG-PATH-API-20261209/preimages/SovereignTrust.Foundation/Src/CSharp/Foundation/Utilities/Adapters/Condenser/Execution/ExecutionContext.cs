#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace SovereignTrust.Foundation.Utilities.Adapters.Condenser.Execution;

public sealed class ExecutionContext
{
    public Guid OperationId { get; }
    public Guid AttemptId { get; }
    public int Ordinal { get; }
    public Guid RetryOwnerToken { get; }
    public int ProcessId { get; }
    public Guid RuntimeClosureId { get; }
    public Guid RegistryInstanceId { get; }
    public int OwnerManagedThreadId { get; }
    internal ServiceAdmissionRegistry Registry { get; }
    internal int AttemptTimeoutMs { get; }
    internal Func<int> RemainingTotalMs { get; }
    readonly Action requestCancellation;
    internal void RequestCancellation() => requestCancellation();
    internal ExecutionContext(Guid operation, Guid owner, int ordinal, ServiceAdmissionRegistry registry, int attemptTimeout, Func<int> remaining, Action requestCancellation)
    {
        OperationId = operation;
        AttemptId = Guid.NewGuid();
        RetryOwnerToken = owner;
        Ordinal = ordinal;
        Registry = registry;
        ProcessId = registry.ProcessId;
        RuntimeClosureId = ServiceAdmissionRegistry.RuntimeClosureId;
        RegistryInstanceId = registry.InstanceId;
        OwnerManagedThreadId = Environment.CurrentManagedThreadId;
        AttemptTimeoutMs = attemptTimeout;
        RemainingTotalMs = remaining;
        this.requestCancellation = requestCancellation;
    }
    internal void AssertOwner()
    {
        Registry.VerifyIdentity(ProcessId, RuntimeClosureId, RegistryInstanceId);
        if (Environment.CurrentManagedThreadId != OwnerManagedThreadId)
        {
            throw new InvalidOperationException("Execution owner thread mismatch.");
        }
    }
}

internal interface IExecutionClock
{
    long MonotonicMs { get; }
    DateTimeOffset UtcNow { get; }
    void Delay(int milliseconds, CancellationToken cancellation);
}
internal sealed class SystemExecutionClock : IExecutionClock
{
    public long MonotonicMs => (long)(Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency));
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    public void Delay(int milliseconds, CancellationToken cancellation)
    {
        if (cancellation.WaitHandle.WaitOne(milliseconds))
        {
            cancellation.ThrowIfCancellationRequested();
        }
    }
}

internal sealed class ExecutionBinding
{
    internal string Authority { get; }
    internal string ResourceScope { get; }
    internal string Classifier { get; }
    internal bool RequestLifetimeOnly { get; }
    internal Func<ExecutionContext, CancellationToken, ExecutionAttemptOutcome> InvokeOnce { get; }
    internal ExecutionBinding(string authority, string resourceScope, string classifier,
        Func<ExecutionContext, CancellationToken, ExecutionAttemptOutcome> invokeOnce, bool requestLifetimeOnly = true)
    {
        Authority = authority;
        ResourceScope = resourceScope;
        Classifier = classifier;
        InvokeOnce = invokeOnce;
        RequestLifetimeOnly = requestLifetimeOnly;
    }
}

/// <summary>Synchronous scheduling owner. All binding calls occur on the caller's thread.</summary>
internal sealed class ExecutionEngine
{
    static readonly AsyncLocal<Guid?> retryOwner = new();
    internal static bool HasRetryOwner => retryOwner.Value != null;
    readonly ServiceAdmissionRegistry registry;
    readonly IExecutionClock clock;
    readonly Func<int, int> random;
    internal ExecutionEngine(ServiceAdmissionRegistry registry, IExecutionClock? clock = null, Func<int, int>? random = null)
    {
        this.registry = registry;
        this.clock = clock ?? new SystemExecutionClock();
        this.random = random ?? (maximum => Random.Shared.Next(maximum));
    }

    internal ExecutionResult Execute(object policyValue, ExecutionBinding binding, CancellationToken cancellation = default, int? callerTimeoutMs = null, Guid? invocationId = null, long elapsedOffsetMs = 0)
    {
        using var invocationCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation, registry.ShutdownToken);
        cancellation = invocationCancellation.Token;
        Guid operationId = invocationId ?? Guid.NewGuid();
        long operationStartedAtMs = clock.MonotonicMs;
        long queueMs = 0;
        long delayMs = 0;
        int attemptsStarted = 0;
        ExecutionPolicy? policy = null;
        var summaries = new List<ExecutionAttemptSummary>(20);
        var diagnostics = new List<ExecutionAttemptOutcome>(20);
        ExecutionAttemptOutcome? finalAttempt = null;
        ExecutionResult Finish(string disposition, string reason, bool cleanup = true) => new(
            new ExecutionSummary(operationId, disposition, reason, attemptsStarted, elapsedOffsetMs + Math.Max(0, clock.MonotonicMs - operationStartedAtMs), queueMs, delayMs, policy?.Service, cleanup, summaries, diagnostics), finalAttempt, diagnostics);
        try
        {
            policy = ExecutionPolicy.Parse(policyValue);
        }
        catch (ArgumentException)
        {
            return Finish("TerminalFailure", "InvalidPolicy");
        }
        if (retryOwner.Value != null)
        {
            return Finish("TerminalFailure", "NestedOwner");
        }
        if (!binding.RequestLifetimeOnly)
        {
            return Finish("TerminalFailure", "InvalidService");
        }
        try
        {
            if (policy.Service != null)
            {
                registry.Resolve(policy.Service, binding.Authority, binding.ResourceScope, binding.Classifier);
            }
        }
        catch (ArgumentException)
        {
            return Finish("TerminalFailure", "InvalidService");
        }
        int totalTimeoutMs = callerTimeoutMs.HasValue ? Math.Min(policy.TotalTimeoutMs, Math.Max(0, callerTimeoutMs.Value)) : policy.TotalTimeoutMs;
        int Remaining() => (int)Math.Max(0, totalTimeoutMs - Math.Min(totalTimeoutMs, Math.Max(0, clock.MonotonicMs - operationStartedAtMs)));
        var retryOwnerToken = Guid.NewGuid();
        retryOwner.Value = retryOwnerToken;
        try
        {
            for (int ordinal = 1; ordinal <= policy.MaxAttempts; ordinal++)
            {
                if (cancellation.IsCancellationRequested)
                {
                    return Finish("Cancelled", "Cancelled");
                }
                if (Remaining() == 0)
                {
                    return Finish("TerminalFailure", "DeadlineExceeded");
                }
                ServiceAdmissionRegistry.Lease? lease = null;
                if (policy.Service != null)
                {
                    var admission = registry.Acquire(policy.Service, Math.Min(policy.QueueTimeoutMs, Remaining()), cancellation);
                    queueMs += admission.QueueMs;
                    lease = admission.Lease;
                    if (lease == null)
                    {
                        return Finish(admission.Reason == "Cancelled" ? "Cancelled" : "TerminalFailure", Remaining() == 0 ? "DeadlineExceeded" : admission.Reason!);
                    }
                }
                try
                {
                    if (cancellation.IsCancellationRequested)
                    {
                        return Finish("Cancelled", "Cancelled");
                    }
                    if (Remaining() == 0)
                    {
                        return Finish("TerminalFailure", "DeadlineExceeded");
                    }
                    var attemptCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                    var context = new ExecutionContext(operationId, retryOwnerToken, ordinal, registry, Math.Min(policy.AttemptTimeoutMs, Remaining()), Remaining, attemptCancellation.Cancel);
                    long attemptStartedAtMs = clock.MonotonicMs;
                    attemptCancellation.CancelAfter(context.AttemptTimeoutMs);
                    attemptsStarted++;
                    try
                    {
                        context.AssertOwner();
                        finalAttempt = binding.InvokeOnce(context, attemptCancellation.Token);
                        context.AssertOwner();
                    }
                    catch (OperationCanceledException error)
                    {
                        // Throwing synchronously acknowledges local unwinding. The binding contract forbids abandoning work.
                        finalAttempt = new ExecutionAttemptOutcome(cancellation.IsCancellationRequested ? ExecutionDisposition.Cancelled : ExecutionDisposition.Unknown, error: error);
                    }
                    catch (Exception error)
                    {
                        finalAttempt = new ExecutionAttemptOutcome(ExecutionDisposition.TerminalFailure, error: error);
                    }
                    if (finalAttempt == null)
                    {
                        finalAttempt = new ExecutionAttemptOutcome(ExecutionDisposition.TerminalFailure, providerCode: "MissingOutcome");
                    }
                    diagnostics.Add(finalAttempt.DiagnosticCopy());
                    if (finalAttempt.CleanupComplete && (attemptCancellation.IsCancellationRequested || clock.MonotonicMs - attemptStartedAtMs >= context.AttemptTimeoutMs)
                        && finalAttempt.Disposition is ExecutionDisposition.Succeeded or ExecutionDisposition.Accepted or ExecutionDisposition.TransientFailure)
                    {
                        finalAttempt = new ExecutionAttemptOutcome(ExecutionDisposition.Unknown, finalAttempt.Acceptance, finalAttempt.Replay,
                            finalSignal: finalAttempt.FinalSignal, providerCode: "AttemptTimeout", status: finalAttempt.Status,
                            error: finalAttempt.Error ?? new TimeoutException("Execution attempt exceeded its deadline."));
                    }
                    if (!finalAttempt.CleanupComplete)
                    {
                        // Keep deadline/cancellation ownership alive until the actual native task terminates.
                        attemptCancellation.Cancel();
                        ExecutionAttemptOutcome.OnTermination(finalAttempt.PendingTermination!, attemptCancellation.Dispose);
                    }
                    else
                    {
                        attemptCancellation.Dispose();
                    }
                    summaries.Add(new ExecutionAttemptSummary(context.AttemptId, ordinal, finalAttempt.Disposition, finalAttempt.Acceptance, finalAttempt.Replay,
                        finalAttempt.ProviderCode, finalAttempt.Status, Math.Max(0, clock.MonotonicMs - attemptStartedAtMs), finalAttempt.CleanupComplete, finalAttempt.CancellationAcknowledged, finalAttempt.RetryAfterDiagnostic));
                    if (!finalAttempt.CleanupComplete)
                    {
                        if (lease != null)
                        {
                            lease.Quarantine(finalAttempt.PendingTermination!);
                        }
                        return Finish("Fatal", "CleanupUncertain", false);
                    }
                    if (cancellation.IsCancellationRequested || finalAttempt.Disposition == ExecutionDisposition.Cancelled)
                    {
                        return Finish("Cancelled", "Cancelled");
                    }
                    if (Remaining() == 0)
                    {
                        return Finish("TerminalFailure", "DeadlineExceeded");
                    }
                    if (finalAttempt.Disposition is ExecutionDisposition.Succeeded or ExecutionDisposition.Accepted)
                    {
                        return Finish(finalAttempt.Disposition.ToString(), finalAttempt.Disposition.ToString());
                    }
                    if (!finalAttempt.CanReplay || ordinal == policy.MaxAttempts)
                    {
                        return Finish(finalAttempt.Disposition.ToString(), ordinal == policy.MaxAttempts && finalAttempt.CanReplay ? "AttemptsExhausted" : finalAttempt.ProviderCode == "AttemptTimeout" ? "AttemptTimeout" : finalAttempt.Disposition.ToString());
                    }
                }
                finally
                {
                    lease?.Dispose();
                }
                // Prior lease is always released before backoff or a fresh tail admission.
                int delayCapMs = policy.DelayCap(ordinal);
                int retryDelayMs = policy.Jitter == "None" ? delayCapMs : random(delayCapMs + 1);
                if (retryDelayMs < 0 || retryDelayMs > delayCapMs)
                {
                    throw new InvalidOperationException("Execution random seam violated its bounds.");
                }
                double providerDelayMs = policy.RespectRetryAfter ? finalAttempt!.RetryAfter?.TotalMilliseconds ?? 0 : 0;
                if (providerDelayMs >= Remaining())
                {
                    return Finish("TerminalFailure", "DeadlineExceeded");
                }
                retryDelayMs = Math.Max(retryDelayMs, (int)Math.Ceiling(providerDelayMs));
                if (retryDelayMs >= Remaining())
                {
                    return Finish("TerminalFailure", "DeadlineExceeded");
                }
                long delayStartedAtMs = clock.MonotonicMs;
                try
                {
                    clock.Delay(retryDelayMs, cancellation);
                }
                catch (OperationCanceledException)
                {
                    return Finish("Cancelled", "Cancelled");
                }
                finally
                {
                    delayMs += Math.Max(0, clock.MonotonicMs - delayStartedAtMs);
                }
            }
            return Finish("TerminalFailure", "AttemptsExhausted");
        }
        finally
        {
            retryOwner.Value = null;
        }
    }
}
