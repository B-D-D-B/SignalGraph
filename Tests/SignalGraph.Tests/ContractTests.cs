using System.Collections;
using System.Collections.Specialized;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SignalGraph;

namespace SignalGraph.Tests;

public class ContractTests
{
    public class Row
    {
        public string Name { get; set; } = "";
        public object? Value { get; set; }
    }

    public class Payload
    {
        public List<Row> Rows { get; set; } = new();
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

    [Fact]
    public void LegacyCompileAndJson()
    {
        Signal<string> inferred = Signal.Start("value");
        Assert.Equal("value", inferred.Result);
        Signal<int> typed = Signal.Start(42);
        typed.LogInformation("x", null);
        typed.LogWarning("w", null);
        typed.LogCritical("c", null);
        ISignal old = typed;
        ISignal<int> oldTyped = typed;
        Assert.Equal(42, oldTyped.Result);
        Assert.True(old.Failure);
        var json = typed.ToJson();
        Assert.Equal(42L, Signal.FromJson(json).Result);
        Assert.Contains("LevelName", json);
        var model = Signal.Start(
            new Payload
            {
                Rows = new()
                {
                    new() { Name = "a", Value = 2 },
                },
            }
        );
        var round = JsonConvert.DeserializeObject<Signal<Payload>>(model.ToJson())!;
        Assert.Equal("a", round.Result.Rows[0].Name);
        Signal baseRef = model;
        baseRef.SetResult(new Payload());
        Assert.Empty(model.Result.Rows);
        model.Result = new Payload { Rows = new() { new() { Name = "b" } } };
        Assert.Same(model.Result, baseRef.Result);
        Assert.Throws<JsonSerializationException>(() => Signal.FromJson("[]"));
        Assert.ThrowsAny<JsonException>(() => Signal.FromJson("{"));
    }

    [Fact]
    public void CoreAccessorsTagsMetadataAndWrappers()
    {
        var s = Signal.StartSignal("named");
        Assert.Equal("named", s.Name);
        Assert.NotEmpty(s.Id);
        Assert.True(s.CreatedDate <= DateTime.UtcNow);
        s.AddTag("a");
        s.AddTag("A");
        Assert.Single(s.GetTags());
        Assert.True(s.ContainsTag("A"));
        Assert.Equal(3, s.AddProperty("x", 3));
        Assert.Equal(3, s.GetProperty("X"));
        Assert.Null(s.GetProperty("absent"));
        Assert.Contains("x", s.MetaContent);
        Assert.Contains("⭐", s.EmojiTag);
        var nested = S(4);
        s.SetResult(nested);
        Assert.Same(nested, s.GetResult());
        Assert.Equal(4, s.GetResult(true));
        s.SetResult(nested, true);
        Assert.Equal(4, s.Result);
        Assert.True(s.HasResult());
        Assert.Equal(4, s.GetResultSignal().Result);
        s.SetPointer(nested);
        Assert.Equal(4, s.GetPointer());
        Assert.Equal(4, s.GetPointerSignal().Pointer);
        Assert.Null(s.GetPointerSignal().Result);
        s.SetReversePointer(nested);
        Assert.Same(nested, s.GetReversePointer());
        Assert.Same(nested, s.GetReversePointerSignal().ReversePointer);
        s.SetJacket(nested);
        Assert.Same(nested, s.GetJacket());
        Assert.Same(nested, s.GetJacketSignal().Result);
        Assert.True(s.HasJacketResult());
        Assert.Equal(4, s.GetJacketResult());
        Assert.Equal(4, s.GetJacketResult(true));
        Assert.Same(nested, s.SetJacketResult(5));
        Assert.Equal(5, nested.Result);
        s.SetControl(nested);
        Assert.True(s.HasControl());
        Assert.Same(nested, s.GetControl());
        s.SetControl(null);
        Assert.Same(s, s.GetControl(true));
        Assert.Null(s.GetControl());
        Assert.True(new Signal().GetResultSignal().Failure);
        Assert.True(new Signal().GetPointerSignal().Failure);
        Assert.True(new Signal().GetReversePointerSignal().Failure);
        Assert.True(new Signal().GetJacketSignal().Failure);
        s.SetMeta(D("reset", true));
        Assert.Equal(true, s.GetProperty("reset"));
        Assert.Same(s.Entries, s.GetEntries());
        var cycle = S();
        cycle.Result = cycle;
        Assert.Throws<InvalidOperationException>(() => cycle.GetResult(true));
        Assert.Throws<InvalidOperationException>(() => s.SetPointer(cycle));
        s.Pointer = nested;
        nested.Pointer = s;
        Assert.Single(s.GetLineage());
    }

