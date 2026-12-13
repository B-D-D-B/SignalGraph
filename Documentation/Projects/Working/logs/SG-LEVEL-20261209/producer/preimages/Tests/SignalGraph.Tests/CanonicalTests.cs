using System.Collections;
using System.Reflection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SignalGraph;

namespace SignalGraph.Tests;

public class CanonicalTests
{
    [Fact]
    public void EmptyTagMetadataAndDirectExceptionDiagnosticsHaveExplicitPolicy()
    {
        var owner = Signal.Start("owner");
        var empty = new SignalEntry(
            owner,
            "Information",
            "message",
            Array.Empty<string>(),
            null,
            null
        );
        Assert.False(((IDictionary)empty.Meta).Contains("Tags"));
        Assert.Equal("SignalEntry", ((IDictionary)empty.Meta)["Type"]);
        empty.Exception = new InvalidOperationException("direct-assignment");
        owner.Entries.Add(empty);
        var ordinary = Signal.FromJson(owner.ToJson());
        Assert.Null(ordinary.Entries[0].Exception);
        Assert.Equal(
            "direct-assignment",
            ((IDictionary)ordinary.Entries[0].Meta)["ExceptionMessage"]
        );
        Assert.False(((IDictionary)empty.Meta).Contains("ExceptionMessage"));
        var graph = new Graph();
        graph.RegisterSignal("owner", owner);
        var round = (Graph)Graph.FromJson(graph.ToJson()).Result;
        Assert.Equal(
            "direct-assignment",
            ((IDictionary)round.Grid["owner"].Entries[0].Meta)["ExceptionMessage"]
        );
    }

    [Fact]
    public void InvalidEntrySeverityRollsBackEarlierAppendWrites()
    {
        var owner = Signal.Start("owner").LogInformation("original");
        var incoming = ValueData.NewDictionary();
        incoming["Message"] = "changed";
        incoming["Level"] = "Retry";
        Assert.True(
            Mutations.AddPathToDictionary(owner, "Entries.0", incoming, "Append").Failure()
        );
        Assert.Equal("original", owner.Entries[0].Message);
        Assert.Equal("Information", owner.Entries[0].Level);
    }

    [Fact]
    public void OrdinaryDtoRejectsExcessiveSemanticNesting()
    {
        object value = "end";
        for (int i = 0; i < 64; i++)
            value = new[] { value };
        var signal = Signal.Start("depth");
        signal.SetResult(value);
        Assert.Throws<JsonSerializationException>(() => signal.ToJson());
        JToken payload = new JValue("end");
        for (int i = 0; i < 64; i++)
            payload = new JArray(payload);
        var dto = new JObject { ["Level"] = "Information", ["Result"] = payload };
        Assert.Throws<JsonSerializationException>(() =>
            Signal.FromJson(dto.ToString(Formatting.None))
        );
    }

    [Fact]
    public void NamedFactoryAndExplicitTypedPresence()
    {
        var signal = Signal.Start("name");
        Assert.Equal("name", signal.Name);
        Assert.Equal("Information", signal.Level);
        Assert.False(signal.HasResult());
        var parent = Signal.Start("parent");
        Assert.Same(parent, Signal.Start("child", parent).ReversePointer);
        var typed = new Signal<int>();
        ISignal<int> contract = typed;
        ISignal untyped = typed;
        Assert.Equal(0, typed.Result);
        Assert.False(typed.HasResult());
        contract.Result = 0;
        Assert.True(typed.HasResult());
        Assert.Equal(0, untyped.Result);
        untyped.Result = null!;
        Assert.False(typed.HasResult());
        Assert.Equal(0, contract.Result);
        var flag = new Signal<bool>();
        Assert.False(flag.HasResult());
        flag.SetResult(false);
        Assert.True(flag.HasResult());
        var nullable = new Signal<int?>();
        Assert.Null(nullable.Result);
        Assert.False(nullable.HasResult());
        var array = new Signal<int[]>();
        Assert.Null(array.Result);
        array.SetResult(new[] { 1, 2 });
        Assert.Same(array.Result, ((Signal)array).Result);
        var dto = Signal.FromJson(typed.ToJson());
        Assert.False(dto.HasResult());
        typed.SetResult(0);
        Assert.Equal(0L, Signal.FromJson(typed.ToJson()).Result);
        var value = new Signal<ReviewerRepros.Payload>();
        ((Signal)value).SetResult(JObject.Parse("{\"N\":1}"));
        value.Result.N = 2;
        Assert.Same(value.Result, ((ISignal)value).Result);
        Assert.Equal(2, value.Result.N);
    }

