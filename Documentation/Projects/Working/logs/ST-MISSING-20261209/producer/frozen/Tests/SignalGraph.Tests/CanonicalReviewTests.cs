using System.Collections;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SignalGraph;

namespace SignalGraph.Tests;

public class CanonicalReviewTests
{
    [Fact]
    public void SignalNullTagsCanBeAdded()
    {
        var signal = Signal.Start("x");
        signal.Tags = null!;
        Assert.Empty(signal.GetTags());
        Assert.False(signal.ContainsTag("test"));
        signal.AddTag("Test");
        signal.AddTag("TEST");
        Assert.True(signal.ContainsTag("test"));
        Assert.Equal(new[] { "Test" }, signal.GetTags());
    }

    [Fact]
    public void EntryNullTagsCanBeAdded()
    {
        var entry = new SignalEntry { Tags = null! };
        Assert.Empty(entry.Tags);
        Assert.False(entry.ContainsTag("test"));
        entry.AddTag("Test");
        entry.AddTag("TEST");
        Assert.True(entry.ContainsTag("test"));
        Assert.Single(entry.Tags);
        Assert.Equal(new[] { "Test" }, ((IDictionary)entry.Meta)["Tags"]);
    }

    [Fact]
    public void NullTagsRoundTripBothSerializersAndFilteredMerge()
    {
        var signal = Signal.Start("x").LogWarning("entry");
        signal.Tags = null!;
        signal.Entries[0].Tags = null!;
        var ordinary = Signal.FromJson(signal.ToJson());
        Assert.Empty(ordinary.Tags);
        Assert.Empty(ordinary.Entries[0].Tags);
        var restored = Signal.FromJson(signal.ToGraphJson());
        Assert.Empty(restored.Tags);
        Assert.Empty(restored.Entries[0].Tags);
        var included = Signal.Start("include");
        included.MergeSignal(new[] { signal }, "test", null);
        Assert.Empty(included.Entries);
        var excluded = Signal.Start("exclude");
        excluded.MergeSignal(new[] { signal }, null, "test");
        Assert.Single(excluded.Entries);
        Assert.Same(signal.Entries[0], excluded.Entries[0]);
        signal.Entries[0].AddTag("Test");
        included.MergeSignal(new[] { signal }, "test", null);
        Assert.Single(included.Entries);
        var withTags = Signal.FromJson(signal.ToGraphJson());
        Assert.True(withTags.Entries[0].ContainsTag("test"));
    }

    [Fact]
    public void NullEntriesUseSameEmptyCollectionPolicy()
    {
        var signal = Signal.Start("x");
        signal.Entries = null!;
        Assert.Empty(signal.GetEntries());
        Assert.Same(signal, signal.LogInformation("new"));
        Assert.Single(signal.GetEntries());
        signal.Entries = null!;
        Assert.Empty(Signal.FromJson(signal.ToJson()).Entries);
        Assert.Empty(Signal.FromJson(signal.ToGraphJson()).Entries);
    }

    [Theory]
    [InlineData("{\"Level\":\"Critical\"}")]
    [InlineData("123")]
    [InlineData("true")]
    [InlineData("\"entry\"")]
    [InlineData("[null]")]
    [InlineData("[1]")]
    [InlineData("[\"entry\"]")]
    [InlineData("[[]]")]
    [InlineData("[{}]")]
    [InlineData("[{\"Level\":32}]")]
    [InlineData("[{\"Level\":\"Retry\"}]")]
    public void MalformedEntriesMustReject(string entries)
    {
        Assert.ThrowsAny<JsonException>(() =>
            Signal.FromJson("{\"Level\":\"Information\",\"Entries\":" + entries + "}")
        );
    }

    [Theory]
    [InlineData("{\"Level\":\"Information\"}")]
    [InlineData("{\"Level\":\"Information\",\"Entries\":null}")]
    [InlineData("{\"Level\":\"Information\",\"Entries\":[]}")]
    public void OmittedNullAndEmptyEntriesMeanNoFeedback(string json)
    {
        Assert.Empty(Signal.FromJson(json).Entries);
    }

    [Fact]
    public void NestedSignalDtoAlsoRejectsMalformedEntries()
    {
        var root = Signal.Start("root");
        root.Jacket = Signal.Start("nested");
        var json = JObject.Parse(root.ToJson());
        json["Jacket"]!["value"]!["Entries"] = new JObject { ["Level"] = "Critical" };
        Assert.ThrowsAny<JsonException>(() => Signal.FromJson(json.ToString()));
    }
}
