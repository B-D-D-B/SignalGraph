using System.Collections;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using SignalGraph;

namespace SignalGraph.Tests;

[Collection("Path logger")]
public class CanonicalSignalReturnTests
{
    sealed class Sink : ILogger
    {
        public int Count;
        public IDisposable? BeginScope<TState>(TState value) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState value, Exception? error, Func<TState, Exception?, string> format) => Count++;
    }
    sealed class EqualEntry : SignalEntry
    {
        public override bool Equals(object? obj) => obj is EqualEntry;
        public override int GetHashCode() => 1;
    }
    sealed class CountedItem
    {
        public int Reads;
        public string Name { get { Reads++; return "later"; } }
    }
    sealed class InjectionParentPlan
    {
        public int Reads;
        public string TargetWirePath { get { Reads++; return ""; } }
    }
    sealed class InjectionTarget
    {
        public int Reads;
        public Graph Graph = new Graph();
        public Graph Pointer { get { Reads++; return Graph; } }
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData(" ")]
    public void InjectionRejectsBlankIdentifierBeforeParentOrTargetRead(string? id)
    {
        var parentPlan = new InjectionParentPlan(); var target = new InjectionTarget();
        target.Graph.Grid[""] = Signal.Start("empty-key-target");
        var plan = ValueData.Dictionary("TargetWirePath", "Value", "TargetIdentifierWirePath", "Id");
        var result = GraphUtilities.ResolveGraphPlanInjectionContext(parentPlan, plan, Array.Empty<object>(),
            Signal.Start("context"), target, ValueData.Dictionary("Id", id));
        Assert.True(result.Failure()); Assert.Null(result.Result);
        var entry = Assert.Single(result.Entries);
        Assert.Same(result, entry.Signal); Assert.Equal("Missing identifier.", entry.Message);
        Assert.Equal(SignalLevel.Critical, entry.Level);
        Assert.Equal(0, parentPlan.Reads); Assert.Equal(0, target.Reads);
    }

    [Fact]
    public void InjectionValidIdentifierRetainsTargetAndPath()
    {
        var parentPlan = new InjectionParentPlan(); var target = new InjectionTarget();
        var node = Signal.Start("valid-target"); target.Graph.Grid["valid"] = node;
        var result = GraphUtilities.ResolveGraphPlanInjectionContext(parentPlan,
            ValueData.Dictionary("TargetWirePath", "Value", "TargetIdentifierWirePath", "Id"),
            Array.Empty<object>(), Signal.Start("context"), target, ValueData.Dictionary("Id", "valid"));
        Assert.False(result.Failure()); Assert.Empty(result.Entries);
        var context = Assert.IsType<InjectionContext>(result.Result);
        Assert.Same(node, context.TargetSignal); Assert.Equal("*.#.'valid'.Value", context.FullTargetPath);
        Assert.Equal(1, parentPlan.Reads); Assert.Equal(1, target.Reads);
    }

    [Fact]
    public void PublicContractIsCanonicalAndAttachmentIsReadOnlyRuntimeData()
    {
        foreach (var name in new[] { "Resolve", "Set", "Remove", "Append", "Move" })
            Assert.Equal(typeof(Signal), typeof(SignalPath).GetMethod(name)!.ReturnType);
        foreach (var name in new[] { "PathDefault", "PathResolution", "PathMutation", "PathOperationException" })
            Assert.Null(typeof(Signal).Assembly.GetType("SignalGraph." + name));
        var property = typeof(Signal).GetProperty("PathOutcome")!;
        Assert.Null(property.SetMethod);
        Assert.NotNull(property.GetCustomAttributes(typeof(JsonIgnoreAttribute), true).Single());
        Assert.Null(typeof(ISignal).GetProperty("PathOutcome"));
        Assert.All(typeof(PathOutcomeData).GetProperties(), p => Assert.Null(p.SetMethod));
        Assert.Null(Signal.Start("ordinary").PathOutcome);
    }

    [Fact]
    public void NullIsNoDefaultWhileFalseZeroAndEmptyDefaultsRetainTheirIdentity()
    {
        var source = ValueData.Dictionary("Null", null);
        foreach (var fallback in new object?[] { null, false, 0, "", Array.Empty<object>() })
        {
            var absent = SignalPath.Resolve(source, "Absent", defaultValue: fallback, missingSeverity: SignalLevel.Information);
            Assert.Equal(fallback == null ? PathResolutionStatus.Missing : PathResolutionStatus.Defaulted, absent.PathOutcome!.ResolutionStatus);
            Assert.Same(fallback, absent.Result);
            Assert.Null(absent.PathOutcome.MutationStatus); Assert.Null(absent.PathOutcome.Changed);
            var present = SignalPath.Resolve(source, "Null,Absent", defaultValue: fallback);
            Assert.Equal(PathResolutionStatus.Found, present.PathOutcome!.ResolutionStatus);
            Assert.Null(present.Result); Assert.Empty(present.Entries);
        }
        Assert.Equal(PathResolutionStatus.Missing, SignalPath.Resolve(source, "Absent").PathOutcome!.ResolutionStatus);
    }

    [Fact]
    public void OriginalEntriesSurviveRepeatedAndDiamondMergeWithoutLoggingAgain()
    {
        var previous = Signal.Logger; var sink = new Sink(); Signal.Logger = sink;
        try
        {
            var context = new object(); var failure = new InvalidOperationException("original");
            var child = Signal.Start("child", context).LogCritical("original", new[] { "tag" }, failure);
            var entry = Assert.Single(child.Entries);
            var left = Signal.Start("left").MergeSignal(child);
            var right = Signal.Start("right").MergeSignal(child);
            var outer = Signal.Start("outer").MergeSignal(left, right, child).MergeSignal(child);
            Assert.Same(entry, Assert.Single(outer.Entries)); Assert.Same(child, entry.Signal);
            Assert.Same(context, entry.Signal.ReversePointer); Assert.Same(failure, entry.Exception);
            Assert.Equal(1, sink.Count); Assert.True(outer.Failure());
            var path = SignalPath.Resolve(ValueData.NewDictionary(), "Missing", missingSeverity: SignalLevel.Information);
            outer.MergeSignal(path); Assert.Null(outer.PathOutcome); Assert.Null(outer.Result);
        }
        finally { Signal.Logger = previous; }
    }

    [Fact]
    public void EqualButDistinctEntriesAreBothRetained()
    {
        var child = Signal.Start("child");
        var first = new EqualEntry { Signal = child, Message = "same" };
        var second = new EqualEntry { Signal = child, Message = "same" };
        child.Entries.Add(first); child.Entries.Add(second);
        var owner = Signal.Start("owner").MergeSignal(child).MergeSignal(child);
        Assert.Equal(2, owner.Entries.Count); Assert.Same(first, owner.Entries[0]); Assert.Same(second, owner.Entries[1]);
    }

    [Fact]
    public void FailedRequiredGraphLookupStopsBeforeLaterNodeGetter()
    {
        var later = new CountedItem(); var item = Signal.Start("item");
        item.Result = new object[] { ValueData.NewDictionary(), later };
        var result = GraphUtilities.ResolveGraphForJsonArray(Signal.Start("conduction"), ValueData.Dictionary("NamePath", "Name"), item, "@");
        Assert.True(result.Failure()); Assert.Null(result.Result); Assert.Equal(0, later.Reads);
        Assert.Equal("SignalPath.Resolve", Assert.Single(result.Entries).Signal.Name);
    }

    [Fact]
    public void OutcomeIsOmittedFromSupportedProjectionsAndNotInherited()
    {
        var path = SignalPath.Resolve(ValueData.Dictionary("Value", false), "Value");
        Assert.DoesNotContain("PathOutcome", path.ToJson(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PathOutcome", path.ToGraphJson(), StringComparison.OrdinalIgnoreCase);
        Assert.Null(Signal.FromJson(path.ToJson()).PathOutcome);
        Assert.Null(Signal.Start("parent").MergeSignal(path).PathOutcome);
        var source = ValueData.NewDictionary(); var mutation = SignalPath.Set(source, "Value", null);
        Assert.Same(source, mutation.Result); Assert.Equal(PathMutationStatus.Added, mutation.PathOutcome!.MutationStatus);
        Assert.True(mutation.PathOutcome.Changed); Assert.Null(mutation.PathOutcome.ResolutionStatus);
        Assert.Empty(mutation.PathOutcome.MissingFilterArrays);
    }
}