    [Fact]
    public void LoggingAndMergeSemantics()
    {
        Signal.Logger = null;
        var s = S();
        using var scope = s.BeginScope("x");
        Assert.True(s.IsEnabled(Microsoft.Extensions.Logging.LogLevel.Information));
        Assert.IsType<SignalFeedbackEntry>(s.LogInformation("info"));
        s.LogVerbose("v");
        s.LogRetry("retry");
        s.LogWarning("warn");
        s.LogCritical("critical");
        Assert.True(s.Failure);
        s.LogRecovery("recover");
        Assert.Equal(SignalFeedbackLevel.Warning, s.Level);
        s.LogCritical("again");
        s.LogMute("mute");
        Assert.Equal(SignalFeedbackLevel.Warning, s.Level);
        s.LogParity("Critical", "diagram", new[] { "Diagram" });
        Assert.Equal(SignalFeedbackLevel.Warning, s.Level);
        s.LogDiagram("d");
        var entry = s.Entries[0];
        entry.AddTag("Keep");
        entry.AddTag("keep");
        Assert.Single(entry.Tags);
        Assert.True(entry.ContainsTag("KEEP"));
        entry.AddProperty("x", 1);
        Assert.Contains("x", entry.MetaContent);
        Assert.Contains("✨", entry.EmojiTag);
        Assert.Equal(1, entry.LevelValue);
        entry.ProcessException(new Exception("broken"));
        Assert.Contains("broken", entry.MetaContent);
        Assert.Equal("text", SignalFeedbackEntry.RemoveLeadingEmoji("⭐text"));
        var target = S();
        target.MergeSignal(new[] { s }, "Keep", null);
        Assert.Single(target.Entries);
        Assert.Same(entry, target.Entries[0]);
        Assert.Same(s, entry.Signal);
        var excluded = S();
        excluded.MergeSignal(new[] { s }, null, "Keep");
        Assert.DoesNotContain(entry, excluded.Entries);
        target.MergeSignal((Signal[])null!);
        target.MergeSignal(target);
        Assert.Single(target.Entries);
        var failure = S();
        failure.LogCritical("bad");
        Assert.False(target.MergeSignalAndVerifySuccess(new[] { failure }, true));
        Assert.Equal(SignalFeedbackLevel.Warning, target.Level);
        Assert.False(S().MergeSignalAndVerifySuccess(new[] { failure }, true, "muted"));
        Assert.True(S().MergeSignalAndVerifyFailure(failure));
        Assert.True(S().MergeSignalAndCheckForFail(failure));
        Assert.True(S().MergeSignalAndVerifySuccess(S()));
        Assert.Equal("", s.GetExceptionMessage(null));
        Assert.Contains("broken", s.GetExceptionMessage(new Exception("broken")));
        Assert.NotEmpty(s.GetFeedbackEntries(SignalFeedbackLevel.Warning));
        Assert.NotEmpty(s.CriticalEntries);
        Assert.NotEmpty(s.CriticalEntryMessages);
        Assert.NotEmpty(s.CriticalSummary);
        Assert.True(Emoji.ResolveStartsWithEmoji("😀hi"));
        Assert.False(Emoji.ResolveStartsWithEmoji("hi"));
        Assert.Equal("hi", Emoji.RemoveLeadingEmoji("😀hi"));
        Assert.Equal("hi", Emoji.RemoveLeadingEmoji("hi"));
    }

