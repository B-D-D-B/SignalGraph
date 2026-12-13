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

public sealed class NativeSdaTokenTests(ITestOutputHelper evidence)
{
    [Theory]
    [InlineData("Lazy")]
    [InlineData("Eager")]
    public async Task ExactTokenComposition(string mode)
    {
        var receipt = Path.Combine(Environment.GetEnvironmentVariable("CONDUCTOR_TEST_LOG_ROOT")!, "sda-composition", mode);
        Directory.CreateDirectory(receipt);
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.ArgumentList.Add(typeof(NativeSdaTokenTests).Assembly.Location);
        start.ArgumentList.Add("--native-sda-token-fixture"); start.ArgumentList.Add(mode);
        using var process = Process.Start(start)!;
        File.WriteAllText(Path.Combine(receipt, "command.json"), JsonSerializer.Serialize(new { Executable = "dotnet", Arguments = start.ArgumentList.ToArray(), PID = process.Id }));
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(deadline.Token); }
        catch { process.Kill(true); await process.WaitForExitAsync(); throw; }
        var stdout = await output; var stderr = await error;
        File.WriteAllText(Path.Combine(receipt, "stdout.json"), stdout); File.WriteAllText(Path.Combine(receipt, "stderr.txt"), stderr);
        File.WriteAllText(Path.Combine(receipt, "exit.json"), JsonSerializer.Serialize(new { Exit = process.ExitCode }));
        evidence.WriteLine(stdout); evidence.WriteLine(stderr);
        Assert.True(process.ExitCode == 0, stdout + stderr);
    }

    internal static async Task Probe(string mode)
    {
        Assert.Contains(mode, new[] { "Lazy", "Eager" });
        var run = Path.GetFullPath(Environment.GetEnvironmentVariable("CONDUCTOR_TEST_ARTIFACT_ROOT")!);
        foreach (var denied in new[] { Path.GetDirectoryName(run)!, run + "-sibling", Path.Combine(Path.GetDirectoryName(run)!, "run02") })
        {
            try
            {
                Environment.SetEnvironmentVariable("CONDUCTOR_TEST_ARTIFACT_ROOT", denied);
                Assert.Throws<InvalidOperationException>(() => new NativeRuntimeTests.NativeFixture());
            }
            finally { Environment.SetEnvironmentVariable("CONDUCTOR_TEST_ARTIFACT_ROOT", run); }
        }
        using var approved = new NativeRuntimeTests.NativeFixture();
        var owned = Path.Combine(run, "sda", mode, Guid.NewGuid().ToString("N"));
        var content = Path.Combine(owned, "content"); var meta = Path.Combine(owned, "meta");
        Directory.CreateDirectory(content); Directory.CreateDirectory(meta);
        var app = App(content, meta, mode); var appPath = Path.Combine(content, "composition.app.json");
        File.WriteAllText(appPath, app.ToJsonString());
        var selection = await new AppLoader().LoadAsync(new(appPath), default);
        var factory = new NativeRuntimeFactory();
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await factory.CreateAsync(selection, HostCredentials.Developer(), cancelled.Token));
        }
        Assert.DoesNotContain(AssemblyLoadContext.All, x => x.Name == "Conductor.Native");
        await using var runtime = await factory.CreateAsync(selection, HostCredentials.Developer(), default);
        var session = runtime.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Single(x => x.FieldType == typeof(object)).GetValue(runtime)!;
        var native = session.GetType().GetField("runtime", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
        var conductor = Property(native, "Conductor");
        var context = Assert.Single(AssemblyLoadContext.All, x => x.Name == "Conductor.Native");
        var catalog = new NativePackageCatalog(Path.Combine(AppContext.BaseDirectory, "native")); var selected = catalog.Select("Token_SDA");
        var registration = Call(conductor, "GetRegistration", "Token.SDA");
        Assert.Equal(mode == "Lazy" ? "Registered" : "Resolved", Property(registration, "State").ToString());
        Assert.Equal(mode == "Lazy" ? 0 : 1, Property(registration, "Attempts"));
        var before = context.Assemblies.Select(x => x.GetName().Name).ToArray();
        if (mode == "Lazy") Assert.DoesNotContain("SDAFusion.Adapters", before);
        var family = Call(conductor, "GetFamily", "Token"); var resolved = Call(family, "ResolveSlot", "SDA");
        Assert.False(Failed(resolved)); var instance = Property(resolved, "Result");
        Assert.Equal(selected.ClrType, instance.GetType().FullName);
        Assert.Same(context, AssemblyLoadContext.GetLoadContext(instance.GetType().Assembly));
        Assert.Equal(catalog.Verify(selected.Assembly), instance.GetType().Assembly.Location);
        Assert.Same(instance, Property(Call(family, "ResolveSlot", "SDA"), "Result")); Assert.Equal(1, Property(registration, "Attempts"));
        Assert.Same(family, Property(instance, "MappedAdapter"));
        var jacket = (IDictionary)Call(Property(instance, "Signal"), "GetJacketResult", true);
        Assert.Equal("Token", jacket["Kind"]); Assert.Equal("SDA", jacket["Slot"]);
        Assert.Equal("SDAFusion.Adapters.Token.SDA.SDA.Persistent.Generate", jacket["VirtualPath"]);
        Assert.Equal("SDA-config", ((IDictionary)jacket["Config"]!)["HostMarker"]);
        var signalType = Property(native, "BootstrapSignal").GetType();
        object Signal(string name) => signalType.GetMethod("Start", [typeof(string)])!.Invoke(null, [name])!;
        var conduction = Signal("SDAConduction");
        object Token(string path) => Call(conductor, "InvokeFamily", "Token", "SDA", "Get", conduction,
            new Hashtable { ["Path"] = path, ["Config"] = new Hashtable() }, Signal("FreshSDAItem"));
        foreach (var path in new[] { "SDA.EntityLevel.Agency", "[SDA.EntityLevel.Agency/]" })
        {
            var result = Token(path); Assert.Equal(signalType, result.GetType()); Assert.False(Failed(result)); Assert.Equal(1, Convert.ToInt32(Property(result, "Result")));
        }
        var weather = Token("SDA.WeatherVaults.SelectWeather"); Assert.False(Failed(weather), string.Join("\n", Messages(weather)));
        var chosen = (IDictionary)Property(weather, "Result"); Assert.Equal("nearest", chosen["Name"]);
        Assert.Equal("local-station", Assert.Single(((IEnumerable)chosen["stations"]!).Cast<object>()));
        var invalid = Token("SDA.HostUnknown.Value"); Assert.True(Failed(invalid));
        var callbacks = instance.GetType().GetFields(BindingFlags.NonPublic | BindingFlags.Instance).Select(f => f.GetValue(instance)).OfType<Delegate>().ToArray();
        Assert.Equal(new[] { "SdaCondenserInvocation", "SdaMappedInvocation" }, callbacks.Select(c => c.GetType().Name).Order().ToArray());
        foreach (var callback in callbacks) Assert.Same(instance.GetType().Assembly, callback.GetType().Assembly);
        var condenser = callbacks.Single(x => x.GetType().Name == "SdaCondenserInvocation");
        var defaultRows = new List<object>();
        foreach (var activity in new string?[] { null, "  ", "Invoke" })
        {
            var item = Signal("CallbackHydration"); Call(item, "SetJacketResult", "local-value");
            var result = condenser.DynamicInvoke("Hydration", activity, conduction, new Hashtable { ["Path"] = "%.@", ["HydrationPlan"] = "@" }, item)!;
            Assert.False(Failed(result)); Assert.Equal("local-value", Property(result, "Result"));
            var messages = Messages(result);
            Assert.Equal(string.IsNullOrWhiteSpace(activity), messages.Contains("Activity not specified, defaulted to 'Invoke'. Slot: Hydration"));
            defaultRows.Add(new { Activity = activity, Messages = messages });
        }
        var mapped = callbacks.Single(x => x.GetType().Name == "SdaMappedInvocation"); var metaItem = Signal("MetaItem");
        var writePlan = new Hashtable { ["Container"] = "Codes", ["Resource"] = "host-marker.json", ["Config"] = new Hashtable { ["Content"] = "{\"Marker\":true}" } };
        var written = mapped.DynamicInvoke("Storage.Meta", "Write", conduction, writePlan, metaItem)!;
        Assert.False(Failed(written)); var marker = Path.Combine(meta, "Codes", "host-marker.json");
        Assert.Equal(marker, Property(written, "Result")); Assert.True(File.Exists(marker)); Assert.False(File.Exists(Path.Combine(content, "Codes", "host-marker.json")));
        var read = mapped.DynamicInvoke("Storage.Meta", "Read", conduction, new Hashtable { ["Container"] = "Codes", ["Resource"] = "host-marker.json", ["Format"] = "Json" }, metaItem)!;
        Assert.False(Failed(read));
        using var savedMarker = JsonDocument.Parse(Assert.IsType<string>(Property(read, "Result")));
        Assert.True(savedMarker.RootElement.GetProperty("Marker").GetBoolean());
        File.Delete(marker); Assert.False(File.Exists(marker));
        Assert.Throws<TargetInvocationException>(() => mapped.DynamicInvoke("Malformed", "Read", conduction, writePlan, metaItem));
        var bridge = session.GetType().GetMethod("InvokeAdapter", BindingFlags.Instance | BindingFlags.NonPublic)!;
        foreach (var foreign in new object[] { new object(), new ForeignInvoker() })
        {
            var error = Assert.Throws<TargetInvocationException>(() => bridge.Invoke(session, [foreign, "SDA", "Get", conduction, new Hashtable(), metaItem]));
            Assert.IsType<NotSupportedException>(error.InnerException);
        }
        foreach (var shared in catalog.Shared.Values)
        {
            var assembly = context.LoadFromAssemblyName(new(shared.FullName)); Assert.Equal(catalog.Verify(shared), assembly.Location);
            Assert.Single(context.Assemblies, a => a.GetName().Name == shared.Name);
        }
        Assert.DoesNotContain(context.Assemblies, a => a.GetName().Name is "System.Drawing.Common" or "System.Private.Windows.GdiPlus");
        System.Console.WriteLine(JsonSerializer.Serialize(new { Succeeded = true, Mode = mode, Before = before, After = context.Assemblies.Select(a => new { a.FullName, a.Location }),
            JacketPath = jacket["VirtualPath"], Constructor = instance.GetType().FullName, EntityLevel = 1, Weather = chosen["Name"], DefaultRows = defaultRows, MetaRoot = meta, MetaMarkerRemoved = !File.Exists(marker), IdFromSeed = "Held: fresh ItemSignal unsupported" }));
    }

    [Fact]
    public async Task ActualConsoleRetainsTwoExistingSdaTrueRecords()
    {
        foreach (var row in new[] { (Phase: "EntityLevelAgency", Name: "EntityLevel.Agency", Key: "SDA_EntityLevelAgency"), (Phase: "AIContextValue", Name: "AIContext.Value", Key: "SDA_AIContextValue") })
        {
            using var fixture = new NativeRuntimeTests.NativeFixture();
            var app = App(fixture.ContentRoot, Path.Combine(Path.GetDirectoryName(fixture.ContentRoot)!, "meta"), "Lazy");
            var root = JsonNode.Parse(File.ReadAllText(Path.Combine(fixture.ContentRoot, "plans", "st-test.json")))![0]!;
            var steps = new JsonArray { new JsonObject { ["Name"] = "LoadRoot", ["Adapter"] = "Storage.LocalContent", ["Activity"] = "Read", ["Container"] = "plans", ["Resource"] = "st-test.json", ["Path"] = "STTest", ["Format"] = "Json", ["Key"] = "STTestPlan" } };
            foreach (var step in root["Phases"]!.AsArray().Single(x => x!["Name"]!.GetValue<string>() == "RunTest")!["Steps"]!.AsArray().Take(4)) steps.Add(step!.DeepClone());
            var loader = root["Phases"]!.AsArray().Single(x => x!["Name"]!.GetValue<string>() == "RunSDATokenTests")!;
            foreach (var step in loader["Steps"]!.AsArray().SkipLast(1)) steps.Add(step!.DeepClone());
            steps.Add(new JsonObject { ["Name"] = "InvokeExistingCase", ["Adapter"] = "Condenser.Plan", ["Activity"] = "InvokePhase", ["Path"] = "*.#.STTestAdaptersTokenSDAPlan.@.Phases." + row.Phase + ".Steps", ["ExitAfterAdapter"] = true, ["Config"] = new JsonObject { ["SkipRename"] = true } });
            var plan = app["Agents"]![0]!["Roles"]![0]!["Plan"]!; plan["Steps"] = steps;
            plan["ReturnKeys"] = new JsonArray(row.Key, "TestResults", "TestRecordEvents", "TestRunId");
            File.WriteAllText(fixture.AppPath, app.ToJsonString()); var result = await NativeRuntimeTests.RunConsole(fixture.AppPath);
            evidence.WriteLine(result.Output); Assert.True(result.Exit == 0, result.Error + result.Output);
            using var json = JsonDocument.Parse(result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)[0]);
            var exports = json.RootElement.GetProperty("ExportedResults").EnumerateArray().ToDictionary(x => x.GetProperty("Key").GetString()!, x => x.GetProperty("Result").Clone());
            var testValue = exports["TestResults"].GetProperty("SDA");
            foreach (var part in row.Name.Split('.')) testValue = testValue.GetProperty(part);
            Assert.True(testValue.GetBoolean());
            var eventRow = Assert.Single(exports["TestRecordEvents"].EnumerateObject()); var record = eventRow.Value;
            Assert.Equal("SDA", record.GetProperty("Group").GetString()); Assert.Equal(row.Name, record.GetProperty("Name").GetString()); Assert.True(record.GetProperty("Value").GetBoolean());
            Assert.Equal(exports["TestRunId"].GetString(), record.GetProperty("RunId").GetString()); Assert.Equal(eventRow.Name, record.GetProperty("EventId").GetString());
            var eventFile = Assert.Single(Directory.GetFiles(Path.Combine(fixture.ContentRoot, "results"), "test-record-events-*.json"));
            using var saved = JsonDocument.Parse(File.ReadAllText(eventFile));
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(exports["TestRecordEvents"].GetRawText()), JsonNode.Parse(saved.RootElement.GetRawText())));
        }
    }

    private static JsonNode App(string content, string meta, string mode)
    {
        var app = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Native", "sda-token.app.json")))!;
        var role = app["Agents"]![0]!["Roles"]![0]!; role["EnvironmentConfig"]!["AdapterLoading"]!["Mode"] = mode;
        role["Adapters"]![0]!["Routes"]![0]!["Address"] = content; role["Adapters"]![1]!["Routes"]![0]!["Address"] = meta;
        return app;
    }
    private sealed class ForeignInvoker { public object Invoke(string slot, string activity, object conduction, object plan, object item) => new(); }
    private static object Property(object target, string name) => target.GetType().GetProperty(name)!.GetValue(target)!;
    private static object Call(object target, string name, params object?[] args) => target.GetType().GetMethods().Single(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(target, args)!;
    private static bool Failed(object signal) => (bool)Call(signal, "Failure");
    private static string[] Messages(object signal) => ((IEnumerable)Property(signal, "Entries")).Cast<object>().Select(e => Property(e, "Message").ToString()!).ToArray();
}
