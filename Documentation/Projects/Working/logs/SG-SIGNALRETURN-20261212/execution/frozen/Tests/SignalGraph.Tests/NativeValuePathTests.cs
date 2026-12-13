using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using Microsoft.Extensions.Logging;
using SignalGraph;

namespace SignalGraph.Tests;

[CollectionDefinition("Path logger", DisableParallelization = true)]
public class PathLoggerCollection { }

[Collection("Path logger")]
public class NativeValuePathTests
{
    public sealed class CountedFilterHost
    {
        public int ParentReads, FlagReads, BrokenReads;
        public object Parent { get { ParentReads++; return ValueData.NewDictionary(); } }
        public object Flag { get { FlagReads++; return true; } }
        public object Broken { get { BrokenReads++; throw new InvalidOperationException("getter failed"); } }
    }

    public sealed class ThrowingRowsHost
    {
        public object Rows => throw new InvalidOperationException("Rows getter failed");
    }

    sealed class ThrowingRows : IEnumerable
    {
        public IEnumerator GetEnumerator() => throw new InvalidOperationException("Rows enumeration failed");
    }

    [Fact]
    public void MissingFilterArraysRetainVisitedEarlierCandidatesWithoutDiagnostics()
    {
        var old = Signal.Logger; var logger = new Capture(); Signal.Logger = logger;
        try
        {
            var root = ValueData.Dictionary("Flag", true);
            var result = SignalPath.Resolve(source: root,
                path: " Rows[Id='x'].Flag , 'Flag' , Later[Id='y'] ",
                defaultValue: false, missingSeverity: SignalLevel.Critical);
            Assert.Equal(PathResolutionStatus.Found, result.PathOutcome!.ResolutionStatus); Assert.Equal(true, result.Result);
            var context = Assert.Single(result.PathOutcome!.MissingFilterArrays);
            Assert.Equal("Rows[Id='x'].Flag", context.CandidatePath);
            Assert.Equal("Rows[Id='x']", context.Segment); Assert.Equal("Rows", context.ArrayKey);
            Assert.Equal(true, result.Result);
            Assert.Empty(result.Entries); Assert.Empty(logger.Events);
            var ordinary = SignalPath.Resolve(source: root, path: "Missing,'Flag'", missingSeverity: SignalLevel.Critical);
            Assert.Equal(true, ordinary.Result); Assert.Empty(ordinary.PathOutcome!.MissingFilterArrays);
            var stopped = SignalPath.Resolve(source: root, path: "'Flag',Rows[Id='x']", missingSeverity: SignalLevel.Critical);
            Assert.Equal(true, stopped.Result); Assert.Empty(stopped.PathOutcome!.MissingFilterArrays);
            var missing = SignalPath.Resolve(source: root, path: "Rows[Id='x'].Flag",
                defaultValue: false, missingSeverity: SignalLevel.Warning);
            Assert.Equal(PathResolutionStatus.Defaulted, missing.PathOutcome!.ResolutionStatus); Assert.Equal(false, missing.Result);
            Assert.Single(missing.PathOutcome!.MissingFilterArrays);
            Assert.Equal(SignalLevel.Warning, Assert.Single(missing.Entries).Level); Assert.Single(logger.Events);
        }
        finally { Signal.Logger = old; }
    }

    [Fact]
    public void MissingFilterArraysAreImmutableOrderedOccurrenceSnapshots()
    {
        var result = SignalPath.Resolve(source: ValueData.Dictionary("Flag", true),
            path: "Rows[Id='x']^/r,Other[Id='y'],Rows[Id='x'],'Flag'");
        Assert.Equal(new[] { "Rows", "Other", "Rows" }, result.PathOutcome!.MissingFilterArrays.Select(c => c.ArrayKey));
        Assert.Equal("Rows[Id='x']^/r", result.PathOutcome!.MissingFilterArrays[0].CandidatePath);
        Assert.Equal("Rows[Id='x']", result.PathOutcome!.MissingFilterArrays[0].Segment);
        Assert.NotSame(result.PathOutcome!.MissingFilterArrays[0], result.PathOutcome!.MissingFilterArrays[2]);
        var list = Assert.IsAssignableFrom<IList<MissingFilterArrayContext>>(result.PathOutcome!.MissingFilterArrays);
        Assert.True(list.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => list.Add(list[0]));
        Assert.Throws<NotSupportedException>(() => list[0] = list[1]);
        Assert.True(typeof(MissingFilterArrayContext).IsSealed);
        Assert.Empty(typeof(MissingFilterArrayContext).GetConstructors());
        Assert.All(typeof(MissingFilterArrayContext).GetProperties(), property =>
        { Assert.Equal(typeof(string), property.PropertyType); Assert.Null(property.SetMethod); });
    }