    [Theory]
    [InlineData("LogInformation")]
    [InlineData("LogWarning")]
    [InlineData("LogCritical")]
    [InlineData("LogVerbose")]
    [InlineData("LogRetry")]
    [InlineData("LogDiagram")]
    [InlineData("LogRecovery")]
    [InlineData("LogMute")]
    public void EveryLoggerReturnsSameSignal(string method)
    {
        var signal = Signal.Start("log");
        Assert.Same(
            signal,
            typeof(Signal)
                .GetMethod(method, new[] { typeof(string) })!
                .Invoke(signal, new object[] { "hello" })
        );
        Assert.Single(signal.Entries);
        Assert.Same(signal, signal.Entries[0].Signal);
        if (method is "LogVerbose" or "LogRetry")
        {
            Assert.Equal("Information", signal.Level);
            Assert.True(signal.Entries[0].ContainsTag(method.Substring(3)));
        }
    }

    [Fact]
    public void SourceEntryConstructionAndComparer()
    {
        var owner = Signal.Start("owner");
        owner.AddProperty("SignalType", "Conduction");
        var entry = new SignalEntry(
            owner,
            "warning",
            "⭐hello\r\nworld",
            new[] { "Trace", "trace" },
            new Exception("broken"),
            null
        );
        Assert.Equal("Warning", entry.Level);
        Assert.Equal(2, entry.LevelValue);
        Assert.Equal("hello\\r\\nworld", entry.Message);
        Assert.Same(owner, entry.Signal);
        Assert.Single(entry.Tags);
        var meta = (IDictionary)entry.Meta;
        Assert.Equal("SignalEntry", meta["Type"]);
        Assert.Equal("broken", meta["ExceptionMessage"]);
        Assert.True(meta.Contains("ExceptionStackTrace"));
        Assert.True(meta.Contains("Tags"));
        Assert.True(entry.CreatedDate <= DateTime.UtcNow);
        Assert.True(entry.ModifiedDate >= entry.CreatedDate);
        entry.CreatedBy = "creator";
        entry.LastModifiedBy = "editor";
        entry.IsReadOnly = true;
        var count = meta.Count;
        Assert.Equal("✨🔥⚡", entry.EmojiTag);
        Assert.Equal(count, meta.Count);
        Assert.EndsWith("⚡", owner.EmojiTag);
        var comparer = new SignalEntryComparer();
        var same = new SignalEntry
        {
            CreatedDate = entry.CreatedDate,
            Message = entry.Message,
            Level = entry.Level,
        };
        Assert.True(comparer.Equals(entry, same));
        Assert.Equal(comparer.GetHashCode(entry), comparer.GetHashCode(same));
        Assert.False(comparer.Equals(entry, null));
        ISignalEntry contract = entry;
        Assert.True(contract.IsReadOnly);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("32")]
    [InlineData("Retry")]
    [InlineData("VerboseInformation")]
    [InlineData("unknown")]
    public void InvalidSeverityNeverMutatesState(string? invalid)
    {
        var signal = Signal.Start("safe");
        var entry = new SignalEntry();
        Assert.Throws<ArgumentException>(() => signal.Level = invalid!);
        Assert.Equal("Information", signal.Level);
        Assert.Throws<ArgumentException>(() => entry.Level = invalid!);
        Assert.Throws<ArgumentException>(() => new SignalEntry(signal, invalid!, "entry"));
        Assert.Throws<ArgumentException>(() => signal.UpdateLevel(invalid!, new[] { "Recovery" }));
        Assert.Throws<ArgumentException>(() => signal.LogMessage(invalid!, "bad"));
        Assert.Empty(signal.Entries);
        var mutation = Mutations.AddPathToDictionary(signal, "Level", invalid);
        Assert.True(mutation.Failure());
        Assert.Equal("Information", signal.Level);
        Assert.ThrowsAny<JsonException>(() =>
            Signal.FromJson(new JObject { ["Level"] = invalid }.ToString())
        );
        if (invalid != null)
            Assert.Throws<ArgumentException>(() =>
                SignalPath.Resolve(source: new object(), path: "missing", missingSeverity: invalid, signalTags: null));
        else
            Assert.Empty(SignalPath.Resolve(source: new object(), path: "missing", missingSeverity: null).Signal.Entries);
    }

