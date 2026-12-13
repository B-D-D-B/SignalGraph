using System.Collections;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SignalGraph;

namespace SignalGraph.Tests;

[Collection("Path logger")]
public class SignalLevelTests
{
    sealed class CountingHost
    {
        public int Reads;
        public int Writes;
        public object Value { get { Reads++; return 1; } set { Writes++; } }
    }
    sealed class Sink : ILogger
    {
        public List<LogLevel> Events = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> formatter) => Events.Add(level);
    }
    sealed class StructuredSink : ISignalEntryLogger
    {
        public List<(Signal, SignalEntry)> Entries = new();
        public int Ordinary;
        public void LogEntry(Signal signal, SignalEntry entry) => Entries.Add((signal, entry));
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> formatter) => Ordinary++;
    }

    [Fact]
    public void EnumApiDefaultsAndRanksAreExplicit()
    {
        Assert.Equal(new[] { "Unspecified", "Information", "Warning", "Critical" }, Enum.GetNames<SignalLevel>());
        Assert.Equal(new[] { 0, 1, 2, 3 }, Enum.GetValues<SignalLevel>().Select(v => (int)v));
        ISignal signal = new Signal(); ISignalEntry entry = new SignalEntry();
        Assert.Equal(SignalLevel.Information, signal.Level); Assert.Equal(SignalLevel.Information, entry.Level);
        Assert.Equal(typeof(SignalLevel), typeof(ISignal).GetProperty("Level")!.PropertyType);
        Assert.Equal(typeof(SignalLevel), typeof(ISignalEntry).GetProperty("Level")!.PropertyType);
        Assert.Equal(SignalLevel.Unspecified, typeof(SignalPath).GetMethod("Resolve")!.GetParameters().Single(p => p.Name == "missingSeverity").DefaultValue);
        foreach (var level in Enum.GetValues<SignalLevel>())
        {
            var value = new SignalEntry(new Signal(), level, "entry");
            Assert.Equal((int)level, value.LevelValue);
            Assert.Equal(level, Severity.Validate(level));
        }
        Assert.Equal(SignalLevel.Unspecified, Severity.Validate(SignalLevel.Unspecified));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(-1)]
    [InlineData(5)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public void ConcreteGuardsRejectBeforeEffects(int raw)
    {
        var level = (SignalLevel)raw;
        var previous = Signal.Logger; var sink = new Sink(); Signal.Logger = sink;
        try
        {
            var signal = Signal.Start("guard"); var entry = new SignalEntry();
            Assert.Throws<ArgumentException>(() => signal.Level = level);
            Assert.Throws<ArgumentException>(() => entry.Level = level);
            Assert.Throws<ArgumentException>(() => new SignalEntry(signal, level, "entry"));
            Assert.Throws<ArgumentException>(() => new SignalEntry(signal, level, "entry", new[] { "tag" }));
            Assert.Throws<ArgumentException>(() => new SignalEntry(signal, level, "entry", null, new Exception()));
            Assert.Throws<ArgumentException>(() => new SignalEntry(signal, level, "entry", null, null, new object()));
            Assert.Throws<ArgumentException>(() => signal.UpdateLevel(level));
            Assert.Throws<ArgumentException>(() => signal.UpdateLevel(level, new[] { "Recovery" }));
            Assert.Throws<ArgumentException>(() => signal.LogMessage(level, "bad"));
            Assert.Throws<ArgumentException>(() => signal.LogMessage(level, "bad", null));
            Assert.Throws<ArgumentException>(() => signal.LogMessage(level, "bad", null, new Exception()));
            Assert.Throws<ArgumentException>(() => Emoji.For(level));
            Assert.Throws<ArgumentException>(() => Severity.ToWireName(level));
            Assert.Equal(SignalLevel.Information, signal.Level); Assert.Equal(SignalLevel.Information, entry.Level);
            Assert.Empty(signal.Entries); Assert.Empty(sink.Events);
        }
        finally { Signal.Logger = previous; }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public void UndefinedPathOptionsRejectBeforeAccessOrMutation(int raw)
    {
        var host = new CountingHost(); var previous = Signal.Logger; var sink = new Sink(); Signal.Logger = sink;
        try
        {
            foreach (var path in new[] { "Value", "Missing", "'malformed" })
            {
                Assert.Throws<ArgumentException>(() => SignalPath.Resolve(source: host, path: path, missingSeverity: (SignalLevel)raw));
                Assert.Throws<ArgumentException>(() => SignalPath.Remove(source: host, path: path, missingSeverity: (SignalLevel)raw));
            }
            Assert.Throws<ArgumentException>(() => Severity.Validate((SignalLevel)raw));
            Assert.Equal(0, host.Reads); Assert.Equal(0, host.Writes); Assert.Empty(sink.Events);
        }
        finally { Signal.Logger = previous; }
    }

    [Theory]
    [InlineData(SignalLevel.Unspecified, "Unspecified", 0)]
    [InlineData(SignalLevel.Information, "Information", 1)]
    [InlineData(SignalLevel.Warning, "Warning", 2)]
    [InlineData(SignalLevel.Critical, "Critical", 3)]
    public void WireNamesAndBothSignalEntryBoundariesRemainTextual(SignalLevel level, string name, int rank)
    {
        Assert.Equal(name, Severity.ToWireName(level));
        Assert.Equal(level, Severity.ParseWireName(name.ToLowerInvariant()));
        var signal = new Signal { Level = level };
        signal.Entries.Add(new SignalEntry(signal, level, "entry"));
        var dto = JObject.Parse(signal.ToJson());
        Assert.Equal(name, (string?)dto["Level"]); Assert.Equal(name, (string?)dto["Entries"]![0]!["Level"]);
        var round = Signal.FromJson(dto.ToString()); Assert.Equal(level, round.Level); Assert.Equal(rank, round.Entries[0].LevelValue);
        dto["Level"] = name.ToLowerInvariant(); dto["Entries"]![0]!["Level"] = name.ToLowerInvariant();
        Assert.Equal(level, Signal.FromJson(dto.ToString()).Entries[0].Level);
        var graphJson = signal.ToGraphJson(); var graph = JObject.Parse(graphJson);
        var levels = graph.Descendants().OfType<JProperty>().Where(p => p.Name is "level" or "Level").ToArray();
        Assert.Equal(2, levels.Length); Assert.All(levels, p => { Assert.Equal(JTokenType.String, p.Value.Type); Assert.Equal(name, (string?)p.Value); });
        var graphRound = Signal.FromJson(graphJson);
        Assert.Equal(level, graphRound.Level); Assert.Equal(level, graphRound.Entries[0].Level);
        foreach (var property in levels) property.Value = name.ToLowerInvariant();
        Assert.Equal(level, Signal.FromJson(graph.ToString()).Entries[0].Level);
    }

    public static IEnumerable<object?[]> InvalidTokens() => new object?[] { null, 0, 1, 4, -1, "0", "1", "4", "NotSpecified", "unknown", " Warning", "Warning ", "" }.Select(v => new[] { v });

    [Theory]
    [MemberData(nameof(InvalidTokens))]
    public void InvalidWireTokensRejectAtEveryBoundary(object? invalid)
    {
        Assert.Throws<ArgumentException>(() => Severity.ParseWireName((invalid as string)!));
        var signal = Signal.Start("wire").LogInformation("entry");
        foreach (bool entry in new[] { false, true })
        foreach (bool omit in new[] { false, true })
        {
            var dto = JObject.Parse(signal.ToJson()); var owner = entry ? (JObject)dto["Entries"]![0]! : dto;
            if (omit) owner.Remove("Level"); else owner["Level"] = invalid == null ? JValue.CreateNull() : JToken.FromObject(invalid);
            Assert.ThrowsAny<JsonException>(() => Signal.FromJson(dto.ToString()));
            var graph = JObject.Parse(signal.ToGraphJson());
            var property = graph.Descendants().OfType<JProperty>().Single(p => p.Name == (entry ? "Level" : "level"));
            if (omit) property.Remove(); else property.Value = invalid == null ? JValue.CreateNull() : JToken.FromObject(invalid);
            Assert.ThrowsAny<JsonException>(() => Signal.FromJson(graph.ToString()));
        }
    }

    [Fact]
    public void DefaultCriticalAndUnspecifiedPreserveEmissionAndIdentity()
    {
        var previous = Signal.Logger; var sink = new Sink(); Signal.Logger = sink;
        try
        {
            var source = ValueData.Dictionary("Null", null, "Value", 1);
            foreach (bool supplied in new[] { false, true })
            {
                sink.Events.Clear();
                var result = SignalPath.Resolve(source: source, path: "Missing", defaultValue: supplied ? (object)false : null, missingSeverity: SignalLevel.Unspecified);
                Assert.Equal(supplied ? PathResolutionStatus.Defaulted : PathResolutionStatus.Missing, result.PathOutcome!.ResolutionStatus);
                Assert.Equal(supplied ? false : null, result.Result);
                Assert.Equal(SignalLevel.Critical, Assert.Single(result.Entries).Level);
                Assert.Equal(LogLevel.Critical, Assert.Single(sink.Events));
            }
            sink.Events.Clear();
            Assert.Equal(PathResolutionStatus.Found, SignalPath.Resolve(source: source, path: "Null", missingSeverity: SignalLevel.Unspecified).PathOutcome!.ResolutionStatus);
            Assert.Empty(sink.Events);
            Assert.Equal(PathMutationStatus.UnchangedMissing, SignalPath.Remove(source: source, path: "Missing", missingSeverity: SignalLevel.Unspecified).PathOutcome!.MutationStatus);
            Assert.Equal(LogLevel.Critical, Assert.Single(sink.Events));
            foreach (var level in Enum.GetValues<SignalLevel>())
            {
                sink.Events.Clear(); var missing = SignalPath.Remove(source: source, path: "Missing", missingSeverity: level);
                Assert.Equal(level == SignalLevel.Unspecified ? SignalLevel.Critical : level, Assert.Single(missing.Entries).Level);
                Assert.Equal((level == SignalLevel.Critical || level == SignalLevel.Unspecified) ? LogLevel.Critical : level == SignalLevel.Warning ? LogLevel.Warning : LogLevel.Information, Assert.Single(sink.Events));
            }
            sink.Events.Clear(); var malformed = SignalPath.Remove(source: source, path: "'bad", missingSeverity: SignalLevel.Unspecified);
            Assert.Equal(SignalLevel.Critical, Assert.Single(malformed.Entries).Level); Assert.Single(sink.Events);
            sink.Events.Clear(); var signal = Signal.Start("unspecified").LogMessage(SignalLevel.Unspecified, "entry");
            Assert.Equal(SignalLevel.Unspecified, Assert.Single(signal.Entries).Level); Assert.Equal(LogLevel.Information, Assert.Single(sink.Events));
            var structured = new StructuredSink(); Signal.Logger = structured;
            signal.LogMessage(SignalLevel.Unspecified, "structured"); var emitted = Assert.Single(structured.Entries);
            Assert.Same(signal, emitted.Item1); Assert.Same(signal.Entries.Last(), emitted.Item2); Assert.Equal(0, structured.Ordinary);
        }
        finally { Signal.Logger = previous; }
    }
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public void MissingPolicySentinelAndOmissionAreCriticalOnce(bool explicitSentinel, bool supplied)
    {
        var previous = Signal.Logger; var sink = new Sink(); Signal.Logger = sink;
        try
        {
            var source = ValueData.NewDictionary(); object? fallback = supplied ? false : null;
            var result = explicitSentinel
                ? SignalPath.Resolve(source: source, path: "Absent,Other", defaultValue: fallback, missingSeverity: SignalLevel.Unspecified)
                : SignalPath.Resolve(source: source, path: "Absent,Other", defaultValue: fallback);
            Assert.Equal(supplied ? PathResolutionStatus.Defaulted : PathResolutionStatus.Missing, result.PathOutcome!.ResolutionStatus);
            Assert.Equal(fallback, result.Result); var entry = Assert.Single(result.Entries);
            var owner = Signal.Start("owner"); owner.MergeSignal(result).MergeSignal(result);
            Assert.True(owner.Failure()); Assert.Same(entry, Assert.Single(owner.Entries)); Assert.Single(sink.Events);
            sink.Events.Clear(); var removed = explicitSentinel
                ? SignalPath.Remove(source: source, path: "Absent.Child", missingSeverity: SignalLevel.Unspecified)
                : SignalPath.Remove(source: source, path: "Absent.Child");
            Assert.Equal(PathMutationStatus.UnchangedMissing, removed.PathOutcome!.MutationStatus);
            Assert.False(removed.PathOutcome.Changed!.Value); Assert.Equal(SignalLevel.Critical, Assert.Single(removed.Entries).Level);
            Assert.Equal(LogLevel.Critical, Assert.Single(sink.Events)); Assert.Empty(source);
        }
        finally { Signal.Logger = previous; }
    }

    [Theory]
    [InlineData(SignalLevel.Information)] [InlineData(SignalLevel.Warning)]
    public void ExplicitNoncriticalRemovalRetainsDiagnosticAndContinues(SignalLevel level)
    {
        var previous = Signal.Logger; var sink = new Sink(); Signal.Logger = sink;
        try
        {
            var result = SignalPath.Remove(source: ValueData.NewDictionary(), path: "Absent", missingSeverity: level);
            var owner = Signal.Start("owner"); owner.MergeSignal(result);
            Assert.False(owner.Failure()); Assert.False(result.PathOutcome!.Changed!.Value);
            Assert.Equal(level, Assert.Single(owner.Entries).Level);
            owner.MergeSignal(result); Assert.Single(owner.Entries); Assert.Single(sink.Events);
        }
        finally { Signal.Logger = previous; }
    }

    [Fact]
    public void SuccessfulMutationsAndLegacyMissingRemovalDoNotEmit()
    {
        var previous = Signal.Logger; var sink = new Sink(); Signal.Logger = sink;
        try
        {
            var root = ValueData.Dictionary("Map", ValueData.NewDictionary());
            Assert.True(SignalPath.Set(source: root, path: "A", value: 1).PathOutcome!.Changed!.Value);
            Assert.True(SignalPath.Append(source: root, path: "Map", value: ValueData.Dictionary("B", 2)).PathOutcome!.Changed!.Value);
            Assert.True(SignalPath.Move(source: root, sourcePath: "A", destinationPath: "C").PathOutcome!.Changed!.Value);
            var removed = Mutations.RemovePathFromDictionary(root, "Absent");
            Assert.False(removed.Failure()); Assert.Empty(removed.Entries); Assert.Empty(sink.Events);
        }
        finally { Signal.Logger = previous; }
    }

    [Fact]
    public void GraphNamePathDefaultIsOwnedInformationAndUnclassifiedPlanIsCritical()
    {
        var previous = Signal.Logger; var sink = new Sink(); Signal.Logger = sink;
        try
        {
            var item = Signal.Start("item"); item.Result = new[] { ValueData.Dictionary("Name", "node") };
            var built = GraphUtilities.ResolveGraphForJsonArray(Signal.Start("conduction"), ValueData.NewDictionary(), item, "@");
            Assert.False(built.Failure()); Assert.IsType<Graph>(built.Result);
            Assert.Equal(SignalLevel.Information, Assert.Single(built.Entries).Level);
            // NamePath diagnostic plus the existing Graph.Complete informational event.
            Assert.Equal(new[] { LogLevel.Information, LogLevel.Information }, sink.Events);
            sink.Events.Clear();
            var missing = GraphUtilities.ResolvePathGraphForJsonArray(Signal.Start("no-plan"));
            Assert.True(missing.Failure()); Assert.Equal(SignalLevel.Critical, Assert.Single(missing.Entries).Level);
            Assert.Equal(LogLevel.Critical, Assert.Single(sink.Events));
        }
        finally { Signal.Logger = previous; }
    }

    [Theory]
    [InlineData(LogLevel.Trace, SignalLevel.Information, true)]
    [InlineData(LogLevel.Debug, SignalLevel.Information, true)]
    [InlineData(LogLevel.Information, SignalLevel.Information, false)]
    [InlineData(LogLevel.Warning, SignalLevel.Warning, false)]
    [InlineData(LogLevel.Error, SignalLevel.Critical, false)]
    [InlineData(LogLevel.Critical, SignalLevel.Critical, false)]
    [InlineData(LogLevel.None, SignalLevel.Information, false)]
    public void MicrosoftTransportSignatureAndMappingRemainUnchanged(LogLevel transport, SignalLevel concrete, bool verbose)
    {
        var previous = Signal.Logger; var sink = new Sink(); Signal.Logger = sink;
        try
        {
            var signal = new Signal(); ILogger logger = signal; int formats = 0;
            logger.Log(transport, default, "text", null, (text, error) => { formats++; return text; });
            if (transport == LogLevel.None)
            { Assert.Equal(0, formats); Assert.Empty(signal.Entries); Assert.Empty(sink.Events); return; }
            Assert.Equal(1, formats); var entry = Assert.Single(signal.Entries);
            Assert.Equal(concrete, entry.Level); Assert.Equal(verbose, entry.ContainsTag("Verbose"));
            Assert.Equal(concrete == SignalLevel.Critical ? LogLevel.Critical : concrete == SignalLevel.Warning ? LogLevel.Warning : LogLevel.Information, Assert.Single(sink.Events));
        }
        finally { Signal.Logger = previous; }
    }

}
