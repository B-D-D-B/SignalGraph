using Azure.Core;
using SovereignTrust.Conductor.Hosting;

namespace Conductor.Tests;

// Controlled host test doubles. These do not execute ST, interpret plans or contact providers.
internal sealed class ControlledRuntime : IApplicationRuntimeFactory
{
    public bool IsAvailable { get; set; } = true;
    public int Creates;
    public int Executes;
    public int Disposes;
    public AppSelection? Selection;
    public TokenCredential? Credential;
    public bool ThrowCreate;
    public bool ThrowDispose;
    public Func<CancellationToken, Task<RuntimeResult>> Execute = _ => Task.FromResult(new RuntimeResult(true));
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource OperationDisposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ValueTask<IApplicationRuntime> CreateAsync(AppSelection selection, TokenCredential credential,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Creates);
        Selection = selection;
        Credential = credential;
        if (ThrowCreate) throw new InvalidOperationException("SECRET bootstrap failure");
        return ValueTask.FromResult<IApplicationRuntime>(new Session(this));
    }

    private sealed class Session(ControlledRuntime owner) : IApplicationRuntime
    {
        public async Task<RuntimeResult> ExecuteAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref owner.Executes);
            owner.Entered.TrySetResult();
            return await owner.Execute(cancellationToken);
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref owner.Disposes);
            if (owner.Executes > 0) owner.OperationDisposed.TrySetResult();
            if (owner.ThrowDispose) throw new InvalidOperationException("SECRET cleanup failure");
            return ValueTask.CompletedTask;
        }
    }
}

internal sealed class SpyLoader(IAppLoader? inner = null) : IAppLoader
{
    public int Loads;
    public Task<AppSelection> LoadAsync(AppRequest request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Loads);
        return (inner ?? new AppLoader()).LoadAsync(request, cancellationToken);
    }
    public Task<AppSelection> LoadForCompositionAsync(AppRequest request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Loads);
        return (inner ?? new AppLoader()).LoadForCompositionAsync(request, cancellationToken);
    }
}

internal sealed class Fixture : IDisposable
{
    public string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "Conductor-HostTests-" + Guid.NewGuid().ToString("N"));
    public string AppPath => Path.Combine(DirectoryPath, "app.json");
    public const string Json = """
        {"SchemaVersion":2,"Unknown":{"Keep":17},"Agents":[{"Name":"agent","Roles":[
        {"Name":"first","IsHostRole":true,"Default":true,"Plan":{"Name":"entry","Default":true,"Phases":[{"Name":"phase","Steps":[{"Adapter":"UNEXECUTED.Fixture"}]}]},"Adapters":[{"Keep":"opaque"}]},
        {"Name":"other","IsHostRole":true,"Plan":{"Name":"alternate","Default":true,"Phases":[]}}
        ]}]}
        """;

    public Fixture(string? json = null)
    {
        Directory.CreateDirectory(DirectoryPath);
        File.WriteAllText(AppPath, json ?? Json);
    }

    public void Dispose()
    {
        var canonical = Path.GetFullPath(DirectoryPath);
        var temp = Path.GetFullPath(Path.GetTempPath());
        if (!canonical.StartsWith(temp, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(canonical).StartsWith("Conductor-HostTests-", StringComparison.Ordinal))
            throw new InvalidOperationException("Unsafe fixture cleanup target");
        Directory.Delete(canonical, true);
    }
}
