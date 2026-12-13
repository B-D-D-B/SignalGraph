using Azure.Core;

namespace SovereignTrust.Conductor.Hosting;

// These are host-owned seams, not an implementation of Foundation's callback contract.
public interface IApplicationRuntimeFactory
{
    bool IsAvailable { get; }
    ValueTask<IApplicationRuntime> CreateAsync(AppSelection selection, TokenCredential credential,
        CancellationToken cancellationToken);
}

public interface IApplicationRuntime : IAsyncDisposable
{
    Task<RuntimeResult> ExecuteAsync(CancellationToken cancellationToken);
}

public sealed record RuntimeResult(bool Succeeded, bool HasResult = false, object? Result = null,
    string? FailureCode = null);

public sealed record HostOutcome(string Status, bool HasResult = false, object? Result = null,
    string? ErrorCode = null, string? CleanupErrorCode = null, bool CancellationRequested = false);

public sealed class UnavailableRuntimeFactory : IApplicationRuntimeFactory
{
    public bool IsAvailable => false;
    public ValueTask<IApplicationRuntime> CreateAsync(AppSelection selection, TokenCredential credential,
        CancellationToken cancellationToken) => throw new HostException("NativeRuntimeUnavailable",
            "An accepted Foundation dependency and native composition handoff is not available.");
}

public sealed class ApplicationHost(IAppLoader loader, IApplicationRuntimeFactory runtimeFactory,
    Action<string, string, string>? diagnostic = null)
{
    private static string Safe(string? value, string fallback) => value is { Length: > 0 and <= 128 }
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.') ? value : fallback;
    private void Diagnose(string stage, string? code, Exception? error = null)
    {
        try { diagnostic?.Invoke(stage, Safe(code, "RuntimeFailed"), error is null ? "" : Safe(error.GetType().Name, "DiagnosticUnavailable")); }
        catch { }
    }
    public async Task<HostOutcome> RunAsync(AppRequest request, TokenCredential credential,
        CancellationToken cancellationToken)
    {
        IApplicationRuntime? runtime = null;
        HostOutcome outcome;
        var stage = "Load";
        try
        {
            var selection = await loader.LoadAsync(request, cancellationToken);
            stage = "Create";
            runtime = await runtimeFactory.CreateAsync(selection, credential, cancellationToken);
            stage = "Execute";
            var runtimeResult = await runtime.ExecuteAsync(cancellationToken);
            if (!runtimeResult.Succeeded) Diagnose(stage, runtimeResult.FailureCode ?? "RuntimeFailed");
            outcome = new(runtimeResult.Succeeded ? "Completed" : "Failed", runtimeResult.HasResult,
                runtimeResult.HasResult ? runtimeResult.Result : null, runtimeResult.Succeeded ? null : runtimeResult.FailureCode ?? "RuntimeFailed");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = new("Cancelled", ErrorCode: "CancellationRequested");
        }
        catch (HostException hostError)
        {
            Diagnose(stage, hostError.Code, hostError);
            outcome = new("Failed", ErrorCode: hostError.Code);
        }
        catch (Exception error)
        {
            Diagnose(stage, "RuntimeFailed", error);
            outcome = new("Failed", ErrorCode: "RuntimeFailed");
        }
        if (runtime is not null)
        {
            try
            {
                await runtime.DisposeAsync();
            }
            catch (Exception error)
            {
                Diagnose("Cleanup", "CleanupFailed", error);
                outcome = outcome with { CleanupErrorCode = "CleanupFailed" };
            }
        }
        return outcome with { CancellationRequested = cancellationToken.IsCancellationRequested };
    }
}