    [Fact]
    public void GraphRegistrationAndCompletion()
    {
        var op = Graph.Start();
        var graph = Assert.IsType<Graph>(op.Result);
        var first = S(1);
        Assert.True(graph.RegisterSignal("Alpha", first).Success);
        Assert.Same(first, graph.Grid["alpha"]);
        Assert.Equal(1, graph.Resolve("ALPHA").Result);
        Assert.Equal(SignalFeedbackLevel.Warning, graph.RegisterResultAsSignal("ALPHA", 2).Level);
        graph.RegisterSignal("Beta", S());
        Assert.Equal(new object[] { "Alpha", "Beta" }, graph.GetKeys());
        Assert.True(graph.Resolve("missing").Success);
        graph.UnRegisterSignal("alpha");
        Assert.False(graph.Grid.Contains("Alpha"));
        Assert.Equal(SignalFeedbackLevel.Warning, graph.UnRegisterSignal("missing").Level);
        Assert.True(graph.Complete().Success);
        var s = S();
        var created = s.CreateGraph();
        Assert.Same(s.Pointer, created);
        created = graph.CreateGraphForSignal(s);
        Assert.Same(s.Pointer, created);
        created = Graph.ResolveGraph(s);
        Assert.Same(s.Pointer, created);
        Assert.True(graph.RegisterSignal("", s).Failure);
    }

    [Fact]
    public void RowIndexingAllPolicies()
    {
        var a = new Row { Name = "a", Value = 1 };
        var b = new Row { Name = "A", Value = 2 };
        var rows = new[]
        {
            a,
            b,
            new Row { Name = " " },
        };
        Assert.Same(b, GraphUtilities.ConvertToDictionary(rows)["a"]);
        Assert.Same(
            a,
            GraphUtilities.ConvertToDictionary(rows, onDuplicate: DuplicatePolicy.Skip)["a"]
        );
        Assert.Throws<ArgumentException>(() =>
            GraphUtilities.ConvertToDictionary(rows, onDuplicate: DuplicatePolicy.Error)
        );
        Assert.Equal(2, GraphUtilities.ConvertToDictionary(rows, caseSensitive: true).Count);
        Assert.Equal(2, GraphUtilities.ConvertToDictionary(rows, valueProperty: "Value")["a"]);
        Assert.Equal(
            "chosen",
            GraphUtilities.ConvertToDictionary(rows, valueProperty: "Value", valueSelector: _ =>
                "chosen"
            )["a"]
        );
        Assert.Equal(
            2,
            Assert
                .IsAssignableFrom<IList>(
                    GraphUtilities.ConvertToDictionary(rows, onDuplicate: DuplicatePolicy.Append)[
                        "a"
                    ]
                )
                .Count
        );
        var arrays = new[]
        {
            new Row { Name = "a", Value = new[] { 1, 2 } },
            b,
        };
        Assert.Equal(
            3,
            Assert
                .IsAssignableFrom<IList>(
                    GraphUtilities.ConvertToDictionary(
                        arrays,
                        valueProperty: "Value",
                        onDuplicate: DuplicatePolicy.Append
                    )["a"]
                )
                .Count
        );
        Assert.Throws<ArgumentException>(() =>
            GraphUtilities.ConvertToDictionary(new[] { new { Missing = 1 } })
        );
    }

