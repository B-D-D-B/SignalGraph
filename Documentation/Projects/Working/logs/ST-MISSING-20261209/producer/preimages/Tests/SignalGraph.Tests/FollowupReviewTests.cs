using System.Collections;
using SignalGraph;

namespace SignalGraph.Tests;

public class FollowupReviewTests
{
    public class CustomSignal : Signal
    {
        public string CustomValue { get; set; } = "custom";
    }

    [Theory]
    [InlineData("Message")]
    [InlineData("CreatedDate")]
    [InlineData("IsReadOnly")]
    [InlineData("Level")]
    [InlineData("ModifiedDate")]
    [InlineData("Tags")]
    [InlineData("Meta")]
    [InlineData("Signal")]
    [InlineData("Exception")]
    public void FailedMoveRestoresEntryScalarsAndReferences(string member)
    {
        var owner = Signal.Start("owner");
        owner.LogCritical("preserve", null, new Exception("preserve"));
        var entry = owner.Entries.Last();
        entry.IsReadOnly = true;
        var root = ValueData.NewDictionary();
        root["entry"] = entry;
        root["list"] = new List<object>();
        var property = typeof(SignalEntry).GetProperty(member)!;
        var original = property.GetValue(entry);
        Assert.True(Mutations.MovePathInDictionary(root, "entry." + member, "list.99").Failure());
        if (original is string || original!.GetType().IsValueType)
            Assert.Equal(original, property.GetValue(entry));
        else
            Assert.Same(original, property.GetValue(entry));
    }

    [Fact]
    public void CustomSubclassMembersAreRejectedBeforeTransactionalWrites()
    {
        var signal = new CustomSignal();
        Assert.True(Mutations.MovePathInDictionary(signal, "CustomValue", "Name").Failure());
        Assert.Equal("custom", signal.CustomValue);
        Assert.Null(signal.Name);
    }

    [Theory]
    [InlineData("Signal")]
    [InlineData("ReversePointer")]
    public void FailedMoveRestoresGraphPropertyReferences(string member)
    {
        var graph = new Graph { ReversePointer = Signal.Start("parent") };
        var root = ValueData.NewDictionary();
        root["graph"] = graph;
        root["list"] = new List<object>();
        var property = typeof(Graph).GetProperty(member)!;
        var original = property.GetValue(graph);
        Assert.True(Mutations.MovePathInDictionary(root, "graph." + member, "list.99").Failure());
        Assert.Same(original, property.GetValue(graph));
    }

    [Fact]
    public void FailedSignalNameMoveRestoresSource()
    {
        var signal = Signal.Start("original");
        var operation = Mutations.MovePathInDictionary(signal, "Name", "Missing.Value");
        Assert.True(operation.Failure());
        Assert.Equal("original", signal.Name);
    }

    [Fact]
    public void BuiltInMemberMovesRemainCaseInsensitive()
    {
        var signal = Signal.Start("original");
        signal.Control = ValueData.NewDictionary();
        Assert.True(Mutations.MovePathInDictionary(signal, "name", "~.renamed").Success());
        Assert.Null(signal.Name);
        Assert.Equal("original", ((IDictionary)signal.Control)["renamed"]);
    }

    [Theory]
    [InlineData("Id")]
    [InlineData("CreatedDate")]
    [InlineData("ModifiedDate")]
    [InlineData("Level")]
    [InlineData("Tags")]
    [InlineData("Entries")]
    [InlineData("Meta")]
    public void FailedMoveRestoresEveryWritableSignalMember(string member)
    {
        var signal = Signal.Start("original");
        signal.Level = SignalLevel.Warning;
        signal.Control = new List<object>();
        signal.AddTag("keep");
        signal.LogInformation("entry");
        var property = typeof(Signal).GetProperty(member)!;
        var original = property.GetValue(signal);
        var operation = Mutations.MovePathInDictionary(signal, member, "~.99");
        Assert.True(operation.Failure());
        if (original is string || original!.GetType().IsValueType)
            Assert.Equal(original, property.GetValue(signal));
        else
            Assert.Same(original, property.GetValue(signal));
    }

    [Fact]
    public void FailedEntryMutationRestoresNullMetadataReference()
    {
        var signal = Signal.Start("entry-owner");
        signal.LogInformation("entry");
        var entry = signal.Entries.Last();
        entry.Meta = null;
        var operation = Mutations.AddPathToDictionary(
            signal,
            "Entries.0.Meta.created",
            1,
            "BadStyle"
        );
        Assert.True(operation.Failure());
        Assert.Null(entry.Meta);
    }

    [Fact]
    public void FailedGraphMutationRestoresSignalReference()
    {
        var graph = new Graph { Signal = null! };
        var operation = Mutations.AddPathToDictionary(graph, "$.@.created", 1, "BadStyle");
        Assert.True(operation.Failure());
        Assert.Null(graph.Signal);
    }

    [Fact]
    public void WritableEntryFieldsAndReferencesRestoreAfterPartialAppend()
    {
        var signal = Signal.Start("entry-owner");
        signal.LogInformation("original");
        var entry = signal.Entries.Last();
        var originalTags = entry.Tags;
        var originalMeta = entry.Meta;
        var originalOwner = entry.Signal;
        var originalDate = entry.CreatedDate;
        var originalException = new Exception("preserve");
        entry.Exception = originalException;
        var incoming = ValueData.NewDictionary();
        incoming["Message"] = "changed";
        incoming["Tags"] = new List<string> { "changed" };
        incoming["Meta"] = ValueData.NewDictionary();
        incoming["Signal"] = Signal.Start("other");
        incoming["CreatedDate"] = DateTime.UtcNow.AddDays(1);
        incoming["Exception"] = new Exception("changed");
        // Version is a Guid; assignment of a string fails after previous writes.
        incoming["Version"] = "incompatible";
        var operation = Mutations.AddPathToDictionary(signal, "Entries.0", incoming, "Append");
        Assert.True(operation.Failure());
        Assert.Equal("original", entry.Message);
        Assert.Same(originalTags, entry.Tags);
        Assert.Same(originalMeta, entry.Meta);
        Assert.Same(originalOwner, entry.Signal);
        Assert.Equal(originalDate, entry.CreatedDate);
        Assert.Same(originalException, entry.Exception);
    }
}