    [Fact]
    public void OnlyActuallyAbsentVisitedFilterArrayMembersProduceContexts()
    {
        var absent = SignalPath.Resolve(source: ValueData.NewDictionary(), path: "Rows[Id='x'].Flag");
        Assert.Equal(PathResolutionStatus.Missing, absent.PathOutcome!.ResolutionStatus); Assert.Single(absent.PathOutcome!.MissingFilterArrays);
        foreach (var fallback in new object?[] { false, null })
        {
            var defaulted = SignalPath.Resolve(source: ValueData.Dictionary("Flag", false), path: "Rows[Id='x'].Flag",
                defaultValue: fallback);
            Assert.Equal(fallback == null ? PathResolutionStatus.Missing : PathResolutionStatus.Defaulted, defaulted.PathOutcome!.ResolutionStatus); Assert.Equal(fallback, defaulted.Result);
            Assert.Single(defaulted.PathOutcome!.MissingFilterArrays);
            Assert.Equal(SignalLevel.Critical, Assert.Single(defaulted.Entries).Level);
        }
        foreach (var rows in new object?[] { null, Array.Empty<object>(), new[] { ValueData.Dictionary("Id", "other") } })
        {
            var result = SignalPath.Resolve(source: ValueData.Dictionary("Rows", rows), path: "Rows[Id='x'].Flag",
                defaultValue: false);
            Assert.Equal(PathResolutionStatus.Defaulted, result.PathOutcome!.ResolutionStatus); Assert.Equal(false, result.Result);
            Assert.Empty(result.PathOutcome!.MissingFilterArrays);
            Assert.Equal(SignalLevel.Critical, Assert.Single(result.Entries).Level);
        }
        foreach (var path in new[] { "Absent.Rows[Id='x']", "Null.Rows[Id='x']", "Rows[0]", "\"Rows[Id='x']\"", "Ordinary" })
        {
            var result = SignalPath.Resolve(source: ValueData.Dictionary("Null", null), path: path);
            Assert.Equal(PathResolutionStatus.Missing, result.PathOutcome!.ResolutionStatus);
            Assert.Empty(result.PathOutcome!.MissingFilterArrays);
            Assert.Equal(SignalLevel.Critical, Assert.Single(result.Entries).Level);
        }
    }

    [Fact]
    public void FoundNullStopsBeforeUnvisitedMissingFiltersWithoutApplyingDefault()
    {
        var result = SignalPath.Resolve(source: ValueData.Dictionary("Flag", null),
            path: "'Flag',Rows[Id='x']", defaultValue: true);
        Assert.Equal(PathResolutionStatus.Found, result.PathOutcome!.ResolutionStatus); Assert.Null(result.Result);
        Assert.Empty(result.PathOutcome!.MissingFilterArrays); Assert.Empty(result.Entries);
        Assert.Null(result.Result);
    }

    [Fact]
    public void ParsedTraversalRecordsMissingArraysWithoutRereadingParents()
    {
        var host = new CountedFilterHost();
        var result = SignalPath.Resolve(source: host, path: "Parent.Rows[Id='x'].Flag,'Flag'");
        Assert.Equal(PathResolutionStatus.Found, result.PathOutcome!.ResolutionStatus); Assert.Equal(true, result.Result);
        Assert.Single(result.PathOutcome!.MissingFilterArrays);
        Assert.Equal(1, host.ParentReads); Assert.Equal(1, host.FlagReads); Assert.Equal(0, host.BrokenReads);
        host = new CountedFilterHost();
        var invalid = SignalPath.Resolve(source: host, path: "Parent.Rows[Id='x'].Flag,'Flag',Later[bad]");
        Assert.Equal(PathResolutionStatus.InvalidPath, invalid.PathOutcome!.ResolutionStatus); Assert.Empty(invalid.PathOutcome!.MissingFilterArrays);
        Assert.Single(invalid.Entries);
        Assert.Equal(0, host.ParentReads); Assert.Equal(0, host.FlagReads);
    }