    [Fact]
    public void PathsQuotesFallbackNullsAndSymbols()
    {
        var d = D(
            "a.b,c^d",
            D("@", 9),
            "null",
            null,
            "zero",
            0,
            "false",
            false,
            "empty",
            "",
            "Signal",
            7
        );
        Assert.Equal(9, Paths.ResolvePathFromDictionary(d, "'a.b,c^d'.'@'").Result);
        Assert.Equal(7, Paths.ResolvePathFromDictionary(d, "$").Result);
        Assert.Equal(0, Paths.ResolvePathFromDictionary(d, "null,missing,zero").Result);
        Assert.Equal(false, Paths.ResolvePathFromDictionary(d, "false").Result);
        Assert.Equal("", Paths.ResolvePathFromDictionary(d, "empty").Result);
        Assert.True(Paths.ResolvePathFromDictionary(d, "null").Failure);
        Assert.True(Paths.ResolvePathFromDictionary(d, "missing").Failure);
        Assert.True(Paths.ResolvePathFromDictionary(d, "missing", (object)null!).Success);
        var warning = Paths.ResolvePathFromDictionary(
            d,
            "missing",
            signalLevel: SignalFeedbackLevel.Warning,
            signalTags: new[] { "test" }
        );
        Assert.Equal(SignalFeedbackLevel.Warning, warning.Level);
        Assert.True(warning.Entries[0].ContainsTag("test"));
        var s = S(d);
        s.Jacket = d;
        s.Control = d;
        s.ReversePointer = d;
        var g = s.CreateGraph();
        g.RegisterSignal("x", S(5));
        Assert.Same(s, Paths.ResolvePathFromDictionary(s, "$").Result);
        Assert.Same(g.Signal, Paths.ResolvePathFromDictionary(g, "$").Result);
        Assert.Same(d, Paths.ResolvePathFromDictionary(s, "%").Result);
        Assert.Same(d, Paths.ResolvePathFromDictionary(s, "~").Result);
        Assert.Same(d, Paths.ResolvePathFromDictionary(s, "!").Result);
        Assert.Equal(5, Paths.ResolvePathFromDictionary(s, "*.#.x.@").Result);
        Assert.IsType<Signal>(Paths.ResolvePathFromDictionary(s, "*.#.x").Result);
        Assert.True(Paths.ResolvePathFromDictionary(d, "'bad").Failure);
        Assert.True(Paths.ResolvePathFromDictionary(d, "a..b").Failure);
        Assert.True(Paths.ResolvePathFromDictionary(d, ":").Failure);
        Assert.True(Paths.ResolvePathFromDictionary(d, "x[bad]").Failure);
        Assert.Equal(0, Paths.ResolveInnerPathFromDictionary(d, "zero").Result);
        Assert.Null(Paths.ResolveInnerPathFromDictionary(d, "missing", null).Result);
        Assert.Equal(0, Paths.GetResolvedValueFromPathSignal(d, "zero").Result);
        Assert.Equal("$.*.#.A.*.#.B.@.$.*.#.C", Paths.ResolvePathHydration("A.B.C").Result);
        Assert.Equal("A.@.$.*.#.B", Paths.ResolvePathHydration("A.B", false).Result);
    }

    [Fact]
    public void SelectorsFiltersAndXml()
    {
        var list = new object[]
        {
            new Row { Name = "Alpha", Value = 1 },
            D("Name", "Beta", "Value", 2),
            new Row { Name = "ALPINE", Value = 3 },
        };
        var d = D("rows", list);
        Assert.Equal(1, Paths.ResolvePathFromDictionary(d, "rows.0.Value").Result);
        Assert.Equal(2, Paths.ResolvePathFromDictionary(d, "rows[1].Value").Result);
        Assert.Equal(2, Paths.ResolvePathFromDictionary(d, "rows.Beta.Value").Result);
        Assert.Equal(2, Paths.ResolvePathFromDictionary(d, "rows.Name=beta.Value").Result);
        Assert.Single(
            Assert.IsType<List<object>>(
                Paths.ResolvePathFromDictionary(d, "rows[Name='alpha'][Value!='2']").Result
            )
        );
        Assert.Equal(
            2,
            Assert
                .IsType<List<object>>(
                    Paths.ResolvePathFromDictionary(d, "rows[Name~=i'al*']").Result
                )
                .Count
        );
        Assert.Empty(
            Assert.IsType<List<object>>(
                Paths.ResolvePathFromDictionary(d, "rows[Name~='al*']").Result
            )
        );
        var parsed = Paths.InvokeParseFilterSegment("rows[Name~=i'al*']");
        Assert.True(parsed.IsFilter);
        Assert.Equal("~=i", parsed.Filters[0].Op);
        Assert.False(Paths.InvokeParseFilterSegment("rows").IsFilter);
        Assert.True(Paths.ResolvePathFromDictionary(d, "rows.-1").Failure);
        Assert.True(Paths.ResolvePathFromDictionary(d, "rows[99]").Failure);
        var xml = D("xml", "<r><v>a</v><v>b</v></r>");
        Assert.Equal(
            new object[] { "a", "b" },
            Assert.IsType<List<object>>(Paths.ResolvePathFromDictionary(xml, "xml^/r/v").Result)
        );
        Assert.Equal("a", Paths.ResolvePathFromDictionary(xml, "xml^/r/v[1]").Result);
        Assert.True(Paths.ResolvePathFromDictionary(xml, "xml^/r/missing").Failure);
        Assert.Null(Paths.ResolvePathFromDictionary(xml, "xml^/r/missing", null).Result);
        Assert.True(
            Paths
                .ResolvePathFromDictionary(
                    D("xml", "<!DOCTYPE r SYSTEM 'file:///bad'><r/>"),
                    "xml^/r"
                )
                .Failure
        );
    }

