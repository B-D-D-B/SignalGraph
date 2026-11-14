using System.Collections;
using System.Collections.Specialized;
using Newtonsoft.Json.Linq;
using SignalGraph;

namespace SignalGraph.Tests;

public class EdgeTests
{
    [Fact]
    public void JsonKeepsDateLikePayloadStringsAndMoveRejectsAliasedDescendants()
    {
        const string text = "2026-01-01T00:00:00Z";
        Assert.Equal(text, Signal.FromJson(S(text).ToGraphJson()).Result);
        var child = D("x", 1);
        var root = D("source", child, "alias", child);
        Assert.True(Mutations.MovePathInDictionary(root, "source", "alias.child").Failure);
        Assert.Same(child, root["source"]);
        Assert.False(child.Contains("child"));
    }
    [Fact]
    public void VersionedRepairFixturesRoundTrip()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "fixtures");
        var evidence = JObject.Parse(
            File.ReadAllText(Path.Combine(folder, "serialization-evidence.json"))
        );
        Assert.Equal("documented-repair", (string?)evidence["evidence"]);
        var operation = Graph.FromJson(
            File.ReadAllText(Path.Combine(folder, "graph-v1-repair.json"))
        );
        Assert.True(operation.Success, operation.CriticalSummary);
        var graph = Assert.IsType<Graph>(operation.Result);
        Assert.Same(graph.Grid["First"], graph.Grid["Alias"]);
        Assert.Same(graph, graph.Grid["First"].Pointer);
        Assert.True(Graph.FromJson(graph.ToJson()).Success);
        Assert.True(
            Graph
                .FromJson(File.ReadAllText(Path.Combine(folder, "graph-invalid-repair.json")))
                .Failure
        );
    }

    [Fact]
    public void AppendSupportsWritablePocoHosts()
    {
        var row = new ContractTests.Row { Name = "old", Value = 1 };
        var root = D("row", row);
        Assert.True(
            Mutations
                .AddPathToDictionary(root, "row", D("Name", "new", "Value", 2), "Append")
                .Success
        );
        Assert.Equal("new", row.Name);
        Assert.Equal(2, row.Value);
        Assert.True(
            Mutations
                .AddPathToDictionary(root, "row", D("Name", "bad", "Missing", 3), "Append")
                .Failure
        );
        Assert.Equal("new", row.Name);
    }

    static OrderedDictionary D(params object?[] pairs)
    {
        var d = Paths.NewDictionary();
        for (int i = 0; i < pairs.Length; i += 2)
            d[(string)pairs[i]!] = pairs[i + 1];
        return d;
    }

    static Signal S(object? result = null)
    {
        var s = Signal.Named("test");
        s.Result = result;
        return s;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void DeclarativeBuilderDiscoversEveryPlanLocation(int depth)
    {
        var c = S(new[] { D("Name", "a") });
        var jacket = c;
        for (int i = 0; i < depth; i++)
        {
            jacket.Jacket = S();
            jacket = (Signal)jacket.Jacket;
        }
        jacket.Result = D("Plan", D("SourcesWirePath", "@"));
        var op = GraphUtilities.ResolvePathGraphForJsonArray(c);
        Assert.True(op.Success, op.CriticalSummary);
        Assert.Single(((Graph)op.Result).GetKeys());
    }

    [Fact]
    public void PlanDiscoveryUsesSourcePriority()
    {
        var c = S(new[] { D("Name", "a", "Id", "b") });
        var a = S(D("Plan", D("SourcesWirePath", "@", "SourcesIdentifierWirePath", "Name")));
        var b = S();
        var deepest = S(D("Plan", D("SourcesWirePath", "@", "SourcesIdentifierWirePath", "Id")));
        c.Jacket = a;
        a.Jacket = b;
        b.Jacket = deepest;
        Assert.Equal(
            new object[] { "b" },
            ((Graph)GraphUtilities.ResolvePathGraphForJsonArray(c).Result).GetKeys()
        );
    }

    [Fact]
    public void ParentTargetCompositionAndSourceTemplates()
    {
        var parent = S();
        var holder = S();
        var target = S();
        target.CreateGraph();
        holder.CreateGraph().RegisterSignal("id", target);
        parent.CreateGraph().RegisterSignal("parent", holder);
        var plan = D(
            "TargetWirePath",
            "*",
            "TargetIdentifierWirePath",
            "Id",
            "SourceWirePath",
            "Data",
            "SourceWirePathTemplate",
            "Wrap.{0}"
        );
        var dynamic = D("Id", "id", "Wrap", D("Data", 12));
        var result = GraphUtilities.ResolveGraphPlanInjectionContext(
            D("TargetWirePath", "*.#.parent"),
            plan,
            Array.Empty<object>(),
            S(),
            parent,
            dynamic
        );
        Assert.True(result.Success, result.CriticalSummary);
        var context = (InjectionContext)result.Result;
        Assert.Equal(12, context.SourceItem);
        Assert.Same(target, context.TargetSignal);
        Assert.Equal("*.#.parent.*.#.'id'.*", context.FullTargetPath);
        plan["SourceWirePathTemplate"] = "bad";
        Assert.True(
            GraphUtilities
                .ResolveGraphPlanInjectionContext(
                    null,
                    plan,
                    Array.Empty<object>(),
                    S(),
                    parent,
                    dynamic
                )
                .Failure
        );
        plan["SourceWirePathTemplate"] = "{0}{1}";
        Assert.True(
            GraphUtilities
                .ResolveGraphPlanInjectionContext(
                    null,
                    plan,
                    Array.Empty<object>(),
                    S(),
                    parent,
                    dynamic
                )
                .Failure
        );
    }

    [Fact]
    public void MutationQuotedSymbolsAndTransactionalFailures()
    {
        var d = D();
        Assert.True(Mutations.AddPathToDictionary(d, "'a.b,c'.'@'", 8).Success);
        Assert.Equal(8, Paths.ResolvePathFromDictionary(d, "'a.b,c'.'@'").Result);
        var s = S();
        foreach (var slot in new[] { "%", "!", "~" })
        {
            Assert.True(Mutations.AddPathToDictionary(s, slot, d).Success);
            Assert.Same(d, Paths.ResolvePathFromDictionary(s, slot).Result);
        }
        var readOnly = new System.Collections.ObjectModel.ReadOnlyDictionary<string, object>(
            new Dictionary<string, object> { ["x"] = 1 }
        );
        d["locked"] = readOnly;
        d["source"] = 3;
        Assert.True(Mutations.MovePathInDictionary(d, "source", "locked.x").Failure);
        Assert.Equal(3, d["source"]);
        Assert.Equal(1, readOnly["x"]);
        Assert.True(Mutations.AddPathToDictionary(d, "created.deep.|", 1).Failure);
        Assert.False(d.Contains("created"));
        var graph = S();
        Assert.True(Mutations.AddPathToDictionary(graph, "*.#.created.@.bad.[x]", 1).Failure);
        Assert.Null(graph.Pointer);
        Assert.True(Mutations.RemovePathFromDictionary(readOnly, "x").Failure);
    }

    [Theory]
    [InlineData("'a.b'")]
    [InlineData("'a,b'")]
    [InlineData("'a^b'")]
    [InlineData("'@'")]
    [InlineData("'#'")]
    [InlineData("'!'")]
    [InlineData("'*'")]
    [InlineData("'a''b'")]
    public void QuotedKeysRemainLiteral(string path)
    {
        var d = D();
        Assert.True(Mutations.AddPathToDictionary(d, path, 1).Success);
        Assert.Equal(1, Paths.ResolvePathFromDictionary(d, path).Result);
    }

    [Fact]
    public void XmlMiniLanguageAndAttributes()
    {
        var d = D("xml", "<r><v Name='trace'><x>1</x></v><v Name='other'><x>2</x></v></r>");
        var value = Paths.ResolvePathFromDictionary(d, "xml^r.v[Name=trace].x");
        Assert.True(value.Success, value.CriticalSummary);
        Assert.Equal("1", value.Result);
        var node = Paths.ResolvePathFromDictionary(d, "xml^/r/v[1]");
        Assert.Equal("trace", ((IDictionary)node.Result)["@Name"]);
    }

    [Fact]
    public void CompileLegacyFactoryOverloadsAndLoggerInterface()
    {
        Assert.Equal(2, Signal.Start(2, SignalFeedbackLevel.Warning, "warn").Result);
        Assert.Equal(
            3,
            Signal.Start(3, SignalFeedbackLevel.Warning, new Exception("x"), "warn").Result
        );
        Assert.True(Signal.Start(SignalFeedbackLevel.Warning, "w").Success);
        Assert.True(Signal.Start((Signal)null!).Success);
        Assert.Equal(0, new Signal<int>().Result);
        Assert.Equal(0, new Signal<int>(true).Result);
        var s = S();
        Assert.True(s.CheckForLevelSuccess());
        s.SetFeedbackLevel(SignalFeedbackLevel.Critical);
        Assert.True(s.CheckForLevelFailure());
        Assert.Equal(SignalFeedbackLevel.Information, s.SetFeedbackLevel());
        Microsoft.Extensions.Logging.ILogger logger = s;
        logger.Log(
            Microsoft.Extensions.Logging.LogLevel.Information,
            default,
            "hello",
            null,
            (state, _) => state
        );
        Assert.True(s.Success);
        Assert.Equal(32, (int)SignalFeedbackLevel.Critical);
        Assert.Equal(8, (int)SignalFeedbackLevel.Warning);
    }

    [Fact]
    public void MergedRecoveryEntriesLowerSeverityWithoutChangingOwners()
    {
        var source = S();
        source.LogCritical("bad");
        source.LogRecovery("fixed");
        var target = S();
        target.MergeSignal(source);
        Assert.Equal(SignalFeedbackLevel.Warning, target.Level);
        Assert.All(source.Entries, e => Assert.Same(source, e.Signal));
    }

    [Fact]
    public void JsonDictionaryCannotMasqueradeAsNodeAndMalformedDataFails()
    {
        var signal = S(D("ref", "n0", "kind", "signal", "items", new[] { 1 }));
        var round = Signal.FromJson(signal.ToGraphJson());
        var dictionary = Assert.IsAssignableFrom<IDictionary>(round.Result);
        Assert.Equal("n0", dictionary["ref"]);
        var graph = new Graph();
        graph.RegisterSignal("x", signal);
        var json = JObject.Parse(graph.ToJson());
        var root = (JObject)((JArray)json["nodes"]!)[0];
        ((JObject)((JArray)root["grid"]!)[0])["value"] = 123;
        Assert.True(Graph.FromJson(json.ToString()).Failure);
        Assert.ThrowsAny<Newtonsoft.Json.JsonException>(() =>
            Signal.FromJson("{\"Level\":\"NotALevel\"}")
        );
        Assert.ThrowsAny<Newtonsoft.Json.JsonException>(() =>
            Signal.FromJson("{\"Level\":4,\"Level\":8}")
        );
    }

    [Fact]
    public void ProbedScalarFixtureMatchesCSharp()
    {
        var fixture = JObject.Parse(
            File.ReadAllText(
                Path.Combine(AppContext.BaseDirectory, "fixtures", "powershell-scalars.json")
            )
        );
        Assert.Equal("probed-parity", (string?)fixture["evidence"]);
        var signal = Signal.Named("parity-probe");
        signal.Result = D("Zero", 0, "False", false, "Empty", "");
        foreach (var item in (JArray)fixture["cases"]!)
            Assert.True(
                JToken.DeepEquals(
                    item["result"],
                    JToken.FromObject(
                        Paths.ResolvePathFromDictionary(signal, (string)item["path"]!).Result
                    )
                )
            );
    }
}
