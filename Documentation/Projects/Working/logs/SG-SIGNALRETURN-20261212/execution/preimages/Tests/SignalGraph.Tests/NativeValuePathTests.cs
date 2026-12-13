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
                defaultValue: PathDefault.Supplied(false), missingSeverity: SignalLevel.Critical);
            Assert.Equal(PathResolutionStatus.Found, result.Status); Assert.Equal(true, result.Value);
            var context = Assert.Single(result.MissingFilterArrays);
            Assert.Equal("Rows[Id='x'].Flag", context.CandidatePath);
            Assert.Equal("Rows[Id='x']", context.Segment); Assert.Equal("Rows", context.ArrayKey);
            Assert.Equal(true, result.GetValueOrThrow());
            Assert.Empty(result.Signal.Entries); Assert.Empty(logger.Events);
            var ordinary = SignalPath.Resolve(source: root, path: "Missing,'Flag'", missingSeverity: SignalLevel.Critical);
            Assert.Equal(true, ordinary.Value); Assert.Empty(ordinary.MissingFilterArrays);
            var stopped = SignalPath.Resolve(source: root, path: "'Flag',Rows[Id='x']", missingSeverity: SignalLevel.Critical);
            Assert.Equal(true, stopped.Value); Assert.Empty(stopped.MissingFilterArrays);
            var missing = SignalPath.Resolve(source: root, path: "Rows[Id='x'].Flag",
                defaultValue: PathDefault.Supplied(false), missingSeverity: SignalLevel.Warning);
            Assert.Equal(PathResolutionStatus.Defaulted, missing.Status); Assert.Equal(false, missing.Value);
            Assert.Single(missing.MissingFilterArrays);
            Assert.Equal(SignalLevel.Warning, Assert.Single(missing.Signal.Entries).Level); Assert.Single(logger.Events);
        }
        finally { Signal.Logger = old; }
    }

    [Fact]
    public void MissingFilterArraysAreImmutableOrderedOccurrenceSnapshots()
    {
        var result = SignalPath.Resolve(source: ValueData.Dictionary("Flag", true),
            path: "Rows[Id='x']^/r,Other[Id='y'],Rows[Id='x'],'Flag'");
        Assert.Equal(new[] { "Rows", "Other", "Rows" }, result.MissingFilterArrays.Select(c => c.ArrayKey));
        Assert.Equal("Rows[Id='x']^/r", result.MissingFilterArrays[0].CandidatePath);
        Assert.Equal("Rows[Id='x']", result.MissingFilterArrays[0].Segment);
        Assert.NotSame(result.MissingFilterArrays[0], result.MissingFilterArrays[2]);
        var list = Assert.IsAssignableFrom<IList<MissingFilterArrayContext>>(result.MissingFilterArrays);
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
        Assert.Equal(PathResolutionStatus.Missing, absent.Status); Assert.Single(absent.MissingFilterArrays);
        foreach (var fallback in new object?[] { false, null })
        {
            var defaulted = SignalPath.Resolve(source: ValueData.Dictionary("Flag", false), path: "Rows[Id='x'].Flag",
                defaultValue: PathDefault.Supplied(fallback));
            Assert.Equal(PathResolutionStatus.Defaulted, defaulted.Status); Assert.Equal(fallback, defaulted.Value);
            Assert.Single(defaulted.MissingFilterArrays);
            Assert.Equal(SignalLevel.Critical, Assert.Single(defaulted.Signal.Entries).Level);
        }
        foreach (var rows in new object?[] { null, Array.Empty<object>(), new[] { ValueData.Dictionary("Id", "other") } })
        {
            var result = SignalPath.Resolve(source: ValueData.Dictionary("Rows", rows), path: "Rows[Id='x'].Flag",
                defaultValue: PathDefault.Supplied(false));
            Assert.Equal(PathResolutionStatus.Defaulted, result.Status); Assert.Equal(false, result.Value);
            Assert.Empty(result.MissingFilterArrays);
            Assert.Equal(SignalLevel.Critical, Assert.Single(result.Signal.Entries).Level);
        }
        foreach (var path in new[] { "Absent.Rows[Id='x']", "Null.Rows[Id='x']", "Rows[0]", "\"Rows[Id='x']\"", "Ordinary" })
        {
            var result = SignalPath.Resolve(source: ValueData.Dictionary("Null", null), path: path);
            Assert.Equal(PathResolutionStatus.Missing, result.Status);
            Assert.Empty(result.MissingFilterArrays);
            Assert.Equal(SignalLevel.Critical, Assert.Single(result.Signal.Entries).Level);
        }
    }

    [Fact]
    public void FoundNullStopsBeforeUnvisitedMissingFiltersWithoutApplyingDefault()
    {
        var result = SignalPath.Resolve(source: ValueData.Dictionary("Flag", null),
            path: "'Flag',Rows[Id='x']", defaultValue: PathDefault.Supplied(true));
        Assert.Equal(PathResolutionStatus.Found, result.Status); Assert.Null(result.Value);
        Assert.Empty(result.MissingFilterArrays); Assert.Empty(result.Signal.Entries);
        Assert.Null(result.GetValueOrThrow());
    }

    [Fact]
    public void ParsedTraversalRecordsMissingArraysWithoutRereadingParents()
    {
        var host = new CountedFilterHost();
        var result = SignalPath.Resolve(source: host, path: "Parent.Rows[Id='x'].Flag,'Flag'");
        Assert.Equal(PathResolutionStatus.Found, result.Status); Assert.Equal(true, result.Value);
        Assert.Single(result.MissingFilterArrays);
        Assert.Equal(1, host.ParentReads); Assert.Equal(1, host.FlagReads); Assert.Equal(0, host.BrokenReads);
        host = new CountedFilterHost();
        var invalid = SignalPath.Resolve(source: host, path: "Parent.Rows[Id='x'].Flag,'Flag',Later[bad]");
        Assert.Equal(PathResolutionStatus.InvalidPath, invalid.Status); Assert.Empty(invalid.MissingFilterArrays);
        Assert.Single(invalid.Signal.Entries);
        Assert.Equal(0, host.ParentReads); Assert.Equal(0, host.FlagReads);
    }

    [Fact]
    public void AccessFailureRetainsPriorContextsWithoutInventingFailedOrLaterOccurrences()
    {
        var host = new CountedFilterHost();
        var result = SignalPath.Resolve(source: host, path: "Parent.Rows[Id='x'].Flag,Broken,'Flag',Later[Id='y']",
            defaultValue: PathDefault.Supplied(true));
        Assert.Equal(PathResolutionStatus.AccessFailure, result.Status); Assert.Null(result.Value);
        Assert.Null(result.Signal.Result);
        var context = Assert.Single(result.MissingFilterArrays); Assert.Equal("Rows", context.ArrayKey);
        Assert.Equal(1, host.ParentReads); Assert.Equal(1, host.BrokenReads); Assert.Equal(0, host.FlagReads);
        Assert.Equal(SignalLevel.Critical, Assert.Single(result.Signal.Entries).Level);
        foreach (var source in new[] { (object)new ThrowingRowsHost(), ValueData.Dictionary("Rows", 7), ValueData.Dictionary("Rows", new ThrowingRows()) })
        {
            var failed = SignalPath.Resolve(source: source, path: "Rows[Id='x'],Other[Id='y']");
            Assert.Equal(PathResolutionStatus.AccessFailure, failed.Status);
            Assert.Empty(failed.MissingFilterArrays); Assert.Single(failed.Signal.Entries);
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
        Assert.Equal(PathMutationStatus.AccessFailure, failed.Status);
        Assert.True(failed.Changed); Assert.Equal(7, host.Value);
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
            var found = SignalPath.Resolve(source: root, path: key, defaultValue: PathDefault.Supplied("fallback"));
            Assert.Equal(PathResolutionStatus.Found, found.Status);
            Assert.Same(root[key], found.Value);
            Assert.Empty(found.Signal.Entries);
        }
        Assert.Equal(PathResolutionStatus.Missing, SignalPath.Resolve(source: root, path: "Missing").Status);
        Assert.Equal(PathResolutionStatus.Defaulted, SignalPath.Resolve(source: root, path: "Missing", defaultValue: PathDefault.Supplied(null)).Status);
        Assert.Equal("fallback", SignalPath.Resolve(source: root, path: "Missing", defaultValue: PathDefault.Supplied("fallback")).Value);
        Assert.Null(SignalPath.Resolve(source: root, path: "Null,False").Value);
        Assert.Equal(PathResolutionStatus.Missing, SignalPath.Resolve(source: root, path: "Null.Child").Status);
        Assert.Same(root, SignalPath.Resolve(source: root, path: "").Value);
        Assert.Equal(PathResolutionStatus.Found, SignalPath.Resolve(source: null!, path: "").Status);
    }

    [Theory]
    [InlineData(null)] [InlineData("a..b")] [InlineData("'unclosed")] [InlineData("Zero,")]
    [InlineData("Zero,Rows[bad]")] [InlineData("Rows[-1]")] [InlineData("Zero,x^/[")]
    [InlineData("Zero,x^r..v")]
    public void EntireSyntaxIsValidatedBeforeDefaultsOrAlternatives(string? path)
    {
        var result = SignalPath.Resolve(source: ValueData.Dictionary("Zero", 0), path: path!, defaultValue: PathDefault.Supplied(false));
        Assert.Equal(PathResolutionStatus.InvalidPath, result.Status);
        Assert.Null(result.Value);
        Assert.Equal(SignalLevel.Critical, Assert.Single(result.Signal.Entries).Level);
    }

    [Fact]
    public void AccessFailureTerminatesAlternativesAndCannotDefault()
    {
        var host = new Host { Value = "later" };
        var lookup = SignalPath.Resolve(source: host, path: "Broken,Value", defaultValue: PathDefault.Supplied("default"), missingSeverity: SignalLevel.Warning);
        Assert.Equal(PathResolutionStatus.AccessFailure, lookup.Status);
        Assert.Null(lookup.Value);
        Assert.Null(lookup.Signal.Result);
        Assert.NotNull(Assert.Single(lookup.Signal.Entries).Exception);
        Assert.Equal(PathResolutionStatus.AccessFailure, SignalPath.Resolve(source: ValueData.Dictionary("Xml", "<broken"), path: "Xml^/r").Status);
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
            var next = ValueData.NewDictionary();
            // The accepted optional-false fixture retains its diagnostic through the operation owner.
            var ownerOptional = Signal.Start("optional-control");
            var optional = SignalPath.Resolve(source: next, path: "Config.PreventReclone", defaultValue: PathDefault.Supplied(false), missingSeverity: SignalLevel.Information);
            Assert.Equal(PathResolutionStatus.Defaulted, optional.Status); Assert.Equal(false, optional.GetValue(owner: ownerOptional));
            Assert.Same(Assert.Single(optional.Signal.Entries), Assert.Single(ownerOptional.Entries)); Assert.Single(logger.Events);
            logger.Events.Clear();
            Assert.Equal(0, SignalPath.Resolve(source: ValueData.Dictionary("Zero", 0), path: "Missing,Zero", missingSeverity: SignalLevel.Critical).GetValueOrThrow());
            Assert.Empty(logger.Events);
            foreach (var level in new[] { SignalLevel.Unspecified, SignalLevel.Information, SignalLevel.Warning, SignalLevel.Critical })
            foreach (bool supplied in new[] { false, true })
            {
                logger.Events.Clear();
                var owner = Signal.Start("owner");
                var result = SignalPath.Resolve(source: next, path: "Missing,AlsoMissing", defaultValue: supplied ? PathDefault.Supplied(0) : default, missingSeverity: level, signalTags: new[] { "path-test" });
                var entry = Assert.Single(result.Signal.Entries);
                Assert.Equal(level, entry.Level); Assert.True(entry.ContainsTag("path-test"));
                Assert.Single(logger.Events);
                if (level == SignalLevel.Critical) Assert.Throws<PathOperationException>(() => result.GetValue(owner: owner));
                else Assert.Equal(supplied ? (object)0 : null, result.GetValue(owner: owner));
                Assert.Same(entry, Assert.Single(owner.Entries));
                var carrier = Assert.Throws<PathOperationException>(() => result.GetValueOrThrow());
                Assert.Same(result.Signal, carrier.Signal);
                Assert.True(PathOperationException.TryMerge(error: new Exception("wrapper", carrier), owner: owner));
                Assert.Same(entry, Assert.Single(owner.Entries)); Assert.Single(logger.Events);
            }
            Assert.False(PathOperationException.TryMerge(error: new Exception("ordinary"), owner: Signal.Start("owner")));
            Assert.Throws<PathOperationException>(() => SignalPath.Resolve(source: next, path: "Absent").GetValueOrThrow());
            var criticalMuted = SignalPath.Resolve(source: next, path: "Absent", missingSeverity: SignalLevel.Critical, signalTags: new[] { "Mute" });
            Assert.Throws<PathOperationException>(() => criticalMuted.GetValue(owner: Signal.Start("muted")));
            Assert.Throws<ArgumentNullException>(() => optional.GetValue(owner: null!));
        }
        finally { Signal.Logger = old; }
    }

    [Fact]
    public void QuotingSymbolsListsFiltersAndXmlPreserveCanonicalShapes()
    {
        var signal = Signal.Start("live");
        Assert.Same(signal, SignalPath.Resolve(source: signal, path: "$").Value);
        var root = (IDictionary)ValueData.Dictionary("a.b", ValueData.Dictionary("it's", signal), "@", null);
        Assert.Same(signal, SignalPath.Resolve(source: root, path: "'a.b'.'it''s'").Value);
        Assert.Equal(PathResolutionStatus.Found, SignalPath.Resolve(source: root, path: "'@'").Status);
        Assert.Equal("Grid", PathSyntax.Symbol("#"));
        Assert.Throws<FormatException>(() => PathSyntax.Symbol("|"));
        var first = ValueData.Dictionary("Name", "Alpha", "Code", "A1");
        var second = ValueData.Dictionary("Name", "Beta", "Code", "b2");
        root["Rows"] = new[] { first, second };
        foreach (var path in new[] { "Rows.0", "Rows.alpha" }) Assert.Same(first, SignalPath.Resolve(source: root, path: path).Value);
        foreach (var path in new[] { "Rows[1]", "Rows.Code='b2'" }) Assert.Same(second, SignalPath.Resolve(source: root, path: path).Value);
        Assert.Equal(2, SignalPath.Resolve(source: root, path: "Rows.'Length'").Value);
        Assert.Equal(2, SignalPath.Resolve(source: root, path: "Rows.Count").Value);
        Assert.Same(first, Assert.Single(Assert.IsType<List<object>>(SignalPath.Resolve(source: root, path: "Rows[Code~=i'a?']").Value)));
        Assert.Equal(PathResolutionStatus.Missing, SignalPath.Resolve(source: root, path: "Rows[Code~='a*']").Status);
        root["Rows[1]"] = "literal";
        Assert.Equal("literal", SignalPath.Resolve(source: root, path: "'Rows[1]'").Value);
        var prior = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            root["Rows"] = new[] { ValueData.Dictionary("Name", 1.5m) };
            Assert.Single(Assert.IsType<List<object>>(SignalPath.Resolve(source: root, path: "Rows[Name='1.5']").Value));
            Assert.Same(((object[])root["Rows"]!)[0], SignalPath.Resolve(source: root, path: "Rows.Name='1.5'").Value);
        }
        finally { CultureInfo.CurrentCulture = prior; }
        root["Xml"] = "<root><row id='a'>one</row><row id='b'>two</row></root>";
        Assert.Equal("b", SignalPath.Resolve(source: root, path: "Xml^/root/row[@id='b']/@id").Value);
        Assert.Equal("a", SignalPath.Resolve(source: root, path: "Xml^.root.row[id=a].@id").Value);
        Assert.Equal(PathResolutionStatus.Missing, SignalPath.Resolve(source: root, path: "Xml^/absent").Status);
    }

    [Fact]
    public void SetPoliciesDistinguishPresenceAndParentCreation()
    {
        var root = ValueData.NewDictionary();
        Assert.Equal(PathMutationStatus.Added, SignalPath.Set(source: root, path: "Parent.'a.b'", value: 3).Status);
        Assert.IsType<OrderedDictionary>(root["Parent"]);
        Assert.Equal(PathMutationStatus.Replaced, SignalPath.Set(source: root, path: "Parent.'a.b'", value: 4, noReplace: false).Status);
        foreach (var value in new object?[] { null, false, 0, "", Array.Empty<object>() })
        {
            root["Exists"] = value;
            var conflict = SignalPath.Set(source: root, path: "Exists", value: 9, noReplace: true);
            Assert.Equal(PathMutationStatus.Conflict, conflict.Status); Assert.False(conflict.Changed); Assert.Same(value, root["Exists"]);
            Assert.Throws<PathOperationException>(() => conflict.EnsureSuccessOrThrow());
        }
        Assert.Equal(PathMutationStatus.Added, SignalPath.Set(source: root, path: "New", value: null!, noReplace: true).Status);
        foreach (var value in new object?[] { null, 0, "scalar" })
        {
            root["Parent"] = value;
            Assert.Equal(PathMutationStatus.AccessFailure, SignalPath.Set(source: root, path: "Parent.Child", value: 2).Status);
            Assert.Same(value, root["Parent"]);
            Assert.Equal(value == null ? PathMutationStatus.UnchangedMissing : PathMutationStatus.AccessFailure,
                SignalPath.Remove(source: root, path: "Parent.Child").Status);
        }
        Assert.Equal(PathMutationStatus.AccessFailure, SignalPath.Set(source: root, path: "Missing.Child", value: 2, createParents: false).Status);
        Assert.False(root.Contains("Missing"));
        var list = new ArrayList { 1, 2 };
        Assert.Equal(PathMutationStatus.Replaced, SignalPath.Set(source: list, path: "1", value: 9).Status);
        Assert.Equal(PathMutationStatus.AccessFailure, SignalPath.Set(source: list, path: "2", value: 0).Status);
        Assert.Equal(new object[] { 1, 9 }, list.Cast<object>().ToArray());
        var host = new Host();
        SignalPath.Set(source: host, path: "Value", value: 7).EnsureSuccessOrThrow();
        Assert.Equal(7, SignalPath.Resolve(source: host, path: "Value").Value);
        Assert.Equal("label", SignalPath.Resolve(source: host, path: "Label").Value);
        var subject = Signal.Start("subject");
        subject.CreateGraph();
        var payload = ValueData.NewDictionary();
        SignalPath.Set(source: subject, path: "*.#.Child", value: payload).EnsureSuccessOrThrow();
        Assert.Same(payload, SignalPath.Resolve(source: subject, path: "*.#.Child.@").Value);
    }

    [Theory]
    [InlineData(7)] [InlineData("scalar")]
    public void FacadeScalarParentsFailAtEveryDepth(object scalar)
    {
        foreach (var path in new[] { "Scalar.Child", "Scalar.Child.Leaf" })
        {
            var root = (IDictionary)ValueData.Dictionary("Scalar", scalar, "Keep", 13);
            Func<PathMutation>[] operations =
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
                Assert.Equal(PathMutationStatus.AccessFailure, result.Status);
                Assert.False(result.Changed);
                var entry = Assert.Single(result.Signal.Entries);
                Assert.Equal(SignalLevel.Critical, entry.Level);
                var owner = Signal.Start("owner");
                Assert.Throws<PathOperationException>(() => result.EnsureSuccess(owner: owner));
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
            Assert.Equal(PathMutationStatus.UnchangedMissing, result.Status);
            Assert.False(result.Changed); Assert.Equal(SignalLevel.Critical, Assert.Single(result.Signal.Entries).Level);
            Assert.Throws<PathOperationException>(() => result.EnsureSuccessOrThrow());
        }
    }

    [Theory]
    [InlineData("A,B")] [InlineData("A[Name='x']")] [InlineData("A^/r")] [InlineData("A..B")]
    public void ComplexMutationTargetsNeverWrite(string path)
    {
        var root = (IDictionary)ValueData.Dictionary("A", 1);
        Assert.Equal(PathMutationStatus.InvalidPath, SignalPath.Set(source: root, path: path, value: 8).Status);
        Assert.Equal(1, root["A"]); Assert.Single(root);
    }

    [Fact]
    public void RemoveAppendAndMoveUseTheExistingJournalAndIdentity()
    {
        var root = (IDictionary)ValueData.Dictionary("Null", null, "Config", ValueData.Dictionary("A", 1));
        Assert.Equal(PathMutationStatus.Removed, SignalPath.Remove(source: root, path: "Null").Status);
        Assert.Equal(PathMutationStatus.UnchangedMissing, SignalPath.Remove(source: root, path: "Missing.Child").Status);
        root["Null"] = null;
        Assert.Equal(PathMutationStatus.UnchangedMissing, SignalPath.Remove(source: root, path: "Null.Child").Status);
        var warning = SignalPath.Remove(source: root, path: "Absent", missingSeverity: SignalLevel.Warning);
        Assert.False(warning.Changed); var owner = Signal.Start("owner"); warning.EnsureSuccess(owner: owner);
        Assert.Same(Assert.Single(warning.Signal.Entries), Assert.Single(owner.Entries));
        var config = root["Config"];
        Assert.Equal(PathMutationStatus.Appended, SignalPath.Append(source: root, path: "Config", value: ValueData.Dictionary("A", 2, "B", 3)).Status);
        Assert.Same(config, root["Config"]); Assert.Equal(2, ((IDictionary)config!)["A"]);
        Assert.Equal(PathMutationStatus.AccessFailure, SignalPath.Append(source: root, path: "Config", value: null!).Status);
        Assert.Equal(PathMutationStatus.Moved, SignalPath.Move(source: root, sourcePath: "Config", destinationPath: "New").Status);
        Assert.Same(config, root["New"]); Assert.False(root.Contains("Config"));
        Assert.Equal(PathMutationStatus.UnchangedSamePath, SignalPath.Move(source: root, sourcePath: "New", destinationPath: "new").Status);
        Assert.Equal(PathMutationStatus.AccessFailure, SignalPath.Move(source: root, sourcePath: "New", destinationPath: "New.Child").Status);
        root["Alias"] = config;
        var reject = SignalPath.Move(source: root, sourcePath: "New", destinationPath: "Alias.Child");
        Assert.Equal(PathMutationStatus.AccessFailure, reject.Status); Assert.False(reject.Changed); Assert.Same(config, root["New"]);
        root["List"] = new ArrayList { 1, 2, 3 };
        SignalPath.Move(source: root, sourcePath: "List.0", destinationPath: "List.2").EnsureSuccessOrThrow();
        Assert.Equal(new object[] { 2, 3, 1 }, ((IList)root["List"]!).Cast<object>());
        SignalPath.Remove(source: root, path: "List.1").EnsureSuccessOrThrow();
        Assert.Equal(new object[] { 2, 1 }, ((IList)root["List"]!).Cast<object>());
        root["Entry"] = new SignalEntry(Signal.Start("entry-owner"), SignalLevel.Information, "entry");
        var entry = (SignalEntry)root["Entry"]!;
        var rollback = SignalPath.Append(source: root, path: "Entry", value: ValueData.Dictionary("Message", "changed", "Level", "bad"));
        Assert.Equal(PathMutationStatus.AccessFailure, rollback.Status); Assert.False(rollback.Changed); Assert.Equal("entry", entry.Message);
        var moveRollback = SignalPath.Move(source: root, sourcePath: "New", destinationPath: "Entry.Level");
        Assert.Equal(PathMutationStatus.AccessFailure, moveRollback.Status); Assert.False(moveRollback.Changed);
        Assert.Same(config, root["New"]); Assert.Equal(SignalLevel.Information, entry.Level);
    }
}