    [Fact]
    public void MutationsRollbackIdentityAndLists()
    {
        var d = D();
        Assert.True(Mutations.AddPathToDictionary(d, "a.b", 3).Success);
        Assert.Equal(3, Paths.ResolvePathFromDictionary(d, "a.b").Result);
        Assert.True(Mutations.AddPathToDictionary(d, "a", D("c", 4), "Append").Success);
        Assert.Equal(4, Paths.ResolvePathFromDictionary(d, "a.c").Result);
        Assert.True(Mutations.AddPathToDictionary(d, "a.b", D("x", 1), "Append").Failure);
        Assert.Equal(3, Paths.ResolvePathFromDictionary(d, "a.b").Result);
        Assert.True(Mutations.AddPathToDictionary(d, "rollback.a.[bad]", 1).Failure);
        Assert.False(d.Contains("rollback"));
        var original = D("value", 1);
        d["source"] = original;
        Assert.True(Mutations.MovePathInDictionary(d, "source", "target").Success);
        Assert.Same(original, d["target"]);
        Assert.False(d.Contains("source"));
        Assert.True(Mutations.MovePathInDictionary(d, "target", "target").Success);
        Assert.Same(original, d["target"]);
        Assert.True(Mutations.MovePathInDictionary(d, "target", "target.child").Failure);
        Assert.Same(original, d["target"]);
        d["array"] = new object[] { 1, 2 };
        Assert.True(Mutations.RemovePathFromDictionary(d, "array.0").Failure);
        Assert.True(Mutations.MovePathInDictionary(d, "target", "array.9").Failure);
        Assert.Same(original, d["target"]);
        d["list"] = new List<object> { "a", "b", "c" };
        Assert.True(Mutations.MovePathInDictionary(d, "list.0", "list.2").Success);
        Assert.Equal(new[] { "b", "c", "a" }, (List<object>)d["list"]!);
        Assert.True(Mutations.RemovePathFromDictionary(d, "a.b").Success);
        Assert.True(Paths.ResolvePathFromDictionary(d, "a.b").Failure);
        Assert.True(Mutations.RemovePathFromDictionary(d, "missing").Success);
        var s = S();
        var node = S(1);
        Assert.True(Mutations.AddPathToDictionary(s, "*.#.node", node).Success);
        Assert.Same(node, ((Graph)s.Pointer).Grid["node"]);
        Assert.True(Mutations.AddPathToDictionary(s, "*.#.raw", 4).Success);
        Assert.Equal(4, ((Graph)s.Pointer).Grid["raw"].Result);
        Assert.True(Mutations.AddPathToDictionary(s, "*.#.auto.@.x", 7).Success);
        Assert.Equal(7, Paths.ResolvePathFromDictionary(s, "*.#.auto.@.x").Result);
        Assert.True(Mutations.RemovePathFromDictionary(s, "*.#.raw").Success);
        var row = new Row();
        Assert.True(Mutations.AddPathToDictionary(row, "Value", 8).Success);
        Assert.Equal(8, row.Value);
        Assert.True(Mutations.MovePathInDictionary(row, "Value", "Name").Failure);
        Assert.Equal(8, row.Value);
    }

