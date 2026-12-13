using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using SovereignTrust.Conductor.Hosting;
using Xunit;
using Xunit.Abstractions;

namespace Conductor.Tests;

public class NativeCorpusTests(ITestOutputHelper evidence)
{
    private static string Input(string relative) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Native", "content", relative);
    private static JsonNode Document(string relative) => JsonNode.Parse(File.ReadAllText(Input(relative)))![0]!;
    private static JsonNode Phase(string family, string phase)
        => Document("plans/st-test-adapters-condenser-" + family.ToLowerInvariant() + ".json")["Phases"]!.AsArray()
            .Single(x => x!["Name"]!.GetValue<string>() == phase)!;

    public static IEnumerable<object[]> Cases()
    {
        var coreFailures = new[] { "SelectMissing", "InjectCollision", "InvalidJson", "InvalidXml", "TransformMissingBase", "TransformMissingOverlay", "MergeMissingBase", "MergeMissingOverlay" };
        foreach (var phase in Document("plans/st-test-core-values.json")["Phases"]!.AsArray())
        {
            var name = phase!["Name"]!.GetValue<string>();
            yield return ["CoreValues", name, coreFailures.Contains(name) ? "Failure" : name is "TextFalseWrong" or "CloneArrayWrong" ? "False" : "True", "CoreValues", Record(phase)?["TestName"]?.GetValue<string>() ?? name];
        }
        var spec = Document("specs/st-test-adapters-condenser-cases.json");
        foreach (var selected in spec["SharedCoverage"]!["Cases"]!.AsArray())
        {
            var route = selected!["Route"];
            if (route?["Phase"] is null || string.IsNullOrEmpty(route["Phase"]!.GetValue<string>())) continue;
            yield return [route["Owner"]!.GetValue<string>(), route["Phase"]!.GetValue<string>(),
                selected["Accounting"]!.GetValue<string>() == "P" ? "True" : selected["FailureKind"]?.GetValue<string>() == "FalseAssertion" ? "False" : "Failure",
                selected["ExpectedResults"]!["Group"]!.GetValue<string>(), selected["ExpectedResults"]!["Name"]!.GetValue<string>()];
        }
        foreach (var record in spec["Coverage"]!["Records"]!.AsArray())
        {
            if (record!["Guard"] is not null) continue;
            yield return [record["Slot"]!.GetValue<string>(), record["Phase"]!.GetValue<string>(), "True", "CondenserAdapter", record["Record"]!.GetValue<string>()];
        }
        foreach (var (family, phase) in new[] { ("Format", "FormatTextTest"), ("Transform", "TransformInjectTest"),
                     ("Plan", "EmptyIterationTest"), ("Plan", "OneIterationTest"), ("Plan", "TwoIterationTest"),
                     ("Plan", "C1Zero"), ("Plan", "C1One"), ("Plan", "C1Two"),
                     ("Plan", "C1InvalidDetail"), ("Plan", "C1FailedChild"), ("Plan", "C1Noop") })
        {
            var record = Record(Phase(family, phase));
            yield return [family, phase, phase is "C1InvalidDetail" or "C1FailedChild" ? "Failure" : record is null ? "None" : "True",
                "CondenserAdapter", record?["TestName"]?.GetValue<string>().Replace("[Memory.Item.*.#.CondenserAdapter.@/]", family) ?? phase];
        }
        foreach (var phase in Document("plans/st-test-adapters-condenser-plan.json")["Phases"]!.AsArray())
        {
            var name = phase!["Name"]!.GetValue<string>();
            if (!name.StartsWith("Filter") && !name.StartsWith("OrderLimit")) continue;
            var record = Record(phase);
            yield return ["Plan", name, record is null ? "Failure" : "True",
                "CondenserAdapter", record?["TestName"]?.GetValue<string>() ?? name];
        }
        var token = new[] { "DynamicAdd", "DynamicSubtractZero", "FormatterStringSeparator", "MemoryItemFalse", "DynamicEqualsFalse", "DynamicNotEqualsZero", "DynamicInOverlap", "DynamicNotInDisjoint", "DynamicToArraySplit", "MemoryItemZero", "MemoryItemEmpty", "MemoryPlanConfig", "FormatterJsonObject", "DynamicIfFalse", "DynamicJoinArrays", "DynamicEqualsCase", "DynamicEqualsCollection", "DynamicFalsyMatrix", "DynamicMembershipMatrix", "DynamicToArrayEmpty" };
        foreach (var family in new[] { "CoreToken", "MapTransport" })
        {
            var document = Document(family == "CoreToken" ? "plans/st-test-adapters-token-core.json" : "plans/st-test-map-transport.json");
            foreach (var name in family == "CoreToken" ? token : new[] { "MapDirect", "MapFalse", "MapZero", "MapEmpty", "MapDollar" })
            {
                var phase = document["Phases"]!.AsArray().Single(x => x!["Name"]!.GetValue<string>() == name)!;
                var record = Record(phase)!;
                yield return [family, name, "True", record["TestGroup"]!.GetValue<string>(), record["TestName"]!.GetValue<string>()];
            }
        }
    }