    [Fact]
    public void CanonicalizationRecoveryAndInterfaceArity()
    {
        ISignal signal = Signal.Start("canonical");
        signal.Level = "warning";
        Assert.Equal("Warning", signal.Level);
        Assert.Same(signal, signal.LogMessage("critical", "failure", null, new Exception("x")));
        Assert.True(signal.Failure());
        signal.LogDiagram("diagram");
        Assert.True(signal.Failure());
        signal.LogRecovery("recovered");
        Assert.Equal("Warning", signal.Level);
        Assert.True(signal.Success());
        signal.MergeSignal(new[] { Signal.Start("failed").LogCritical("failed") });
        Assert.True(signal.Failure());
        signal.LogMute("mute");
        Assert.True(signal.Success());
        Assert.Equal(
            new[] { 1, 2 },
            typeof(Signal)
                .GetMethods()
                .Where(m => m.Name == "Start")
                .Select(m => m.GetParameters().Length)
                .OrderBy(x => x)
        );
        Assert.Equal(
            new[] { 2, 3, 4 },
            typeof(Signal)
                .GetMethods()
                .Where(m => m.Name == "LogMessage")
                .Select(m => m.GetParameters().Length)
                .OrderBy(x => x)
        );
        Assert.Null(typeof(Signal).GetProperty("Failure"));
        Assert.Null(typeof(Signal).GetMethod("Named"));
        Assert.Null(typeof(Signal).GetMethod("LogParity"));
        Assert.Null(typeof(Signal).Assembly.GetType("SignalGraph.SignalFeedbackLevel"));
        Assert.Null(typeof(Signal).Assembly.GetType("SignalGraph.SignalFeedbackEntry"));
    }

    [Fact]
    public void LoggerAdapterUsesCanonicalPipeline()
    {
        var signal = Signal.Start("adapter");
        ILogger logger = signal;
        logger.Log(LogLevel.Debug, default, "debug", null, (s, e) => s);
        Assert.Equal("Information", signal.Level);
        Assert.True(signal.Entries[0].ContainsTag("Verbose"));
        logger.Log(LogLevel.Error, default, "error", new Exception("failure"), (s, e) => s);
        Assert.True(signal.Failure());
        Assert.Equal("failure", ((IDictionary)signal.Entries[1].Meta)["ExceptionMessage"]);
        logger.Log(LogLevel.None, default, "none", null, (s, e) => s);
        Assert.Equal(2, signal.Entries.Count);
    }