    [Fact]
    public void BuildersAndForks()
    {
        var rows = new object[] { D("Name", "a", "Id", "x"), D("Name", "a", "Id", "y") };
        var item = S();
        item.Jacket = S(rows);
        var built = GraphUtilities.ResolveGraphForJsonArray(S(), D(), item);
        var graph = Assert.IsType<Graph>(built.Result);
        Assert.Single(graph.GetKeys());
        Assert.Equal(SignalFeedbackLevel.Warning, built.Level);
        Assert.Same(rows[1], ((Signal)graph.Grid["a"].Jacket).Result);
        var explicitBuild = GraphUtilities.ResolveGraphForJsonArray(
            S(),
            D("NamePath", "Id"),
            S(rows),
            "@",
            "explicit"
        );
        Assert.Equal(2, ((Graph)explicitBuild.Result).Grid.Count);
        Assert.Empty(
            (
                (Graph)
                    GraphUtilities
                        .ResolveGraphForJsonArray(S(), D(), S(Array.Empty<object>()), "@")
                        .Result
            ).GetKeys()
        );
        Assert.True(
            GraphUtilities
                .ResolveGraphForJsonArray(S(), D(), S(new[] { D("NoName", 1) }), "@")
                .Failure
        );
        var conduction = S();
        conduction.Jacket = S(
            D("Plan", D("SourcesWirePath", "@", "SourcesIdentifierWirePath", "Id"))
        );
        conduction.Result = rows;
        Assert.Equal(
            2,
            ((Graph)GraphUtilities.ResolvePathGraphForJsonArray(conduction).Result).Grid.Count
        );
        ((Signal)conduction.Jacket).Result = D(
            "Plan",
            D(
                "SourcesWirePath",
                "@",
                "SourcesWirePathTemplate",
                "{0}",
                "SourcesIdentifierWirePath",
                "Id"
            )
        );
        Assert.True(GraphUtilities.ResolvePathGraphForJsonArray(conduction).Success);
        ((Signal)conduction.Jacket).Result = D(
            "Plan",
            D("SourcesWirePath", "@", "SourcesWirePathTemplate", "no-token")
        );
        Assert.True(GraphUtilities.ResolvePathGraphForJsonArray(conduction).Failure);
        ((Signal)conduction.Jacket).Result = D(
            "Plan",
            D("SourcesWirePath", "@", "SourcesWirePathTemplate", "{0}{bad}")
        );
        Assert.True(GraphUtilities.ResolvePathGraphForJsonArray(conduction).Failure);
        var source = S(9);
        source.Jacket = S(8);
        var sourceGraph = source.CreateGraph();
        sourceGraph.RegisterSignal("a", S(1));
        sourceGraph.RegisterSignal("b", S(2));
        var fork = Assert.IsType<Signal>(
            GraphUtilities
                .NewSignalPointerFork(source, "fork", copyJacket: true, copyResult: true)
                .Result
        );
        Assert.NotSame(source, fork);
        Assert.NotSame(sourceGraph, fork.Pointer);
        Assert.Same(sourceGraph.Grid["a"], ((Graph)fork.Pointer).Grid["a"]);
        Assert.Same(source.Jacket, fork.Jacket);
        Assert.Equal(source.Result, fork.Result);
        var target = new Graph();
        target.RegisterSignal("b", S(99));
        Assert.True(
            GraphUtilities
                .NewSignalPointerFork(
                    source,
                    "fork",
                    targetGraph: target,
                    collisionAction: ForkCollisionAction.Error
                )
                .Failure
        );
        Assert.False(target.Grid.Contains("a"));
        GraphUtilities.NewSignalPointerFork(source, "fork", targetGraph: target);
        Assert.Equal(99, target.Grid["b"].Result);
        GraphUtilities.NewSignalPointerFork(
            source,
            "fork",
            targetGraph: target,
            collisionAction: ForkCollisionAction.OverwriteTarget
        );
        Assert.Same(sourceGraph.Grid["b"], target.Grid["b"]);
        Assert.Single(
            (
                (Graph)
                    (
                        (Signal)
                            GraphUtilities
                                .NewSignalPointerFork(source, "fork", excludeKeys: new[] { "B" })
                                .Result
                    ).Pointer
            ).GetKeys()
        );
        Assert.True(GraphUtilities.NewSignalPointerFork(S(), "bad").Failure);
    }