    [Fact]
    public void AccessFailureRetainsPriorContextsWithoutInventingFailedOrLaterOccurrences()
    {
        var host = new CountedFilterHost();
        var result = SignalPath.Resolve(source: host, path: "Parent.Rows[Id='x'].Flag,Broken,'Flag',Later[Id='y']",
            defaultValue: true);
        Assert.Equal(PathResolutionStatus.AccessFailure, result.PathOutcome!.ResolutionStatus); Assert.Null(result.Result);
        Assert.Null(result.Result);
        var context = Assert.Single(result.PathOutcome!.MissingFilterArrays); Assert.Equal("Rows", context.ArrayKey);
        Assert.Equal(1, host.ParentReads); Assert.Equal(1, host.BrokenReads); Assert.Equal(0, host.FlagReads);
        Assert.Equal(SignalLevel.Critical, Assert.Single(result.Entries).Level);
        foreach (var source in new[] { (object)new ThrowingRowsHost(), ValueData.Dictionary("Rows", 7), ValueData.Dictionary("Rows", new ThrowingRows()) })
        {
            var failed = SignalPath.Resolve(source: source, path: "Rows[Id='x'],Other[Id='y']");
            Assert.Equal(PathResolutionStatus.AccessFailure, failed.PathOutcome!.ResolutionStatus);
            Assert.Empty(failed.PathOutcome!.MissingFilterArrays); Assert.Single(failed.Entries);
        }
    }

    public sealed class Host
    {
        public object? Value { get; set; }
        public string GetLabel() => "label";
        public object Broken => throw new InvalidOperationException("getter failed");
    }

    public sealed class PartialHost
    {
        object? value;
        public object? Value { get => value; set { this.value = value; throw new InvalidOperationException("after write"); } }
    }

    [Fact]
    public void FailedPocoSetterReportsResidualWriteAndExactMemberAccessRetainsNull()
    {
        var host = new PartialHost();
        var failed = SignalPath.Set(source: host, path: "Value", value: 7);
        Assert.Equal(PathMutationStatus.AccessFailure, failed.PathOutcome!.MutationStatus);
        Assert.True(failed.PathOutcome!.Changed!.Value); Assert.Equal(7, host.Value);
        var root = ValueData.Dictionary("a.b", null);
        Assert.True(PathMembers.TryGet(source: root, key: "a.b", value: out var value)); Assert.Null(value);
        PathMembers.Set(source: root, key: "a.b", value: false);
        Assert.True(PathMembers.TryGet(source: root, key: "A.B", value: out value)); Assert.Equal(false, value);
        Assert.False(PathMembers.TryGet(source: root, key: "a", value: out _));
        var getterError = Assert.Throws<System.Reflection.TargetInvocationException>(() => PathMembers.TryGet(source: new Host(), key: "Broken", value: out _));
        Assert.IsType<InvalidOperationException>(getterError.InnerException);
    }

    [Fact]
    public void NullMissingEmptyAndAlternativesRemainDistinct()
    {
        var root = (IDictionary)ValueData.Dictionary("Null", null, "False", false, "Zero", 0, "Empty", "", "Items", Array.Empty<object>());
        foreach (var key in new[] { "Null", "False", "Zero", "Empty", "Items" })
        {
            var found = SignalPath.Resolve(source: root, path: key, defaultValue: "fallback");
            Assert.Equal(PathResolutionStatus.Found, found.PathOutcome!.ResolutionStatus);
            Assert.Same(root[key], found.Result);
            Assert.Empty(found.Entries);
        }
        Assert.Equal(PathResolutionStatus.Missing, SignalPath.Resolve(source: root, path: "Missing").PathOutcome!.ResolutionStatus);
        Assert.Equal(PathResolutionStatus.Missing, SignalPath.Resolve(source: root, path: "Missing", defaultValue: null).PathOutcome!.ResolutionStatus);
        Assert.Equal("fallback", SignalPath.Resolve(source: root, path: "Missing", defaultValue: "fallback").Result);
        Assert.Null(SignalPath.Resolve(source: root, path: "Null,False").Result);
        Assert.Equal(PathResolutionStatus.Missing, SignalPath.Resolve(source: root, path: "Null.Child").PathOutcome!.ResolutionStatus);
        Assert.Same(root, SignalPath.Resolve(source: root, path: "").Result);
        Assert.Equal(PathResolutionStatus.Found, SignalPath.Resolve(source: null!, path: "").PathOutcome!.ResolutionStatus);
    }

