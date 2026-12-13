using System.Collections;
using Newtonsoft.Json.Linq;
using SignalGraph;

namespace SignalGraph.Tests;

// Regressions retained from Astra's implementation review.
public class ReviewerRepros
{
    public class Payload
    {
        public int N { get; set; }
        public Child? Nested { get; set; }
    }

    public class Child
    {
        public string Text { get; set; } = "ok";
    }

    [Fact]
    public void GenericCoherence()
    {
        var signal = new Signal<Payload>();
        var untyped = (Signal)signal;
        ISignal<Payload> contract = signal;
        untyped.Result = JObject.Parse("{\"N\":1}");
        Assert.IsType<Payload>(untyped.Result);
        signal.Result.N = 2;
        Assert.Equal(2, signal.Result.N);
        Assert.Same(signal.Result, untyped.Result);
        Assert.Same(signal.Result, contract.Result);
        contract.Result.N = 3;
        Assert.Equal(3, ((Payload)untyped.Result).N);
        untyped.SetResult(new Dictionary<string, object> { ["N"] = 4 });
        Assert.Same(signal.Result, untyped.GetResult());
        Assert.Equal(4, contract.Result.N);
    }

    [Fact]
    public void ReverseRollback()
    {
        var data = ValueData.NewDictionary();
        var signal = Signal.Start("x");
        signal.ReversePointer = data;
        data["cycle"] = signal;
        var operation = Mutations.AddPathToDictionary(signal, "!.created.0.bad", 1, "BadStyle");
        Assert.True(operation.Failure());
        Assert.Equal(new object[] { "cycle" }, data.Keys.Cast<object>());
        Assert.Same(signal, data["cycle"]);
        Assert.Same(data, signal.ReversePointer);
    }

    [Fact]
    public void GraphSignalRollback()
    {
        var graph = new Graph();
        var originalSignal = graph.Signal;
        var operation = Mutations.AddPathToDictionary(graph, "$.@.created", 1, "BadStyle");
        Assert.True(operation.Failure());
        Assert.Null(graph.Signal.Result);
        Assert.Same(originalSignal, graph.Signal);
    }

    [Fact]
    public void MetadataAndEntryContainerRollback()
    {
        var signal = Signal.Start("metadata");
        signal.LogInformation("entry");
        Assert.True(
            Mutations.AddPathToDictionary(signal, "Meta.created.child", 1, "BadStyle").Failure()
        );
        Assert.Empty((IDictionary)signal.Meta);
        Assert.True(
            Mutations
                .AddPathToDictionary(signal, "Entries.0.Meta.created.child", 1, "BadStyle")
                .Failure()
        );
        Assert.Equal("SignalEntry", ((IDictionary)signal.Entries[0].Meta)["Type"]);
        Assert.Single((IDictionary)signal.Entries[0].Meta);
    }

    [Fact]
    public void MoveQuotedAncestor()
    {
        var root = ValueData.NewDictionary();
        var child = ValueData.NewDictionary();
        child["keep"] = 1;
        root["a"] = child;
        var operation = Mutations.MovePathInDictionary(root, "a", "'a'.inside");
        Assert.True(operation.Failure());
        Assert.Same(child, root["a"]);
        Assert.Equal(1, child["keep"]);
        Assert.False(child.Contains("inside"));
    }

    [Fact]
    public void NestedPocoRoundTrip()
    {
        var signal = Signal.Start("x");
        signal.Result = new Payload { N = 1, Nested = new Child() };
        var round = Signal.FromJson(signal.ToGraphJson());
        var read = SignalPath.Resolve(source: round, path: "@.Nested.Text", missingSeverity: SignalLevel.Critical).Signal;
        Assert.False(read.Failure());
        Assert.Equal("ok", read.Result);
    }

    [Fact]
    public void NestedJsonTokensRoundTripByKind()
    {
        var signal = Signal.Start("tokens");
        signal.Result = JObject.Parse(
            "{\"Child\":{\"Text\":\"ok\"},\"Values\":[7,false,null,\"text\"]}"
        );
        var round = Signal.FromJson(signal.ToGraphJson());
        Assert.Equal("ok", SignalPath.Resolve(source: round, path: "@.Child.Text", missingSeverity: SignalLevel.Critical).Signal.Result);
        Assert.Equal(7L, SignalPath.Resolve(source: round, path: "@.Values.0", missingSeverity: SignalLevel.Critical).Signal.Result);
        Assert.Equal(false, SignalPath.Resolve(source: round, path: "@.Values.1", missingSeverity: SignalLevel.Critical).Signal.Result);
        Assert.Equal("text", SignalPath.Resolve(source: round, path: "@.Values.3", missingSeverity: SignalLevel.Critical).Signal.Result);
        Assert.Null(SignalPath.Resolve(source: round, path: "@.Values.2", defaultValue: PathDefault.Supplied(null), missingSeverity: SignalLevel.Critical).Signal.Result);
    }

    [Fact]
    public void LineageHandlesCollectionCyclesAndDeepChains()
    {
        var root = Signal.Start("root");
        var first = Signal.Start("first");
        var second = Signal.Start("second");
        var left = new ArrayList();
        var right = new ArrayList();
        left.Add(left);
        left.Add(first);
        left.Add(right);
        right.Add(left);
        right.Add(second);
        first.Pointer = root;
        root.Pointer = left;
        Assert.Equal(new[] { first, second }, root.GetLineage());

        // This depth would exhaust recursive traversal, even without a cycle.
        var outer = new ArrayList();
        var current = outer;
        for (int i = 0; i < 10000; i++)
        {
            var next = new ArrayList();
            current.Add(next);
            current = next;
        }
        current.Add(second);
        root.Pointer = outer;
        Assert.Equal(new[] { second }, root.GetLineage());
    }
}