    [Fact]
    public void InjectionAndArbitraryPayloadGraphs()
    {
        var parent = S();
        var graph = parent.CreateGraph();
        var node = S();
        node.CreateGraph();
        graph.RegisterSignal("a.b,c", node);
        var dynamic = D("Id", "a.b,c", "Data", 7);
        var plan = D(
            "SourceWirePath",
            "Data",
            "SourceWirePathTemplate",
            "{0}",
            "TargetWirePath",
            "*",
            "TargetIdentifierWirePath",
            "Id"
        );
        var context = Assert.IsType<InjectionContext>(
            GraphUtilities
                .ResolveGraphPlanInjectionContext(
                    null,
                    plan,
                    Array.Empty<object>(),
                    S(),
                    parent,
                    dynamic
                )
                .Result
        );
        Assert.Equal(7, context.SourceItem);
        Assert.Same(node, context.TargetSignal);
        Assert.Same(node.Pointer, context.GraphPointer);
        Assert.Equal("*.#.'a.b,c'.*", context.FullTargetPath);
        var fallback = S();
        fallback.Jacket = parent;
        Assert.True(
            GraphUtilities
                .ResolveGraphPlanInjectionContext(
                    null,
                    plan,
                    Array.Empty<object>(),
                    S(),
                    fallback,
                    dynamic
                )
                .Success
        );
        var defaults = Assert.IsType<InjectionContext>(
            GraphUtilities
                .ResolveGraphPlanInjectionContext(
                    null,
                    D(),
                    Array.Empty<object>(),
                    S(),
                    parent,
                    dynamic
                )
                .Result
        );
        Assert.Same(dynamic, defaults.SourceItem);
        foreach (
            var payload in new object?[]
            {
                null,
                1,
                "x",
                new object[] { 1, new object[] { 2, D("x", 3) } },
                D("x", new object[] { 1, D("a", 2) }),
                new Payload(),
            }
        )
        {
            var converted = GraphUtilities.ConvertJsonToSignalGraph(S(payload));
            var root = Assert.IsType<Signal>(converted.Result);
            Assert.Same(payload, root.Result);
            Assert.Equal("Root", root.Name);
        }
        var cyclic = D();
        cyclic["self"] = cyclic;
        Assert.True(GraphUtilities.ConvertJsonToSignalGraph(S(cyclic)).Failure);
    }

    [Fact]
    public void GraphSerializationIdentityValidationAndLegacy()
    {
        var s = S(D("x", new object[] { 1, null!, "a" }));
        var graph = s.CreateGraph();
        graph.RegisterSignal("one", s);
        graph.RegisterSignal("two", s);
        s.Jacket = S(4);
        s.Control = D("a", false);
        s.ReversePointer = S();
        s.AddTag("persist");
        s.AddProperty("k", "v");
        s.LogWarning("entry");
        var json = graph.ToJson();
        var op = Graph.FromJson(json);
        Assert.True(op.Success, op.CriticalSummary);
        var restored = Assert.IsType<Graph>(op.Result);
        Assert.Same(restored.Grid["one"], restored.Grid["two"]);
        Assert.Same(restored, restored.Grid["one"].Pointer);
        Assert.Null(restored.Grid["one"].ReversePointer);
        Assert.Null(restored.Grid["one"].Entries[0].Signal);
        Assert.Equal(new object[] { "one", "two" }, restored.GetKeys());
        Assert.Equal(s.Id, restored.Grid["one"].Id);
        Assert.Equal(s.CreatedDate, restored.Grid["one"].CreatedDate);
        Assert.Contains("persist", restored.Grid["one"].Tags);
        Assert.IsType<Signal>(Signal.FromJson(s.ToGraphJson()));
        Assert.True(Graph.FromJson("{}").Failure);
        var envelope = JObject.Parse(json);
        ((JObject)((JArray)envelope["nodes"]!)[0])["kind"] = "System.IO.FileInfo";
        Assert.True(Graph.FromJson(envelope.ToString()).Failure);
        envelope = JObject.Parse(json);
        ((JArray)envelope["nodes"]!).Add(((JArray)envelope["nodes"]!)[0].DeepClone());
        Assert.True(Graph.FromJson(envelope.ToString()).Failure);
        envelope = JObject.Parse(json);
        var signalNode = ((JArray)envelope["nodes"]!)
            .OfType<JObject>()
            .First(n => (string?)n["kind"] == "signal");
        signalNode["level"] = 999;
        Assert.True(Graph.FromJson(envelope.ToString()).Failure);
        Assert.True(Graph.FromJson(new string('[', 70) + "0" + new string(']', 70)).Failure);
        Assert.ThrowsAny<JsonException>(() => Signal.FromJson("{\"Level\":999}"));
    }
}