    private static JsonNode? Record(JsonNode phase) => phase["Steps"]!.AsArray()
        .Select(x => x?["Config"]).LastOrDefault(x => x is JsonObject && x["TestGroup"] is not null);

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task ExistingLocalPlans(string family, string phase, string expected, string group, string name)
    {
        using var fixture = new NativeRuntimeTests.NativeFixture(phase, family,
            ["TestResults", "TestRecordEvents", "TestRunId", "TestFileName"]);
        var process = await NativeRuntimeTests.RunConsole(fixture.AppPath);
        evidence.WriteLine($"Case={family}/{phase}; Expected={expected}; App={fixture.AppPath}; Exit={process.Exit}");
        evidence.WriteLine(process.Output);
        evidence.WriteLine(process.Error);
        if (expected == "Failure")
        {
            Assert.Equal(1, process.Exit);
            Assert.Contains("RuntimeFailed", process.Error);
            Assert.DoesNotContain("Completed", process.Output);
            Assert.Empty(Directory.Exists(Path.Combine(fixture.ContentRoot, "results"))
                ? Directory.GetFiles(Path.Combine(fixture.ContentRoot, "results"), "test-record-events-*.json") : []);
            return;
        }
        Assert.True(process.Exit == 0, process.Error);
        using var output = JsonDocument.Parse(process.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)[0]);
        var exports = output.RootElement.GetProperty("ExportedResults").EnumerateArray()
            .ToDictionary(x => x.GetProperty("Key").GetString()!, x => x.GetProperty("Result").Clone());
        var events = exports["TestRecordEvents"].EnumerateObject().ToArray();
        if (expected == "None") { Assert.Empty(events); return; }
        var hasPrerequisite = phase is "TransformUnregisterSignalKeys" or "ConduitProcess";
        Assert.Equal(hasPrerequisite ? 2 : 1, events.Length);
        var record = Assert.Single(events, x => x.Value.GetProperty("Name").GetString() == name).Value;
        if (hasPrerequisite)
        {
            var prior = Assert.Single(events, x => x.Value.GetProperty("Name").GetString() != name).Value;
            Assert.Equal(phase == "ConduitProcess" ? "Conduit.Graph" : "Transform.RegisterSignal", prior.GetProperty("Name").GetString());
            Assert.True(prior.GetProperty("Value").GetBoolean());
        }
        Assert.Equal(group, record.GetProperty("Group").GetString());
        Assert.Equal(name, record.GetProperty("Name").GetString());
        Assert.Equal(expected == "True", record.GetProperty("Value").GetBoolean());
        Assert.Equal(exports["TestRunId"].GetString(), record.GetProperty("RunId").GetString());
        var boolean = exports["TestResults"].GetProperty(group);
        foreach (var segment in name.Split('.')) boolean = boolean.GetProperty(segment);
        Assert.Equal(expected == "True", boolean.GetBoolean());
        var file = Assert.Single(Directory.GetFiles(Path.Combine(fixture.ContentRoot, "results"), "test-record-events-*.json"));
        using var saved = JsonDocument.Parse(File.ReadAllText(file));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(exports["TestRecordEvents"].GetRawText()),
            JsonNode.Parse(saved.RootElement.GetRawText())));
    }

    [Fact]
    public async Task ActualChildShortCancellationStopsTheFollowingNativeMarker()
    {
        using var fixture = new NativeRuntimeTests.NativeFixture("ChildShort", "Lifecycle", ["P4ShortMarker"]);
        var selection = await new AppLoader().LoadAsync(new(fixture.AppPath), default);
        var factory = new NativeRuntimeFactory();
        await using (var normal = await factory.CreateAsync(selection, HostCredentials.Developer(), default))
        {
            var outcome = await normal.ExecuteAsync(default);
            Assert.True(outcome.Succeeded);
            var marker = ((JsonElement)outcome.Result!).GetProperty("ExportedResults")[0].GetProperty("Result");
            var expected = Document("fixtures/lifecycle/markers.json")["Cases"]!["ChildShort"]!["Inputs"]!["ShortMarker"]!["Content"]!;
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(marker.GetRawText()), expected));
        }
        using var cancel = new CancellationTokenSource();
        await using var runtime = await factory.CreateAsync(selection, HostCredentials.Developer(), cancel.Token);
        var clock = Stopwatch.StartNew();
        var run = runtime.ExecuteAsync(cancel.Token);
        await Task.Delay(100);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(clock.ElapsedMilliseconds >= 180, "Cancellation was not proven to occur during the native Sleep.");
        var native = NativeRuntime(runtime);
        var environment = native.GetType().GetProperty("EnvironmentSignal")!.GetValue(native)!;
        var graph = environment.GetType().GetProperty("Pointer")!.GetValue(environment)!;
        var grid = (IDictionary)graph.GetType().GetProperty("Grid")!.GetValue(graph)!;
        Assert.False(grid.Contains("P4ShortMarker"));
        evidence.WriteLine($"Actual ChildShort cancellation elapsed={clock.ElapsedMilliseconds}ms; stage={fixture.ContentRoot}; following marker absent.");
    }

    [Fact]
    public async Task ActualConductionFactoryPreservesFabObservation()
    {
        using var fixture = new NativeRuntimeTests.NativeFixture("ConductionST", "Conduction",
            ["TestResults", "TestRecordEvents", "CondenserRunId"]);
        var selection = await new AppLoader().LoadAsync(new(fixture.AppPath), default);
        await using var runtime = await new NativeRuntimeFactory().CreateAsync(selection, HostCredentials.Developer(), default);
        Assert.True((await runtime.ExecuteAsync(default)).Succeeded);
        var native = NativeRuntime(runtime);
        var conductor = native.GetType().GetProperty("Conductor")!.GetValue(native)!;
        var fab = conductor.GetType().GetProperty("Fab")!.GetValue(conductor)!;
        var bootstrap = native.GetType().GetProperty("BootstrapSignal")!.GetValue(native);
        var observed = fab.GetType().GetMethod("Observe")!.Invoke(fab, ["Conduction", "ST", "AbsentHostFixture", bootstrap])!;
        Assert.False((bool)observed.GetType().GetMethod("Failure")!.Invoke(observed, [])!);
        var registration = conductor.GetType().GetMethod("GetRegistration")!.Invoke(conductor, ["Conduction.ST"])!;
        Assert.Equal(1, registration.GetType().GetProperty("Attempts")!.GetValue(registration));
        var instance = registration.GetType().GetProperty("Instance")!.GetValue(registration)!;
        Assert.Equal("SovereignTrust.Adapters.Lifecycle.ConductionSTAdapter", instance.GetType().FullName);
        evidence.WriteLine("Actual ConductionST selected factory resolved once; strict native Fab.Observe succeeded.");
    }

    private static object NativeRuntime(IApplicationRuntime runtime)
    {
        var session = runtime.GetType().GetField("session", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(runtime)
            ?? runtime.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Single(x => x.FieldType == typeof(object)).GetValue(runtime)!;
        return session.GetType().GetField("runtime", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
    }
}
