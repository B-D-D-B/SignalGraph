using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using SovereignTrust.Conductor.Hosting;
using SovereignTrust.Conductor.Packaging;
using Xunit;
using Xunit.Abstractions;

namespace Conductor.Tests;

// Local constructor/unknown-activity checks only. No provider business activity is invoked.
public sealed class NativeProviderCompositionTests(ITestOutputHelper evidence)
{
    [Theory]
    [InlineData("Lazy")]
    [InlineData("Eager")]
    public async Task ExactNativeProviderComposition(string mode)
    {
        var root = Environment.GetEnvironmentVariable("CONDUCTOR_TEST_LOG_ROOT")
            ?? throw new InvalidOperationException("Released log root required.");
        var receipt = Path.Combine(root, "provider-composition", mode);
        Directory.CreateDirectory(receipt);
        var start = new ProcessStartInfo("dotnet")
        { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.ArgumentList.Add(typeof(NativeProviderCompositionTests).Assembly.Location);
        start.ArgumentList.Add("--native-provider-fixture"); start.ArgumentList.Add(mode);
        using var process = Process.Start(start)!;
        File.WriteAllText(Path.Combine(receipt, "command.json"), JsonSerializer.Serialize(new
        { Executable = "dotnet", Arguments = start.ArgumentList.ToArray(), PID = process.Id }));
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { process.Kill(true); await process.WaitForExitAsync(); throw; }
        var stdout = await output; var stderr = await error;
        File.WriteAllText(Path.Combine(receipt, "stdout.json"), stdout);
        File.WriteAllText(Path.Combine(receipt, "stderr.txt"), stderr);
        evidence.WriteLine(stdout); evidence.WriteLine(stderr);
        Assert.True(process.ExitCode == 0, stdout + stderr);
        using var result = JsonDocument.Parse(stdout);
        Assert.True(result.RootElement.GetProperty("Succeeded").GetBoolean());
    }

    internal static async Task Probe(string mode)
    {
        Assert.Contains(mode, new[] { "Lazy", "Eager" });
        var runRoot = Path.GetFullPath(Environment.GetEnvironmentVariable("CONDUCTOR_TEST_ARTIFACT_ROOT")!);
        var originalRoot = Environment.GetEnvironmentVariable("CONDUCTOR_TEST_ARTIFACT_ROOT");
        try
        {
            foreach (var denied in new[] { Path.GetDirectoryName(runRoot)!, runRoot + "-sibling",
                Path.Combine(Path.GetDirectoryName(runRoot)!, "run02") })
            {
                Environment.SetEnvironmentVariable("CONDUCTOR_TEST_ARTIFACT_ROOT", denied);
                var rejected = Assert.Throws<InvalidOperationException>(() => new NativeRuntimeTests.NativeFixture());
                Assert.Equal("Native test run root escapes the approved artifact root.", rejected.Message);
            }
        }
        finally { Environment.SetEnvironmentVariable("CONDUCTOR_TEST_ARTIFACT_ROOT", originalRoot); }
        using var allowed = new NativeRuntimeTests.NativeFixture();
        Assert.StartsWith(runRoot + Path.DirectorySeparatorChar, allowed.ContentRoot);
        var content = Path.Combine(runRoot, "composition", mode, "content");
        Directory.CreateDirectory(content); Directory.CreateDirectory(Path.Combine(content, "modules"));
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Native", "provider-composition.app.json"));
        var app = JsonNode.Parse(text)!;
        var role = app["Agents"]![0]!["Roles"]![0]!;
        role["EnvironmentConfig"]!["AdapterLoading"]!["Mode"] = mode;
        var adapters = role["Adapters"]!.AsArray();
        adapters[8]!["Routes"]![0]!["Address"] = content;
        adapters[8]!["Routes"]![1]!["Address"] = Path.Combine(content, "modules");
        adapters[9]!["Addresses"]![0] = content;
        adapters[9]!["Addresses"]![1] = Path.Combine(content, "modules");
        adapters.Add(JsonNode.Parse("""
            { "Name": "Data-Media", "VirtualPath": "SovereignTrust.Adapters.Data.AzureDataExplorer.Media.Persistent.Run",
              "IsMapped": true, "SchemaVersion": 2,
              "Routes": [{ "Key": "primary", "Address": "https://offline.kusto.windows.net", "ResourceKey": "database" }],
              "Resource": [{ "Key": "database", "Database": "offline" }] }
            """));
        var appPath = Path.Combine(content, "composition.app.json"); File.WriteAllText(appPath, app.ToJsonString());
        var selection = await new AppLoader().LoadAsync(new(appPath), default);
        var factory = new NativeRuntimeFactory();
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await factory.CreateAsync(selection, HostCredentials.Developer(), cancellation.Token));
        }
        Assert.DoesNotContain(AssemblyLoadContext.All, x => x.Name == "Conductor.Native");
        await using var runtime = await factory.CreateAsync(selection, HostCredentials.Developer(), default);
        var session = runtime.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single(x => x.FieldType == typeof(object)).GetValue(runtime)!;
        var native = session.GetType().GetField("runtime", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
        var conductor = Property(native, "Conductor");
        var context = Assert.Single(AssemblyLoadContext.All, x => x.Name == "Conductor.Native");
        var package = new NativePackageCatalog(Path.Combine(AppContext.BaseDirectory, "native"));
        var canonical = conductor.GetType().Assembly.GetType("SovereignTrust.Foundation.Wrappers.Adapters.IAdapterInvoker", true)!;
        var signalType = Property(native, "BootstrapSignal").GetType();
        object Signal(string name) => signalType.GetMethod("Start", [typeof(string)])!.Invoke(null, [name])!;
        var before = context.Assemblies.Select(a => a.GetName().Name).ToArray();
        var rows = new List<object>();
        foreach (var jacket in adapters)
        {
            var parts = jacket!["VirtualPath"]!.GetValue<string>().Split('.');
            var name = parts[2] + "_" + parts[3]; var slot = parts[2] + "." + parts[4];
            var selected = package.Select(name);
            var registration = Invoke(conductor, "GetRegistration", slot);
            Assert.Equal(mode == "Lazy" ? "Registered" : "Resolved", Property(registration, "State").ToString());
            Assert.Equal(mode == "Lazy" ? 0 : 1, Property(registration, "Attempts"));
            if (mode == "Lazy") Assert.DoesNotContain(selected.Assembly.Name, before);
            var resolution = Invoke(conductor, "Resolve", slot, null);
            Assert.False(Failed(resolution)); var instance = Property(resolution, "Result");
            Assert.Equal(selected.ClrType, instance.GetType().FullName);
            Assert.True(canonical.IsInstanceOfType(instance));
            Assert.Same(context, AssemblyLoadContext.GetLoadContext(instance.GetType().Assembly));
            Assert.Equal(package.Verify(selected.Assembly), instance.GetType().Assembly.Location);
            Assert.Same(instance, Property(Invoke(conductor, "Resolve", slot, null), "Result"));
            Assert.Equal(1, Property(registration, "Attempts"));
            var callbacks = instance.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                .Select(f => f.GetValue(instance)).OfType<Delegate>()
                .Where(d => d.GetType().Name.EndsWith("Invocation", StringComparison.Ordinal)).ToArray();
            var callbackNames = callbacks.Select(d => d.GetType().Name).Order().ToArray();
            var expected = parts[2] == "Storage" ? new[] { "MappedStorageInvocation" }
                : name == "Queue_AzureStorageQueue" ? new[] { "MappedTransportInvocation" }
                : name == "Intelligence_CodexCLI" ? new[] { "CondenserTransportInvocation" }
                : name is "Data_AzureSql" or "Data_AzureDataExplorer" or "Session_ST" ? Array.Empty<string>()
                : new[] { "CondenserTransportInvocation", "MappedTransportInvocation" };
            Assert.Equal(expected, callbackNames);
            foreach (var callback in callbacks)
            {
                Assert.Equal(package.Shared["SovereignTrust.Adapters.Shared"].FullName, callback.GetType().Assembly.FullName);
                Assert.Same(context, AssemblyLoadContext.GetLoadContext(callback.GetType().Assembly));
                Assert.Same(conductor, callback.Target);
                var signature = callback.GetType().GetMethod("Invoke")!;
                Assert.Equal(signalType, signature.ReturnType);
                Assert.Contains(signature.GetParameters()[0].Name, new[] { "adapter", "slot" });
            }
            if (name == "Data_AzureDataExplorer")
            {
                var instanceJacket = (IDictionary)Invoke(Property(instance, "Signal"), "GetJacketResult", true);
                Assert.Equal("Media", instanceJacket["Slot"]);
                Assert.Equal(parts[2], instanceJacket["Kind"]);
                Assert.Equal(parts[0] + "." + parts[1] + "." + parts[2] + "." + parts[3] + "." + parts[4] + ".Persistent.Run", instanceJacket["VirtualPath"]);
                var observation = Invoke(Property(conductor, "Fab"), "Observe", "Data", "Media", "AbsentAdx", Property(native, "BootstrapSignal"));
                Assert.False(Failed(observation));
            }
            object? observed = null;
            if (parts[2] is not "Conduction" and not "Session")
            {
                var plan = new Hashtable { ["Config"] = new Hashtable { ["VirtualPath"] = "/offline", ["Marker"] = true } };
                var result = Invoke(instance, "Invoke", parts[4], "HostCompositionUnknown", Signal("HostConduction"), plan, Signal("HostItem"));
                Assert.Equal(signalType, result.GetType());
                var failure = name is not "Queue_AzureStorageQueue" and not "Satellite_AzureApplicationInsights" and not "Intelligence_AzureFoundry";
                Assert.Equal(failure, Failed(result));
                var messages = ((IEnumerable)Property(result, "Entries")).Cast<object>()
                    .Select(e => new { Level = Property(e, "Level").ToString(), Message = Property(e, "Message").ToString() }).ToArray();
                var expectedMessage = name switch
                {
                    "Storage_AzureStorageAccount" => "Unsupported Azure Storage Account activity 'HostCompositionUnknown'.",
                    "Storage_AzureKeyVault" => "Unsupported Key Vault storage activity.",
                    "Intelligence_OpenAI" => "OpenAI activity failed.",
                    "Intelligence_CodexCLI" => "CodexCLI HostCompositionUnknown failed. Check adapter configuration, input and local execution prerequisites.",
                    "Data_AzureSql" => "AzureSql HostCompositionUnknown failed. Check adapter configuration and operation inputs.",
                    "Data_AzureDataExplorer" => "Unsupported Data AzureDataExplorer activity: HostCompositionUnknown",
                    _ => "Unsupported Activity: HostCompositionUnknown"
                };
                Assert.Contains(messages, m => m.Message == expectedMessage && m.Level == (failure ? "Critical" : "Warning"));
                if (!failure)
                {
                    Assert.Contains(messages, m => m.Level == "Information" && m.Message!.Contains("succeeded.", StringComparison.Ordinal));
                    Assert.Null(result.GetType().GetProperty("Result")!.GetValue(result));
                }
                observed = new { Failure = failure, Messages = messages };
            }
            rows.Add(new { Selection = name, Slot = slot, selected.ClrType, Callbacks = callbackNames, UnknownActivity = observed });
        }
        foreach (var shared in package.Shared.Values)
        {
            var assembly = context.LoadFromAssemblyName(new(shared.FullName));
            Assert.Equal(package.Verify(shared), assembly.Location);
            Assert.Single(context.Assemblies, a => a.GetName().Name == shared.Name);
            Assert.Same(context, AssemblyLoadContext.GetLoadContext(assembly));
        }
        Assert.Equal(9, context.LoadFromAssemblyName(new("Microsoft.Extensions.Logging.Abstractions")).GetName().Version!.Major);
        System.Console.WriteLine(JsonSerializer.Serialize(new { Succeeded = true, Mode = mode, AppPath = appPath,
            Rows = rows, Before = before, After = context.Assemblies.Select(a => new { a.FullName, a.Location }),
            Scope = "Local composition and provider-specific unknown activity only; no provider business invocation" }));
    }

    private static object Property(object target, string name) => target.GetType().GetProperty(name)!.GetValue(target)!;
    private static object Invoke(object target, string name, params object?[] args) => target.GetType().GetMethods()
        .Single(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(target, args)!;
    private static bool Failed(object signal) => (bool)signal.GetType().GetMethod("Failure")!.Invoke(signal, [])!;
}