    [Theory]
    [InlineData(null)] [InlineData("a..b")] [InlineData("'unclosed")] [InlineData("Zero,")]
    [InlineData("Zero,Rows[bad]")] [InlineData("Rows[-1]")] [InlineData("Zero,x^/[")]
    [InlineData("Zero,x^r..v")]
    public void EntireSyntaxIsValidatedBeforeDefaultsOrAlternatives(string? path)
    {
        var result = SignalPath.Resolve(source: ValueData.Dictionary("Zero", 0), path: path!, defaultValue: false);
        Assert.Equal(PathResolutionStatus.InvalidPath, result.PathOutcome!.ResolutionStatus);
        Assert.Null(result.Result);
        Assert.Equal(SignalLevel.Critical, Assert.Single(result.Entries).Level);
    }

    [Fact]
    public void AccessFailureTerminatesAlternativesAndCannotDefault()
    {
        var host = new Host { Value = "later" };
        var lookup = SignalPath.Resolve(source: host, path: "Broken,Value", defaultValue: "default", missingSeverity: SignalLevel.Warning);
        Assert.Equal(PathResolutionStatus.AccessFailure, lookup.PathOutcome!.ResolutionStatus);
        Assert.Null(lookup.Result);
        Assert.Null(lookup.Result);
        Assert.NotNull(Assert.Single(lookup.Entries).Exception);
        Assert.Equal(PathResolutionStatus.AccessFailure, SignalPath.Resolve(source: ValueData.Dictionary("Xml", "<broken"), path: "Xml^/r").PathOutcome!.ResolutionStatus);
        Assert.Throws<ArgumentException>(() => SignalPath.Resolve(source: host, path: "Value", missingSeverity: (SignalLevel)99));
        Assert.Throws<ArgumentException>(() => SignalPath.Remove(source: host, path: "Value", missingSeverity: (SignalLevel)99));
    }

