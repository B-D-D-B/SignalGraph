using Azure.Identity;
using SovereignTrust.Conductor.Hosting;
using Xunit;

namespace Conductor.Tests;

public class RuntimeTests
{
    [Theory]
    [InlineData("Load")]
    [InlineData("Create")]
    [InlineData("Execute")]
    [InlineData("Cleanup")]
    public async Task DiagnosticHookReportsOnlyBoundedStageCodeAndType(string stage)
    {
        using var fixture = new Fixture(stage == "Load" ? "{}" : null);
        var factory = new ControlledRuntime { ThrowCreate = stage == "Create", ThrowDispose = stage == "Cleanup" };
        if (stage == "Execute") factory.Execute = _ => throw new InvalidOperationException("SECRET exception body");
        var diagnostics = new List<string>();
        var result = await new ApplicationHost(new AppLoader(), factory,
            (observed, code, type) => diagnostics.Add(observed + "|" + code + "|" + type)).RunAsync(new(fixture.AppPath), HostCredentials.Developer(), default);
        Assert.StartsWith(stage + "|", Assert.Single(diagnostics));
        Assert.DoesNotContain("SECRET", diagnostics[0]); Assert.DoesNotContain('\n', diagnostics[0]);
        Assert.Equal(stage == "Cleanup" ? "Completed" : "Failed", result.Status);
        if (stage == "Cleanup") Assert.Equal("CleanupFailed", result.CleanupErrorCode);
    }

    [Fact]
    public async Task DiagnosticHookBoundsFailureCodesAndCannotAffectBusinessOutcome()
    {
        using var fixture = new Fixture();
        var factory = new ControlledRuntime { Execute = _ => Task.FromResult(new RuntimeResult(false, FailureCode: "SECRET\n" + new string('x', 300))) };
        var lines = new List<string>();
        var result = await new ApplicationHost(new AppLoader(), factory, (stage, code, type) =>
        { lines.Add(stage + "|" + code + "|" + type); throw new Exception(); }).RunAsync(new(fixture.AppPath), HostCredentials.Developer(), default);
        Assert.Equal("Execute|RuntimeFailed|", Assert.Single(lines));
        Assert.Equal("Failed", result.Status); Assert.Equal(1, factory.Disposes);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(0)]
    [InlineData("")]
    [InlineData(null)]
    public async Task ResultPresence_ExecutionOnce_CredentialAndSelectionPropagation(object? value)
    {
        using var fixture = new Fixture();
        var factory = new ControlledRuntime { Execute = _ => Task.FromResult(new RuntimeResult(true, true, value)) };
        var credential = HostCredentials.Developer();
        var result = await new ApplicationHost(new AppLoader(), factory).RunAsync(new(fixture.AppPath), credential, default);
        Assert.Equal("Completed", result.Status);
        Assert.True(result.HasResult);
        Assert.Equal(value, result.Result);
        Assert.Equal(1, factory.Creates);
        Assert.Equal(1, factory.Executes);
        Assert.Equal(1, factory.Disposes);
        Assert.Same(credential, factory.Credential);
        Assert.Equal("entry", factory.Selection!.PlanName);
    }

    [Fact]
    public async Task FailureAndCleanupFailureAreBothReported_WithoutExceptionSecrets()
    {
        using var fixture = new Fixture();
        var factory = new ControlledRuntime { ThrowDispose = true, Execute = _ => throw new Exception("SECRET execution") };
        var result = await new ApplicationHost(new AppLoader(), factory).RunAsync(new(fixture.AppPath), HostCredentials.Developer(), default);
        Assert.Equal("Failed", result.Status);
        Assert.Equal("RuntimeFailed", result.ErrorCode);
        Assert.Equal("CleanupFailed", result.CleanupErrorCode);
        Assert.DoesNotContain("SECRET", result.ToString());
        Assert.Equal(1, factory.Disposes);
    }

    [Fact]
    public async Task FailureResultAndAbsentResultAreNotSuccessOrPresent()
    {
        using var fixture = new Fixture();
        var factory = new ControlledRuntime { Execute = _ => Task.FromResult(new RuntimeResult(false)) };
        var result = await new ApplicationHost(new AppLoader(), factory).RunAsync(new(fixture.AppPath), HostCredentials.Developer(), default);
        Assert.Equal("Failed", result.Status);
        Assert.False(result.HasResult);
        Assert.Equal("RuntimeFailed", result.ErrorCode);
        Assert.Equal(1, factory.Disposes);
    }

    [Fact]
    public async Task CancellationIsForwardedAndOwnedSessionDisposed()
    {
        using var fixture = new Fixture();
        using var cancel = new CancellationTokenSource();
        var factory = new ControlledRuntime { Execute = async token => { await Task.Delay(Timeout.Infinite, token); return new(true); } };
        var run = new ApplicationHost(new AppLoader(), factory).RunAsync(new(fixture.AppPath), HostCredentials.Developer(), cancel.Token);
        await factory.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancel.Cancel();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Cancelled", result.Status);
        Assert.True(result.CancellationRequested);
        Assert.Equal(1, factory.Disposes);
    }

    [Fact]
    public async Task InvalidLoadPreventsCreation_AndProductionBindingCannotSucceed()
    {
        using var fixture = new Fixture("{}");
        var factory = new ControlledRuntime();
        var result = await new ApplicationHost(new AppLoader(), factory).RunAsync(new(fixture.AppPath), HostCredentials.Developer(), default);
        Assert.Equal("UnsupportedSchema", result.ErrorCode);
        Assert.Equal(0, factory.Creates);
        File.WriteAllText(fixture.AppPath, Fixture.Json);
        var unavailable = new UnavailableRuntimeFactory();
        Assert.False(unavailable.IsAvailable);
        result = await new ApplicationHost(new AppLoader(), unavailable).RunAsync(new(fixture.AppPath), HostCredentials.Developer(), default);
        Assert.Equal("NativeRuntimeUnavailable", result.ErrorCode);
        Assert.Equal("Failed", result.Status);
    }

    [Fact]
    public void CredentialConstructionSelectsDeveloperOrManagedIdentity_WithoutTokens()
    {
        Assert.IsType<ChainedTokenCredential>(HostCredentials.Developer());
        Assert.IsType<ManagedIdentityCredential>(HostCredentials.Service());
        Assert.IsType<ManagedIdentityCredential>(HostCredentials.Service(Guid.NewGuid().ToString()));
        Assert.Equal("InvalidManagedIdentityClientId", Assert.Throws<HostException>(() => HostCredentials.Service("invalid")).Code);
    }
}
