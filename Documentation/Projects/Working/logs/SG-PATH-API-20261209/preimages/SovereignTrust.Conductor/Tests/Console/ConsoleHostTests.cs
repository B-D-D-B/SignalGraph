using System.Diagnostics;
using SovereignTrust.Conductor.ConsoleHost;
using SovereignTrust.Conductor.Hosting;
using Xunit;

namespace Conductor.Tests;

public class ConsoleHostTests
{
    public static IEnumerable<object[]> InvalidArgs =>
    [
        new object[] { Array.Empty<string>() },
        new object[] { new[] { "app.json", "--unknown", "x" } },
        new object[] { new[] { "app.json", "--role" } },
        new object[] { new[] { "app.json", "--role", "a", "--role", "b" } }
    ];

    [Theory]
    [MemberData(nameof(InvalidArgs))]
    public async Task InvalidArgumentsNeverLoad(string[] args)
    {
        var loader = new SpyLoader();
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(2, await ConsoleApplication.RunAsync(args, new(loader, new ControlledRuntime()), HostCredentials.Developer(), output, error));
        Assert.Equal(0, loader.Loads);
        Assert.Equal("", output.ToString());
        Assert.Contains("Usage:", error.ToString());
    }

    [Fact]
    public async Task HelpNeverLoads_AndOverridesReachSameFlow()
    {
        using var fixture = new Fixture();
        var factory = new ControlledRuntime();
        var loader = new SpyLoader();
        var host = new ApplicationHost(loader, factory);
        Assert.Equal(0, await ConsoleApplication.RunAsync(["--help"], host, HostCredentials.Developer(), new StringWriter(), new StringWriter()));
        Assert.Equal(0, loader.Loads);
        Assert.Equal(0, await ConsoleApplication.RunAsync([fixture.AppPath, "--agent", "agent", "--role", "other", "--plan", "alternate"],
            host, HostCredentials.Developer(), new StringWriter(), new StringWriter()));
        Assert.Equal("other", factory.Selection!.RoleName);
        Assert.Equal("alternate", factory.Selection.PlanName);
        Assert.Equal(1, factory.Executes);
    }

    [Fact]
    public async Task ConsoleCancellationAndFailureNeverReportCompleted()
    {
        using var fixture = new Fixture();
        using var cancel = new CancellationTokenSource();
        var factory = new ControlledRuntime { Execute = async token => { await Task.Delay(Timeout.Infinite, token); return new(true); } };
        var output = new StringWriter();
        var error = new StringWriter();
        var run = ConsoleApplication.RunAsync([fixture.AppPath], new(new AppLoader(), factory), HostCredentials.Developer(), output, error, cancel.Token);
        await factory.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancel.Cancel();
        Assert.Equal(1, await run.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("", output.ToString());
        Assert.Contains("CancellationRequested", error.ToString());
        Assert.Equal(1, factory.Disposes);
    }

    [Fact]
    public async Task BoundedRealConsoleProcess_HelpUsageAndUnsupportedRuntimeOnly()
    {
        using var fixture = new Fixture();
        var result = await RunProcess("--help");
        Assert.Equal(0, result.Exit);
        Assert.Contains("Usage:", result.Output);
        result = await RunProcess("--bad");
        Assert.Equal(2, result.Exit);
        result = await RunProcess(fixture.AppPath);
        Assert.Equal(1, result.Exit);
        Assert.Contains("RuntimeFailed", result.Error);
        Assert.DoesNotContain("Completed", result.Output);
    }

    private static async Task<(int Exit, string Output, string Error)> RunProcess(params string[] args)
    {
        var assembly = typeof(ConsoleApplication).Assembly.Location;
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.ArgumentList.Add(assembly);
        foreach (var argument in args) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { process.Kill(true); await process.WaitForExitAsync(); throw; }
        return (process.ExitCode, await output, await error);
    }
}
