using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Azure.Core;
using SovereignTrust.Conductor.Hosting;
using SovereignTrust.Conductor.Packaging;
using Xunit;

namespace Conductor.Tests;

public sealed class NativeMediaStartupTests
{
    internal static async Task Diagnose(string appPath)
    {
        var selection = await new AppLoader().LoadAsync(new(appPath, "sdadev01", "SDAWorkItems", ContentRoot: ".."), default);
        var lazy = (Lazy<Type>)typeof(NativeRuntimeFactory).GetField("SessionType", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var context = AssemblyLoadContext.GetLoadContext(lazy.Value.Assembly)!;
        var signalType = context.LoadFromAssemblyName(new("SignalGraph")).GetType("SignalGraph.Signal", true)!;
        var logger = signalType.GetMethod("Start", [typeof(string)])!.Invoke(null, ["PrivateStartupDiagnostic"])!;
        signalType.GetProperty("Logger")!.SetValue(null, logger);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await using var runtime = await new NativeRuntimeFactory().CreateAsync(selection, HostCredentials.Developer(), cancellation.Token);
            System.Console.WriteLine("CompositionSucceeded");
            var result = await runtime.ExecuteAsync(cancellation.Token);
            System.Console.WriteLine("ExecutionSucceeded=" + result.Succeeded);
        }
        catch (Exception error) { System.Console.WriteLine("ExceptionType=" + error.GetType().Name); }
        finally
        {
            var values = new List<string>();
            void Strings(JsonElement value)
            {
                if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 3 } text) values.Add(text);
                else if (value.ValueKind == JsonValueKind.Object) foreach (var property in value.EnumerateObject()) Strings(property.Value);
                else if (value.ValueKind == JsonValueKind.Array) foreach (var child in value.EnumerateArray()) Strings(child);
            }
            Strings(selection.Application);
            foreach (var message in ((IEnumerable)Property(logger, "Entries")).Cast<object>()
                .Where(entry => Property(entry, "Level").ToString() is "Critical" or "Warning")
                .Select(entry => Property(entry, "Message").ToString()!).Distinct())
            {
                var safe = message;
                foreach (var value in values.OrderByDescending(value => value.Length)) safe = safe.Replace(value, "<config>", StringComparison.OrdinalIgnoreCase);
                safe = System.Text.RegularExpressions.Regex.Replace(safe, @"https?://\S+|Bearer\s+\S+", "<redacted>", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                System.Console.WriteLine("Diagnostic=" + safe);
            }
            signalType.GetProperty("Logger")!.SetValue(null, null);
        }
    }

    [Theory]
    [InlineData("Lazy")]
    [InlineData("Eager")]
    public async Task RealMediaContentAndRepeatContracts(string mode)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.ArgumentList.Add(typeof(NativeMediaStartupTests).Assembly.Location);
        start.ArgumentList.Add("--native-media-startup"); start.ArgumentList.Add(mode);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { process.Kill(true); await process.WaitForExitAsync(); throw; }
        var stdout = await output; var stderr = await error;
        var logs = Path.Combine(Environment.GetEnvironmentVariable("CONDUCTOR_TEST_LOG_ROOT")!, "media-startup", mode);
        Directory.CreateDirectory(logs); File.WriteAllText(Path.Combine(logs, "stdout.json"), stdout); File.WriteAllText(Path.Combine(logs, "stderr.txt"), stderr);
        Assert.True(process.ExitCode == 0, stdout + stderr);
    }

    internal static async Task Probe(string mode)
    {
        var root = Path.Combine(Environment.GetEnvironmentVariable("CONDUCTOR_TEST_ARTIFACT_ROOT")!, "media-fixtures", Guid.NewGuid().ToString("N"));
        var content = Path.Combine(root, "explicit"); var fallback = Path.Combine(root, "fallback");
        Directory.CreateDirectory(content); Directory.CreateDirectory(fallback);
        Environment.SetEnvironmentVariable("DF02ContentRoot", content);
        var trusted = D("InspectMaxInputBytes", 8388608, "InspectMaxDecodedPixels", 4194304, "InspectMaxSamples", 64, "InspectTimeoutMilliseconds", 5000);
        object Jacket(string name, string path, params object[] pairs)
        {
            var jacket = D("Name", name, "VirtualPath", path, "IsMapped", true);
            for (var i = 0; i < pairs.Length; i += 2) jacket[pairs[i]] = pairs[i + 1];
            return jacket;
        }
        var adapters = new[] {
            Jacket("ExplicitContent", "SovereignTrust.Adapters.Storage.EmbeddedFileSystem.Content.Persistent.Read", "Addresses", new[] { "[System.DF02ContentRoot/]" }),
            Jacket("Media", "SDAFusion.Adapters.Utility.Media.Media.Persistent.Generate", "Config", trusted),
            Jacket("Queue", "SovereignTrust.Adapters.Queue.AzureStorageQueue.Offline.Persistent.Run", "SchemaVersion", 2,
                "Routes", new[] { D("Key", "primary", "Address", "https://offline.queue.core.windows.net", "ResourceKey", "queue") },
                "Resource", new[] { D("Key", "queue", "QueuePath", "offline/messages") })
        };
        async Task<IApplicationRuntime> Runtime(object[] selected, string name, TokenCredential? credential = null, CancellationToken cancellation = default)
        {
            var app = D("SchemaVersion", 2, "Agents", new[] { D("Name", "test", "Roles", new[] {
                D("Name", "test", "Default", true, "IsHostRole", true,
                    "EnvironmentConfig", D("AdapterLoading", D("Mode", mode)),
                    "Adapters", selected, "Plan", D("Name", "test", "Default", true, "Steps", Array.Empty<object>())) }) });
            var path = Path.Combine(root, name + ".json"); File.WriteAllText(path, JsonSerializer.Serialize(app));
            var selection = await new AppLoader().LoadAsync(new(path, ContentRoot: fallback), default);
            return await new NativeRuntimeFactory().CreateAsync(selection, credential ?? HostCredentials.Developer(), cancellation);
        }
        await using var runtime = await Runtime(adapters, "explicit");
        object Session(IApplicationRuntime value) => value.GetType().GetFields(BindingFlags.NonPublic | BindingFlags.Instance).Single(field => field.FieldType == typeof(object)).GetValue(value)!;
        object NativeEnvironment(IApplicationRuntime value) => Session(value).GetType().GetField("runtime", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(Session(value))!;
        var native = NativeEnvironment(runtime); var conductor = Property(native, "Conductor");
        var context = Assert.Single(AssemblyLoadContext.All, value => value.Name == "Conductor.Native");
        var catalog = new NativePackageCatalog(Path.Combine(AppContext.BaseDirectory, "native"));
        var mediaExport = catalog.Select("Utility_Media"); var tokenExport = catalog.Select("Token_SDA");
        Assert.Equal(tokenExport.Assembly, mediaExport.Assembly); Assert.Equal(tokenExport.DepsJsonRelativePath, mediaExport.DepsJsonRelativePath);
        var registration = Call(conductor, "GetRegistration", "Utility.Media");
        Assert.Equal(mode == "Lazy" ? "Registered" : "Resolved", Property(registration, "State").ToString());
        if (mode == "Lazy") Assert.DoesNotContain(context.Assemblies, assembly => assembly.GetName().Name == "SDAFusion.Adapters");
        var mediaResult = Call(conductor, "Resolve", "Utility.Media", null); Assert.False(Failed(mediaResult));
        var media = Property(mediaResult, "Result"); Assert.Equal(mediaExport.ClrType, media.GetType().FullName);
        Assert.Equal(catalog.Verify(mediaExport.Assembly), media.GetType().Assembly.Location);
        Assert.Same(context, AssemblyLoadContext.GetLoadContext(media.GetType().Assembly));
        Assert.Same(media, Property(Call(conductor, "Resolve", "Utility.Media", null), "Result")); Assert.Equal(1, Property(registration, "Attempts"));
        Assert.False(Failed(Call(Property(conductor, "Fab"), "Observe", "Utility", "Media", "MissingMedia", Property(native, "BootstrapSignal"))));
        var contentInstance = Property(Call(conductor, "Resolve", "Storage.Content", null), "Result");
        var contentJacket = (IDictionary)Call(Property(contentInstance, "Signal"), "GetJacketResult", true);
        Assert.Equal(content, Assert.Single(((IEnumerable)contentJacket["Addresses"]!).Cast<object>()));
        var operations = Property(media, "Operations");
        Assert.Null(operations.GetType().GetField("ownership", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(operations));
        var executable = (string)operations.GetType().GetField("executable", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(operations)!;
        Assert.True(Path.IsPathFullyQualified(executable) && File.Exists(executable));
        var signalType = Property(native, "BootstrapSignal").GetType();
        object Signal(string name) => signalType.GetMethod("Start", [typeof(string)])!.Invoke(null, [name])!;
        var conduction = Property(native, "ConductionSignal"); var item = Signal("MediaImage"); Call(item, "CreateGraph");
        var image = Path.Combine(root, "red.png");
        var generated = Call(conductor, "InvokeFamily", "Condenser", "Process", "Run", conduction,
            D("Config", D("Executable", executable, "Arguments", new[] { "-size", "2x2", "xc:red", image },
                "TimeoutMilliseconds", 5000, "MaximumOutputBytes", 1048576, "MaximumErrorBytes", 65536)), item);
        Assert.False(Failed(generated));
        var inspected = Call(media, "Invoke", "Media", "Inspect", conduction, D("Config", D("InputFullPath", image, "DecodePixels", true)), item);
        Assert.False(Failed(inspected), Messages(inspected)); Assert.Equal(2, ((IDictionary)Property(inspected, "Result"))["Width"]);
        string[] OwnedState() => Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .Select(path => Directory.Exists(path) ? "D:" + Path.GetRelativePath(root, path)
                : "F:" + Path.GetRelativePath(root, path) + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))))
            .OrderBy(value => value, StringComparer.Ordinal).ToArray();
        var beforeOwnershipFailure = OwnedState();
        var ownershipFailure = Call(media, "Invoke", "Media", "FinalizeGeneratedImage", conduction,
            D("Config", new { Producer = "OpenAI", RunId = "DF02-NoOwnership" }), item);
        Assert.True(Failed(ownershipFailure)); Assert.False((bool)Call(ownershipFailure, "HasResult"));
        Assert.Contains("Image finalization failed: Trusted Media ownership context is required.", Messages(ownershipFailure));
        Assert.Equal(beforeOwnershipFailure, OwnedState());
        var queueResult = Call(conductor, "Resolve", "Queue.Offline", null); Assert.False(Failed(queueResult));
        var queue = Property(queueResult, "Result");
        var restPlan = (IDictionary)queue.GetType().GetMethod("RestPlan", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(queue, [D(), null, "", null])!;
        Assert.Equal("https://offline.queue.core.windows.net/offline/messages", ((IDictionary)restPlan["Config"]!)["Uri"]);
        await RepeatChecks(conductor, conduction, Signal);
        RestXmlChecks(conductor);
        await CredentialChecks((name, credential, token) => Runtime(Array.Empty<object>(), name, credential, token));
        await using var defaultRuntime = await Runtime(Array.Empty<object>(), "fallback");
        var defaultConductor = Property(NativeEnvironment(defaultRuntime), "Conductor");
        var defaultContent = Property(Call(defaultConductor, "Resolve", "Storage.Content", null), "Result");
        var fallbackJacket = (IDictionary)Call(Property(defaultContent, "Signal"), "GetJacketResult", true);
        Assert.Equal(fallback, Assert.Single(((IEnumerable)fallbackJacket["Addresses"]!).Cast<object>()));
        await Assert.ThrowsAnyAsync<Exception>(async () => await Runtime([adapters[0], adapters[0]], "duplicate"));
        System.Console.WriteLine(JsonSerializer.Serialize(new { Succeeded = true, Mode = mode, Media = media.GetType().FullName,
            PhysicalOwner = mediaExport.Assembly.RelativePath, ExplicitContent = true, DefaultContent = true, Repeat = "count/delay/cancel/failure/source metadata", RealInspect = true }));
    }

    private static void RestXmlChecks(object conductor)
    {
        var rest = Property(Call(Call(conductor, "GetFamily", "Condenser"), "ResolveSlot", "RestCondenser"), "Result");
        var parser = rest.GetType().GetMethod("ParseResponse", BindingFlags.NonPublic | BindingFlags.Static)!;
        var ordinary = System.Text.Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?><QueueMessagesList />");
        foreach (var bytes in new[] { ordinary, new byte[] { 239, 187, 191 }.Concat(ordinary).ToArray() })
        {
            var document = Assert.IsType<System.Xml.XmlDocument>(parser.Invoke(null, [bytes, "application/xml; charset=utf-8"]));
            Assert.Equal("QueueMessagesList", document.DocumentElement!.Name);
        }
        Assert.IsType<System.Xml.XmlException>(Assert.Throws<TargetInvocationException>(() =>
            parser.Invoke(null, [System.Text.Encoding.UTF8.GetBytes("invalid"), "application/xml"])).InnerException);
        Assert.Equal("", parser.Invoke(null, [Array.Empty<byte>(), "application/xml"]));
        Assert.Equal("raw", parser.Invoke(null, [System.Text.Encoding.UTF8.GetBytes("raw"), "text/plain"]));
        Assert.Equal(false, parser.Invoke(null, [System.Text.Encoding.UTF8.GetBytes("false"), "application/json"]));
    }

    private sealed class RecordingCredential : TokenCredential
    {
        internal readonly List<(string[] Scopes, CancellationToken Token)> Requests = [];
        internal string Mode = "Success";
        internal Action? Acquired;
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Requests.Add((requestContext.Scopes, cancellationToken)); Acquired?.Invoke();
            if (Mode == "Throw") throw new InvalidOperationException("UNEXPORTED-CREDENTIAL-SECRET");
            return new AccessToken(Mode == "Empty" ? "" : "CONTROLLED-BEARER", DateTimeOffset.UtcNow.AddMinutes(5));
        }
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    private static async Task CredentialChecks(Func<string, TokenCredential, CancellationToken, Task<IApplicationRuntime>> create)
    {
        object Native(IApplicationRuntime runtime)
        {
            var session = runtime.GetType().GetFields(BindingFlags.NonPublic | BindingFlags.Instance).Single(field => field.FieldType == typeof(object)).GetValue(runtime)!;
            return session.GetType().GetField("runtime", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(session)!;
        }
        object Bearer(IApplicationRuntime runtime, string resource, bool clear = false)
        {
            var native = Native(runtime); var conductor = Property(native, "Conductor");
            var rest = Property(Call(Call(conductor, "GetFamily", "Condenser"), "ResolveSlot", "RestCondenser"), "Result");
            return Call(rest, "ResolveBearerToken", Property(native, "ConductionSignal"), D("Config", D("Host", resource)), clear);
        }
        var credential = new RecordingCredential();
        using var lifetime = new CancellationTokenSource();
        await using var first = await create("auth-first", credential, lifetime.Token);
        Assert.Empty(credential.Requests);
        var token = Bearer(first, "https://storage.azure.com/"); Assert.False(Failed(token));
        Assert.Equal("CONTROLLED-BEARER", Property(token, "Result"));
        var request = Assert.Single(credential.Requests);
        Assert.Equal(new[] { "https://storage.azure.com/.default" }, request.Scopes); Assert.Equal(lifetime.Token, request.Token);
        Assert.False(Failed(Bearer(first, "https://storage.azure.com/"))); Assert.Single(credential.Requests);
        Assert.False(Failed(Bearer(first, "https://storage.azure.com/", true))); Assert.Equal(2, credential.Requests.Count);
        await using (var second = await create("auth-second", credential, default))
        { Assert.False(Failed(Bearer(second, "https://storage.azure.com/"))); Assert.Equal(3, credential.Requests.Count); }
        foreach (var mode in new[] { "Empty", "Throw", "Invalid" })
        {
            var rejected = new RecordingCredential { Mode = mode };
            await using var runtime = await create("auth-" + mode, rejected, default);
            var failed = Bearer(runtime, mode == "Invalid" ? "http://invalid.example/" : "https://storage.azure.com/");
            Assert.True(Failed(failed)); Assert.False((bool)Call(failed, "HasResult"));
            Assert.DoesNotContain("UNEXPORTED-CREDENTIAL-SECRET", Messages(failed));
            Assert.DoesNotContain("CONTROLLED-BEARER", Messages(failed));
            Assert.Equal(mode == "Invalid" ? 0 : 1, rejected.Requests.Count);
        }
        using var cancellation = new CancellationTokenSource();
        var cancelled = new RecordingCredential { Acquired = cancellation.Cancel };
        await using var cancelledRuntime = await create("auth-cancel", cancelled, cancellation.Token);
        var cancelledResult = Bearer(cancelledRuntime, "https://storage.azure.com/");
        Assert.True(Failed(cancelledResult)); Assert.False((bool)Call(cancelledResult, "HasResult"));
        Assert.Single(cancelled.Requests);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledRuntime.ExecuteAsync(default));
    }

    private static async Task RepeatChecks(object conductor, object conduction, Func<string, object> signal)
    {
        var phaseType = conductor.GetType().Assembly.GetType("SovereignTrust.Foundation.Classes.Adapters.Condenser.PlanCondenser", true)!;
        var condenser = Activator.CreateInstance(phaseType, conductor)!;
        var lifecycle = conductor.GetType().GetProperty("SerialLifecycle")!;
        var original = lifecycle.GetValue(conductor);
        var cancellationProperty = conductor.GetType().GetProperty("ExecutionCancellation")!;
        object Item() { var item = signal("RepeatItem"); Call(item, "CreateGraph"); Call(item, "SetJacketResult", "false"); return item; }
        object Run(object phase) => Call(condenser, "InvokePhase", conduction, phase, Item(), null);
        var begun = 0; var ended = 0; var steps = 0; Action? onEnd = null;
        lifecycle.SetValue(conductor, (Func<string, object, object?>)((action, _) => { if (action == "StepBegin") steps++; if (action == "PhaseIterationBegin") begun++; if (action == "PhaseIterationEnd") { ended++; onEnd?.Invoke(); } return null; }));
        try
        {
            foreach (var count in new[] { 0, 1, 2 })
            {
                begun = ended = 0;
                Assert.False(Failed(Run(D("Name", "Finite", "Steps", Array.Empty<object>(), "RepeatCount", count))));
                Assert.Equal(count + 1, begun); Assert.Equal(begun, ended);
            }
            begun = ended = 0; Assert.False(Failed(Run(D("Name", "Default", "Steps", Array.Empty<object>())))); Assert.Equal(1, ended);
            begun = ended = steps = 0;
            var realSteps = D("Name", "FalseIterations", "RepeatCount", 2, "Steps",
                new[] { D("Name", "False", "Adapter", "Condenser.Format", "Activity", "Json", "Key", "FalseResult") });
            var repeated = Call(condenser, "InvokePhase", conduction, realSteps, Item(), new[] { "FalseResult" });
            Assert.False(Failed(repeated), Messages(repeated)); Assert.Equal(3, steps); Assert.Equal(3, ended);
            var exports = (IEnumerable)((IDictionary)Property(repeated, "Result"))["ExportedResults"]!;
            var exported = (IDictionary)Assert.Single(exports.Cast<object>());
            Assert.Equal(true, exported["HasResult"]); Assert.Equal(false, exported["Result"]);
            foreach (var invalid in new object[] { -2, "2", true })
            {
                begun = ended = 0; Assert.True(Failed(Run(D("Name", "Invalid", "Steps", Array.Empty<object>(), "RepeatCount", invalid)))); Assert.Equal(0, begun);
            }
            begun = ended = 0;
            Assert.True(Failed(Run(D("Name", "Failure", "RepeatCount", 2, "Steps", new[] { D("Name", "Fail", "Adapter", "Condenser.Absent", "Activity", "Invoke") }))));
            Assert.Equal(1, begun); Assert.Equal(0, ended);
            using (var cancellation = new CancellationTokenSource())
            {
                begun = ended = 0; cancellationProperty.SetValue(conductor, cancellation.Token); onEnd = () => { if (ended == 3) cancellation.Cancel(); };
                Assert.True(Failed(Run(D("Name", "Infinite", "Steps", Array.Empty<object>(), "RepeatCount", -1)))); Assert.Equal(3, begun);
            }
            using (var cancellation = new CancellationTokenSource())
            using (var iteration = new ManualResetEventSlim())
            {
                begun = ended = 0; cancellationProperty.SetValue(conductor, cancellation.Token); onEnd = iteration.Set;
                var pending = Task.Run(() => Run(D("Name", "Delay", "Steps", Array.Empty<object>(), "RepeatCount", -1, "RepeatDelayMS", 30000)));
                Assert.True(iteration.Wait(TimeSpan.FromSeconds(2))); cancellation.Cancel();
                Assert.True(Failed(await pending.WaitAsync(TimeSpan.FromSeconds(2)))); Assert.Equal(1, begun);
            }
            cancellationProperty.SetValue(conductor, default(CancellationToken)); onEnd = null; begun = ended = 0;
            var item = Item(); var graph = Property(item, "Pointer");
            Call(graph, "RegisterResultAsSignal", "RepeatSource", D("Name", "Source", "RepeatCount", 2, "RepeatDelayMS", 0, "Steps", Array.Empty<object>()));
            var selected = Call(condenser, "Invoke", "Plan", "InvokePhase", conduction, D("Name", "Selected", "Path", "*.#.RepeatSource.@.Steps"), item);
            Assert.False(Failed(selected), Messages(selected)); Assert.Equal(3, ended);
            begun = ended = 0;
            var overridden = Call(condenser, "Invoke", "Plan", "InvokePhase", conduction,
                D("Name", "SelectedOverride", "Path", "*.#.RepeatSource.@.Steps", "RepeatCount", 0), item);
            Assert.False(Failed(overridden)); Assert.Equal(1, ended);
        }
        finally { cancellationProperty.SetValue(conductor, default(CancellationToken)); lifecycle.SetValue(conductor, original); }
    }

    private static Hashtable D(params object[] pairs) { var value = new Hashtable(); for (var i = 0; i < pairs.Length; i += 2) value[pairs[i]] = pairs[i + 1]; return value; }
    private static object Property(object target, string name) => target.GetType().GetProperty(name)!.GetValue(target)!;
    private static object Call(object target, string name, params object?[] args) => target.GetType().GetMethods().Single(method => method.Name == name && method.GetParameters().Length == args.Length).Invoke(target, args)!;
    private static bool Failed(object value) => (bool)Call(value, "Failure");
    private static string Messages(object value) => string.Join("; ", ((IEnumerable)Property(value, "Entries")).Cast<object>().Select(entry => Property(entry, "Message")));
}