    sealed class Capture : ILogger
    {
        public readonly List<(LogLevel Level, Exception? Error)> Events = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> formatter) => Events.Add((level,error));
    }

    [Fact]
    public void MissingDiagnosticsAndAccessorsPreserveExactlyOneEntryAndEmission()
    {
        var old = Signal.Logger; var logger = new Capture(); Signal.Logger = logger;
        try
        {
            foreach (var level in Enum.GetValues<SignalLevel>())
            foreach (bool supplied in new[] { false, true })
            {
                logger.Events.Clear();
                var owner = Signal.Start("owner");
                var result = SignalPath.Resolve(source: ValueData.NewDictionary(), path: "Missing,AlsoMissing",
                    defaultValue: supplied ? (object)0 : null, missingSeverity: level, signalTags: new[] { "path-test" });
                var entry = Assert.Single(result.Entries);
                Assert.Equal(level == SignalLevel.Unspecified ? SignalLevel.Critical : level, entry.Level);
                Assert.True(entry.ContainsTag("path-test"));
                owner.MergeSignal(result).MergeSignal(result);
                Assert.Same(entry, Assert.Single(owner.Entries)); Assert.Single(logger.Events);
                Assert.Same(result, entry.Signal);
                Assert.Equal(supplied ? (object)0 : null, result.Result);
                Assert.Equal(entry.Level == SignalLevel.Critical, owner.Failure());
            }
        }
        finally { Signal.Logger = old; }
    }

    [Fact]
    public void QuotingSymbolsListsFiltersAndXmlPreserveCanonicalShapes()
    {
        var signal = Signal.Start("live");
        Assert.Same(signal, SignalPath.Resolve(source: signal, path: "$").Result);
        var root = (IDictionary)ValueData.Dictionary("a.b", ValueData.Dictionary("it's", signal), "@", null);
        Assert.Same(signal, SignalPath.Resolve(source: root, path: "'a.b'.'it''s'").Result);
        Assert.Equal(PathResolutionStatus.Found, SignalPath.Resolve(source: root, path: "'@'").PathOutcome!.ResolutionStatus);
        Assert.Equal("Grid", PathSyntax.Symbol("#"));
        Assert.Throws<FormatException>(() => PathSyntax.Symbol("|"));
        var first = ValueData.Dictionary("Name", "Alpha", "Code", "A1");
        var second = ValueData.Dictionary("Name", "Beta", "Code", "b2");
        root["Rows"] = new[] { first, second };
        foreach (var path in new[] { "Rows.0", "Rows.alpha" }) Assert.Same(first, SignalPath.Resolve(source: root, path: path).Result);
        foreach (var path in new[] { "Rows[1]", "Rows.Code='b2'" }) Assert.Same(second, SignalPath.Resolve(source: root, path: path).Result);
        Assert.Equal(2, SignalPath.Resolve(source: root, path: "Rows.'Length'").Result);
        Assert.Equal(2, SignalPath.Resolve(source: root, path: "Rows.Count").Result);
        Assert.Same(first, Assert.Single(Assert.IsType<List<object>>(SignalPath.Resolve(source: root, path: "Rows[Code~=i'a?']").Result)));
        Assert.Equal(PathResolutionStatus.Missing, SignalPath.Resolve(source: root, path: "Rows[Code~='a*']").PathOutcome!.ResolutionStatus);
        root["Rows[1]"] = "literal";
        Assert.Equal("literal", SignalPath.Resolve(source: root, path: "'Rows[1]'").Result);
        var prior = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            root["Rows"] = new[] { ValueData.Dictionary("Name", 1.5m) };
            Assert.Single(Assert.IsType<List<object>>(SignalPath.Resolve(source: root, path: "Rows[Name='1.5']").Result));
            Assert.Same(((object[])root["Rows"]!)[0], SignalPath.Resolve(source: root, path: "Rows.Name='1.5'").Result);
        }
        finally { CultureInfo.CurrentCulture = prior; }
        root["Xml"] = "<root><row id='a'>one</row><row id='b'>two</row></root>";
        Assert.Equal("b", SignalPath.Resolve(source: root, path: "Xml^/root/row[@id='b']/@id").Result);
        Assert.Equal("a", SignalPath.Resolve(source: root, path: "Xml^.root.row[id=a].@id").Result);
        Assert.Equal(PathResolutionStatus.Missing, SignalPath.Resolve(source: root, path: "Xml^/absent").PathOutcome!.ResolutionStatus);
    }

    [Fact]
    public void SetPoliciesDistinguishPresenceAndParentCreation()
    {
        var root = ValueData.NewDictionary();
        Assert.Equal(PathMutationStatus.Added, SignalPath.Set(source: root, path: "Parent.'a.b'", value: 3).PathOutcome!.MutationStatus);
        Assert.IsType<OrderedDictionary>(root["Parent"]);
        Assert.Equal(PathMutationStatus.Replaced, SignalPath.Set(source: root, path: "Parent.'a.b'", value: 4, noReplace: false).PathOutcome!.MutationStatus);
        foreach (var value in new object?[] { null, false, 0, "", Array.Empty<object>() })
        {
            root["Exists"] = value;
            var conflict = SignalPath.Set(source: root, path: "Exists", value: 9, noReplace: true);
            Assert.Equal(PathMutationStatus.Conflict, conflict.PathOutcome!.MutationStatus); Assert.False(conflict.PathOutcome!.Changed!.Value); Assert.Same(value, root["Exists"]);
            Assert.True(conflict.Failure());
        }
        Assert.Equal(PathMutationStatus.Added, SignalPath.Set(source: root, path: "New", value: null!, noReplace: true).PathOutcome!.MutationStatus);
        foreach (var value in new object?[] { null, 0, "scalar" })
        {
            root["Parent"] = value;
            Assert.Equal(PathMutationStatus.AccessFailure, SignalPath.Set(source: root, path: "Parent.Child", value: 2).PathOutcome!.MutationStatus);
            Assert.Same(value, root["Parent"]);
            Assert.Equal(value == null ? PathMutationStatus.UnchangedMissing : PathMutationStatus.AccessFailure,
                SignalPath.Remove(source: root, path: "Parent.Child").PathOutcome!.MutationStatus);
        }
        Assert.Equal(PathMutationStatus.AccessFailure, SignalPath.Set(source: root, path: "Missing.Child", value: 2, createParents: false).PathOutcome!.MutationStatus);
        Assert.False(root.Contains("Missing"));
        var list = new ArrayList { 1, 2 };
        Assert.Equal(PathMutationStatus.Replaced, SignalPath.Set(source: list, path: "1", value: 9).PathOutcome!.MutationStatus);
        Assert.Equal(PathMutationStatus.AccessFailure, SignalPath.Set(source: list, path: "2", value: 0).PathOutcome!.MutationStatus);
        Assert.Equal(new object[] { 1, 9 }, list.Cast<object>().ToArray());
        var host = new Host();
        Assert.False(SignalPath.Set(source: host, path: "Value", value: 7).Failure());
        Assert.Equal(7, SignalPath.Resolve(source: host, path: "Value").Result);
        Assert.Equal("label", SignalPath.Resolve(source: host, path: "Label").Result);
        var subject = Signal.Start("subject");
        subject.CreateGraph();
        var payload = ValueData.NewDictionary();
        Assert.False(SignalPath.Set(source: subject, path: "*.#.Child", value: payload).Failure());
        Assert.Same(payload, SignalPath.Resolve(source: subject, path: "*.#.Child.@").Result);
    }

    [Theory]
    [InlineData(7)] [InlineData("scalar")]
    public void FacadeScalarParentsFailAtEveryDepth(object scalar)
    {
        foreach (var path in new[] { "Scalar.Child", "Scalar.Child.Leaf" })
        {
            var root = (IDictionary)ValueData.Dictionary("Scalar", scalar, "Keep", 13);
            Func<Signal>[] operations =
            {
                () => SignalPath.Remove(source: root, path: path),
                () => SignalPath.Set(source: root, path: path, value: 5),
                () => SignalPath.Append(source: root, path: path, value: ValueData.Dictionary("X", 5)),
                () => SignalPath.Move(source: root, sourcePath: path, destinationPath: "Target"),
                () => SignalPath.Move(source: root, sourcePath: "Keep", destinationPath: path),
            };
            foreach (var operation in operations)
            {
                var result = operation();
                Assert.Equal(PathMutationStatus.AccessFailure, result.PathOutcome!.MutationStatus);
                Assert.False(result.PathOutcome!.Changed!.Value);
                var entry = Assert.Single(result.Entries);
                Assert.Equal(SignalLevel.Critical, entry.Level);
                var owner = Signal.Start("owner");
                owner.MergeSignal(result); Assert.True(owner.Failure());
                Assert.Same(entry, Assert.Single(owner.Entries));
                Assert.Same(scalar, root["Scalar"]); Assert.Equal(13, root["Keep"]); Assert.Equal(2, root.Count);
            }
        }
    }

    [Fact]
    public void MissingAndNullRemovalParentsAreCriticalWithoutChangingAtEveryDepth()
    {
        var root = ValueData.Dictionary("Null", null);
        foreach (var path in new[] { "Absent.Child", "Absent.Child.Leaf", "Null.Child", "Null.Child.Leaf" })
        {
            var result = SignalPath.Remove(source: root, path: path);
            Assert.Equal(PathMutationStatus.UnchangedMissing, result.PathOutcome!.MutationStatus);
            Assert.False(result.PathOutcome!.Changed!.Value); Assert.Equal(SignalLevel.Critical, Assert.Single(result.Entries).Level);
            Assert.True(result.Failure());
        }
    }

    [Theory]
    [InlineData("A,B")] [InlineData("A[Name='x']")] [InlineData("A^/r")] [InlineData("A..B")]
    public void ComplexMutationTargetsNeverWrite(string path)
    {
        var root = (IDictionary)ValueData.Dictionary("A", 1);
        Assert.Equal(PathMutationStatus.InvalidPath, SignalPath.Set(source: root, path: path, value: 8).PathOutcome!.MutationStatus);
        Assert.Equal(1, root["A"]); Assert.Single(root);
    }

    [Fact]
    public void RemoveAppendAndMoveUseTheExistingJournalAndIdentity()
    {
        var root = (IDictionary)ValueData.Dictionary("Null", null, "Config", ValueData.Dictionary("A", 1));
        Assert.Equal(PathMutationStatus.Removed, SignalPath.Remove(source: root, path: "Null").PathOutcome!.MutationStatus);
        Assert.Equal(PathMutationStatus.UnchangedMissing, SignalPath.Remove(source: root, path: "Missing.Child").PathOutcome!.MutationStatus);
        root["Null"] = null;
        Assert.Equal(PathMutationStatus.UnchangedMissing, SignalPath.Remove(source: root, path: "Null.Child").PathOutcome!.MutationStatus);
        var warning = SignalPath.Remove(source: root, path: "Absent", missingSeverity: SignalLevel.Warning);
        Assert.False(warning.PathOutcome!.Changed!.Value); var owner = Signal.Start("owner"); owner.MergeSignal(warning);
        Assert.Same(Assert.Single(warning.Entries), Assert.Single(owner.Entries));
        var config = root["Config"];
        Assert.Equal(PathMutationStatus.Appended, SignalPath.Append(source: root, path: "Config", value: ValueData.Dictionary("A", 2, "B", 3)).PathOutcome!.MutationStatus);
        Assert.Same(config, root["Config"]); Assert.Equal(2, ((IDictionary)config!)["A"]);
        Assert.Equal(PathMutationStatus.AccessFailure, SignalPath.Append(source: root, path: "Config", value: null!).PathOutcome!.MutationStatus);
        Assert.Equal(PathMutationStatus.Moved, SignalPath.Move(source: root, sourcePath: "Config", destinationPath: "New").PathOutcome!.MutationStatus);
        Assert.Same(config, root["New"]); Assert.False(root.Contains("Config"));
        Assert.Equal(PathMutationStatus.UnchangedSamePath, SignalPath.Move(source: root, sourcePath: "New", destinationPath: "new").PathOutcome!.MutationStatus);
        Assert.Equal(PathMutationStatus.AccessFailure, SignalPath.Move(source: root, sourcePath: "New", destinationPath: "New.Child").PathOutcome!.MutationStatus);
        root["Alias"] = config;
        var reject = SignalPath.Move(source: root, sourcePath: "New", destinationPath: "Alias.Child");
        Assert.Equal(PathMutationStatus.AccessFailure, reject.PathOutcome!.MutationStatus); Assert.False(reject.PathOutcome!.Changed!.Value); Assert.Same(config, root["New"]);
        root["List"] = new ArrayList { 1, 2, 3 };
        Assert.False(SignalPath.Move(source: root, sourcePath: "List.0", destinationPath: "List.2").Failure());
        Assert.Equal(new object[] { 2, 3, 1 }, ((IList)root["List"]!).Cast<object>());
        Assert.False(SignalPath.Remove(source: root, path: "List.1").Failure());
        Assert.Equal(new object[] { 2, 1 }, ((IList)root["List"]!).Cast<object>());
        root["Entry"] = new SignalEntry(Signal.Start("entry-owner"), SignalLevel.Information, "entry");
        var entry = (SignalEntry)root["Entry"]!;
        var rollback = SignalPath.Append(source: root, path: "Entry", value: ValueData.Dictionary("Message", "changed", "Level", "bad"));
        Assert.Equal(PathMutationStatus.AccessFailure, rollback.PathOutcome!.MutationStatus); Assert.False(rollback.PathOutcome!.Changed!.Value); Assert.Equal("entry", entry.Message);
        var moveRollback = SignalPath.Move(source: root, sourcePath: "New", destinationPath: "Entry.Level");
        Assert.Equal(PathMutationStatus.AccessFailure, moveRollback.PathOutcome!.MutationStatus); Assert.False(moveRollback.PathOutcome!.Changed!.Value);
        Assert.Same(config, root["New"]); Assert.Equal(SignalLevel.Information, entry.Level);
    }
}