    [Fact]
    public void ActualPowerShellAcyclicFixtureReadsAndWritesCanonicalFields()
    {
        var json = File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "fixtures", "powershell-acyclic.json")
        );
        var source = JObject.Parse(json);
        Assert.Equal(4, (int)source["LevelId"]!);
        var signal = Signal.FromJson(json);
        Assert.Equal("source-dto", signal.Name);
        Assert.Equal("Information", signal.Level);
        Assert.Contains("Source", signal.Tags);
        Assert.Equal(0L, SignalPath.Resolve(source: signal, path: "@.Zero", missingSeverity: "Critical").Signal.Result);
        Assert.Equal(false, SignalPath.Resolve(source: signal, path: "@.False", missingSeverity: "Critical").Signal.Result);
        Assert.Equal("", SignalPath.Resolve(source: signal, path: "@.Empty", missingSeverity: "Critical").Signal.Result);
        Assert.Equal("source", SignalPath.Resolve(source: signal, path: "@.Child.Value", missingSeverity: "Critical").Signal.Result);
        Assert.Single(signal.Entries);
        Assert.Equal((string)source["Entries"]![0]!["Message"]!, signal.Entries[0].Message);
        var wire = JObject.Parse(signal.ToJson());
        Assert.Null(wire["LevelId"]);
        Assert.Equal("Information", (string)wire["Level"]!);
        Assert.Null(wire["ReversePointer"]);
        Assert.Null(wire["Entries"]![0]!["Signal"]);
        Assert.True(JToken.DeepEquals(source["Result"], wire["Result"]));
        Assert.True(JToken.DeepEquals(source["Meta"], wire["Meta"]));
    }

    [Fact]
    public void OrdinaryDtoNestedSignalsAreExplicitAndPayloadsCannotMasquerade()
    {
        var signal = Signal.Start("root");
        signal.Jacket = Signal.Start("jacket");
        signal.Control = new[] { "control" };
        signal.Pointer = "pointer";
        var payload = ValueData.NewDictionary();
        payload["Name"] = "payload";
        payload["Level"] = "Critical";
        payload["Entries"] = new object[0];
        payload["$signalGraphDto"] = "signal";
        payload["value"] = new { Name = "pretend", Level = "Critical" };
        signal.SetResult(payload);
        signal.LogCritical("error", new[] { "Trace" }, new Exception("safe-diagnostic"));
        var round = Signal.FromJson(signal.ToJson());
        Assert.IsType<Signal>(round.Jacket);
        Assert.IsAssignableFrom<IDictionary>(round.Result);
        Assert.Equal("payload", ((IDictionary)round.Result)["Name"]);
        Assert.Null(round.Entries[0].Exception);
        Assert.Equal("safe-diagnostic", ((IDictionary)round.Entries[0].Meta)["ExceptionMessage"]);
        signal.ReversePointer = signal;
        Assert.NotEmpty(signal.ToJson());
        signal.Jacket = signal;
        Assert.Throws<JsonSerializationException>(() => signal.ToJson());
        signal.Jacket = null;
        signal.Pointer = new Graph();
        var error = Assert.Throws<JsonSerializationException>(() => signal.ToJson());
        Assert.Contains("ToGraphJson", error.Message);
    }

    [Fact]
    public void GraphV2TextLevelsAndV1Diagnostic()
    {
        var signal = Signal.Start("graph").LogWarning("entry");
        var graph = signal.CreateGraph();
        graph.RegisterSignal("same", signal);
        var json = graph.ToJson();
        var envelope = JObject.Parse(json);
        Assert.Equal(2, (int)envelope["version"]!);
        var node = ((JArray)envelope["nodes"]!)
            .OfType<JObject>()
            .First(n => (string?)n["kind"] == "signal");
        Assert.Equal(JTokenType.String, node["level"]!.Type);
        var round = (Graph)Graph.FromJson(json).Result;
        Assert.Same(round, round.Grid["same"].Pointer);
        Assert.Equal("Warning", round.Grid["same"].Level);
        Assert.Null(round.Grid["same"].Entries[0].Signal);
        envelope["version"] = 1;
        var failed = Graph.FromJson(envelope.ToString());
        Assert.True(failed.Failure());
        Assert.Contains(
            "version 1",
            ((IDictionary)failed.Entries[0].Meta)["ExceptionMessage"]!.ToString()
        );
        envelope["version"] = 2;
        node["level"] = 32;
        Assert.True(Graph.FromJson(envelope.ToString()).Failure());
    }
}
