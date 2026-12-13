using System.Diagnostics;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SovereignTrust.Conductor.ConsoleHost;
using SovereignTrust.Conductor.Hosting;
using SovereignTrust.Conductor.ServiceHost;
using Xunit;
using Xunit.Abstractions;
using SovereignTrust.Conductor.Packaging;

namespace Conductor.Tests;

public class NativeRuntimeTests(ITestOutputHelper evidence)
{
    [Fact]
    public async Task RealConsoleExecutesExistingTextFalseAndSharedRecorder()
    {
        using var fixture = new NativeFixture();
        var process = await RunConsole(fixture.AppPath);
        Assert.True(process.Exit == 0, process.Error + process.Output);
        using var output = JsonDocument.Parse(process.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)[0]);
        var exports = output.RootElement.GetProperty("ExportedResults").EnumerateArray()
            .ToDictionary(x => x.GetProperty("Key").GetString()!, x => x.GetProperty("Result").Clone());
        Assert.True(exports["G1_TextFalse_Exact"].GetBoolean());
        Assert.False(exports["G1_TextFalse_Result"].GetBoolean());
        Assert.Equal("false", exports["G1_TextFalse_Json"].GetString());
        Assert.True(exports["TestResults"].GetProperty("CoreValues").GetProperty("TextFalse").GetBoolean());
        var recorded = Assert.Single(exports["TestRecordEvents"].EnumerateObject()).Value;
        Assert.Equal("CoreValues", recorded.GetProperty("Group").GetString());
        Assert.Equal("TextFalse", recorded.GetProperty("Name").GetString());
        Assert.True(recorded.GetProperty("Value").GetBoolean());
        var eventFile = Assert.Single(Directory.GetFiles(Path.Combine(fixture.ContentRoot, "results"), "test-record-events-*.json"));
        using var events = JsonDocument.Parse(File.ReadAllText(eventFile));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(recorded.GetRawText()),
            JsonNode.Parse(Assert.Single(events.RootElement.EnumerateObject()).Value.GetRawText())));
        evidence.WriteLine("Real Console app: " + fixture.AppPath);
        evidence.WriteLine("Real record events: " + eventFile);
        evidence.WriteLine(process.Output);
    }

    [Fact]
    public async Task ExistingMissingSelectFailsAndRealSessionHonorsCancellationAndDisposal()
    {
        using var fixture = new NativeFixture("SelectMissing");
        var process = await RunConsole(fixture.AppPath);
        Assert.Equal(1, process.Exit);
        Assert.Contains("RuntimeFailed", process.Error);
        Assert.DoesNotContain("Completed", process.Output);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var outcome = await new ApplicationHost(new AppLoader(), new NativeRuntimeFactory())
            .RunAsync(new(fixture.AppPath), HostCredentials.Developer(), cancelled.Token);
        Assert.Equal("Cancelled", outcome.Status);
        Assert.Null(outcome.CleanupErrorCode);

        var selection = await new AppLoader().LoadAsync(new(fixture.AppPath), default);
        var runtime = await new NativeRuntimeFactory().CreateAsync(selection, HostCredentials.Developer(), default);
        await runtime.DisposeAsync();
        await runtime.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => runtime.ExecuteAsync(default));
    }

    [Fact]
    public Task ActualPublishedConductionSTMatchesExistingRecorder() =>
        new NativeCorpusTests(evidence).ExistingLocalPlans("Conduction", "ConductionST", "True", "CondenserAdapter", "Conduction.ST");

    [Fact]
    public async Task NativeCanonicalClosureIsPrivateAndServiceRegistersSameFactory()
    {
        using var fixture = new NativeFixture();
        var selection = await new AppLoader().LoadAsync(new(fixture.AppPath), default);
        await using var runtime = await new NativeRuntimeFactory().CreateAsync(selection, HostCredentials.Developer(), default);
        var context = Assert.Single(AssemblyLoadContext.All, x => x.Name == "Conductor.Native");
        var package = new NativePackageCatalog(Path.Combine(AppContext.BaseDirectory, "native"));
        foreach (var asset in package.Shared.Values)
        {
            context.LoadFromAssemblyName(new(asset.FullName));
            var assembly = Assert.Single(context.Assemblies, x => x.GetName().Name == asset.Name);
            Assert.Equal(asset.Sha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assembly.Location))));
            if (asset.Name != "Microsoft.Extensions.Logging.Abstractions")
                Assert.DoesNotContain(AssemblyLoadContext.Default.Assemblies, x => x.GetName().Name == asset.Name);
        }
        var logger = context.LoadFromAssemblyName(new("Microsoft.Extensions.Logging.Abstractions"));
        Assert.Equal(9, logger.GetName().Version!.Major);
        Assert.Equal("F8422575F5591B25A70F4D32A606C0997FE3B0D0348A814CE6E51547B5446DA6",
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(logger.Location))));
        Assert.Equal(10, typeof(Microsoft.Extensions.Logging.ILogger).Assembly.GetName().Version!.Major);
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder();
        ServiceApplication.AddServices(builder.Services, builder.Configuration, builder.Environment);
        using var provider = builder.Services.BuildServiceProvider();
        Assert.IsType<NativeRuntimeFactory>(provider.GetRequiredService<IApplicationRuntimeFactory>());
        Assert.False(provider.GetRequiredService<IApplicationAccess>().IsConfigured);
    }

    internal static async Task<(int Exit, string Output, string Error)> RunConsole(string app)
    {
        var published = Environment.GetEnvironmentVariable("CONDUCTOR_PUBLISHED_CONSOLE");
        if (string.IsNullOrWhiteSpace(published) || !Path.IsPathFullyQualified(published)
            || !File.Exists(published) || !File.Exists(Path.Combine(Path.GetDirectoryName(published)!, "native", "adapter-package.json")))
            throw new InvalidOperationException("Set CONDUCTOR_PUBLISHED_CONSOLE to the exact released fresh published Console DLL.");
        var start = new ProcessStartInfo("dotnet")
        { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.ArgumentList.Add(published);
        start.ArgumentList.Add(app);
        foreach (var argument in new[] { "--agent", "st-test", "--role", "STIntegrationTest", "--plan", "existing-core-values",
            "--content-root", Path.GetDirectoryName(app)! }) start.ArgumentList.Add(argument);
        var logRoot = Environment.GetEnvironmentVariable("CONDUCTOR_TEST_LOG_ROOT");
        if (string.IsNullOrWhiteSpace(logRoot) || !Path.IsPathFullyQualified(logRoot))
            throw new InvalidOperationException("Set CONDUCTOR_TEST_LOG_ROOT to the released owned command receipt directory.");
        var receipt = Path.Combine(logRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(receipt);
        File.WriteAllText(Path.Combine(receipt, "command.json"), JsonSerializer.Serialize(new
        {
            Executable = start.FileName, Arguments = start.ArgumentList.ToArray(), AppSha256 = Hash(app),
            ConsoleSha256 = Hash(published), PackageSha256 = Hash(Path.Combine(Path.GetDirectoryName(published)!, "native", "adapter-package.json"))
        }));
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { process.Kill(true); await process.WaitForExitAsync(); throw; }
        var stdout = await output; var stderr = await error;
        File.WriteAllText(Path.Combine(receipt, "stdout.txt"), stdout);
        File.WriteAllText(Path.Combine(receipt, "stderr.txt"), stderr);
        File.WriteAllText(Path.Combine(receipt, "exit.json"), JsonSerializer.Serialize(new { Exit = process.ExitCode }));
        return (process.ExitCode, stdout, stderr);

        static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    }

    internal sealed class NativeFixture : IDisposable
    {
        public string ContentRoot { get; }
        public string AppPath { get; }

        public NativeFixture(string phase = "TextFalse", string family = "CoreValues", string[]? returnKeys = null)
        {
            var repository = new DirectoryInfo(AppContext.BaseDirectory);
            while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "SovereignTrust.Conductor.sln")))
                repository = repository.Parent;
            if (repository is null && Environment.GetEnvironmentVariable("CONDUCTOR_TEST_REPOSITORY_ROOT") is string selectedRepository
                && Path.IsPathFullyQualified(selectedRepository)
                && File.Exists(Path.Combine(selectedRepository, "SovereignTrust.Conductor.sln")))
                repository = new DirectoryInfo(selectedRepository);
            if (repository is null) throw new InvalidOperationException("Conductor workspace unavailable.");
            var runRoot = Environment.GetEnvironmentVariable("CONDUCTOR_TEST_ARTIFACT_ROOT");
            if (string.IsNullOrWhiteSpace(runRoot) || !Path.IsPathFullyQualified(runRoot))
                throw new InvalidOperationException("Set CONDUCTOR_TEST_ARTIFACT_ROOT to the released owned run root.");
            runRoot = Path.GetFullPath(runRoot);
            var artifactRoot = Path.GetFullPath(Path.Combine(repository.FullName, "artifacts", "HOST-ADAPT-LAYOUT-20261123"));
            var compositionRoot = Path.GetFullPath(Path.Combine(repository.FullName, "artifacts",
                "HOST-NONSDA-20261123", "run01"));
            var sdaTokenRoot = Path.GetFullPath(Path.Combine(repository.FullName, "artifacts",
                "HOST-SDA-TOKEN-20261123", "run01"));
            var dynamicFabRoot = Path.GetFullPath(Path.Combine(repository.FullName, "artifacts",
                "CONDUCTOR-DYNAMIC-FAB-20261208", "run01"));
            var signalLoggingRoot = Path.GetFullPath(Path.Combine(repository.FullName, "artifacts",
                "CONDUCTOR-SIGNAL-LOGGING-20261208", "run01"));
            var mediaStartupRoot = Path.GetFullPath(Path.Combine(repository.FullName, "artifacts",
                "CONDUCTOR-DYNAMIC-FAB-20261208", "DF02", "run01"));
            if (!runRoot.StartsWith(artifactRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(runRoot, compositionRoot, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(runRoot, sdaTokenRoot, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(runRoot, dynamicFabRoot, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(runRoot, signalLoggingRoot, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(runRoot, mediaStartupRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Native test run root escapes the approved artifact root.");
            ContentRoot = Path.Combine(runRoot, "fixtures", Guid.NewGuid().ToString("N"), "content");
            var source = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Native", "content");
            foreach (var path in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(ContentRoot, Path.GetRelativePath(source, path));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(path, target, false);
            }
            var root = JsonNode.Parse(File.ReadAllText(Path.Combine(ContentRoot, "plans", "st-test.json")))![0]!;
            var run = root["Phases"]!.AsArray().Single(x => x!["Name"]!.GetValue<string>() == "RunTest")!;
            var steps = new JsonArray
            {
                new JsonObject { ["Name"] = "LoadRoot", ["Adapter"] = "Storage.LocalContent", ["Activity"] = "Read",
                    ["Container"] = "plans", ["Resource"] = "st-test.json", ["Path"] = "STTest", ["Format"] = "Json", ["Key"] = "STTestPlan" }
            };
            foreach (var step in run["Steps"]!.AsArray().Take(4)) steps.Add(step!.DeepClone());
            var loader = root["Phases"]!.AsArray().Single(x => x!["Name"]!.GetValue<string>() == "RunCoreValueTests")!;
            foreach (var step in loader["Steps"]!.AsArray().Take(6)) steps.Add(step!.DeepClone());
            var selectedKey = "STTestCoreValues";
            if (family is "CoreToken" or "MapTransport" or "Lifecycle")
            {
                var loaderName = family == "CoreToken" ? "RunCoreTokenTests" : family == "MapTransport" ? "RunMapTransportTests" : "RunPlanLifecycleTests";
                var selectedLoader = root["Phases"]!.AsArray().Single(x => x!["Name"]!.GetValue<string>() == loaderName)!;
                foreach (var step in selectedLoader["Steps"]!.AsArray().SkipLast(1)) steps.Add(step!.DeepClone());
                selectedKey = family == "CoreToken" ? "STTestAdaptersTokenCorePlan" : family == "MapTransport" ? "STTestMapTransportPlan" : "STTestPlanLifecycle";
            }
            else if (family != "CoreValues")
            {
                foreach (var owner in new[] { "Format", "Transform", "Plan", "Conduction", "Conduit", "Hydration", "Map", "Memory", "Merge", "Token", "Signal" })
                {
                    var resource = "st-test-adapters-condenser-" + owner.ToLowerInvariant() + ".json";
                    var document = JsonNode.Parse(File.ReadAllText(Path.Combine(ContentRoot, "plans", resource)))![0]!;
                    var key = "STTestAdaptersCondenser" + owner + "Plan";
                    steps.Add(new JsonObject { ["Name"] = "Load" + owner, ["Adapter"] = "Storage.LocalContent", ["Activity"] = "Read",
                        ["Container"] = "plans", ["Resource"] = resource, ["Path"] = document["Name"]!.DeepClone(), ["Format"] = "Json", ["Key"] = key });
                    if (owner == family)
                    {
                        selectedKey = key;
                        var selection = document["Phases"]!.AsArray().SingleOrDefault(x => x!["Name"]!.GetValue<string>() == "RunTests")?["Steps"]?.AsArray()
                            .FirstOrDefault(x => x!["Name"]!.GetValue<string>() == "SelectCondenserAdapter");
                        if (selection is not null) steps.Add(selection.DeepClone());
                    }
                }
            }
            // Isolated cases retain their actual suite prerequisites from unchanged source steps.
            if ((family == "Plan" && phase.StartsWith("C1", StringComparison.Ordinal))
                || (family == "Conduit" && phase == "ConduitProcess")
                || (family == "Transform" && phase == "TransformUnregisterSignalKeys"))
            {
                var selectedDocument = JsonNode.Parse(File.ReadAllText(Path.Combine(ContentRoot, "plans",
                    "st-test-adapters-condenser-" + family.ToLowerInvariant() + ".json")))![0]!;
                var prerequisite = family == "Plan" ? "C1RunTests" : family == "Conduit" ? "ConduitGraph" : "TransformRegisterSignal";
                if (family == "Plan")
                    steps.Add(selectedDocument["Phases"]!.AsArray().Single(x => x!["Name"]!.GetValue<string>() == prerequisite)!["Steps"]![0]!.DeepClone());
                else
                    steps.Add(new JsonObject { ["Name"] = "InvokeExistingPrerequisite", ["Adapter"] = "Condenser.Plan", ["Activity"] = "InvokePhase",
                        ["Path"] = "*.#." + selectedKey + ".@.Phases." + prerequisite + ".Steps", ["ExitAfterAdapter"] = true,
                        ["Config"] = new JsonObject { ["SkipRename"] = true } });
            }
            steps.Add(new JsonObject { ["Name"] = "InvokeExistingCase", ["Adapter"] = "Condenser.Plan", ["Activity"] = "InvokePhase",
                ["Path"] = "*.#." + selectedKey + ".@.Phases." + phase + ".Steps", ["ExitAfterAdapter"] = true,
                ["Config"] = new JsonObject { ["SkipRename"] = true } });
            var plan = new JsonObject { ["Name"] = "existing-core-values", ["Default"] = true,
                ["Steps"] = steps, ["ReturnKeys"] = returnKeys is not null ? new JsonArray(returnKeys.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray())
                    : phase == "TextFalse" && family == "CoreValues"
                        ? new JsonArray("G1_TextFalse_Result", "G1_TextFalse_Json", "G1_TextFalse_Exact", "TestResults", "TestRecordEvents") : new JsonArray() };
            var provenance = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
                "Fixtures", "Native", "local-bootstrap.app.json")))!;
            var localContent = provenance["Agents"]![0]!["Roles"]![0]!["Adapters"]!.AsArray()
                .Single(x => x!["Name"]!.GetValue<string>() == "LocalContent")!.DeepClone();
            localContent["Routes"]![0]!["Address"] = ContentRoot;
            var adapters = new JsonArray(localContent);
            if (family == "Conduction" && phase == "ConductionST")
                adapters.Add(provenance["Agents"]![0]!["Roles"]![0]!["Adapters"]!.AsArray()
                    .Single(x => x!["VirtualPath"]!.GetValue<string>().Contains(".Conduction.ST."))!.DeepClone());
            var role = new JsonObject { ["Name"] = "STIntegrationTest", ["IsHostRole"] = true, ["Default"] = true,
                ["EnvironmentConfig"] = new JsonObject { ["SupportParallelism"] = false }, ["Plan"] = plan,
                ["Adapters"] = adapters };
            var app = new JsonObject { ["SchemaVersion"] = 2,
                ["Agents"] = new JsonArray(new JsonObject { ["Name"] = "st-test", ["Roles"] = new JsonArray(role) }) };
            AppPath = Path.Combine(ContentRoot, "local-native.app.json");
            File.WriteAllText(AppPath, app.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }

        // Preserve stage results for the aggregate review; process/session ownership is tested above.
        public void Dispose() { }
    }
}
