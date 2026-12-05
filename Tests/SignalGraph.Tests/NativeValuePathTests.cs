using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using SignalGraph;

namespace SignalGraph.Tests;

public class NativeValuePathTests
{
    public sealed class Host
    {
        public object? Value { get; set; }
        public string GetLabel() => "label";
    }

    [Fact]
    public void NullMissingEmptyAndAlternativesRemainDistinct()
    {
        var root = ValueData.Dictionary("Null", null, "False", false, "Zero", 0, "Empty", "");
        Assert.True(Paths.TryRead(root, "Null", out var value));
        Assert.Null(value);
        Assert.Null(Paths.Required(root, "Null"));
        Assert.Null(Paths.Read(root, "Null", "fallback"));
        Assert.False(Paths.TryRead(root, "Missing", out _));
        Assert.Equal("fallback", Paths.Read(root, "Missing", "fallback"));
        Assert.Throws<ArgumentException>(() => Paths.Required(root, "Missing"));
        Assert.False(Paths.TryRead(root, null!, out _));
        Assert.Same(root, Paths.Read(root, ""));
        Assert.Equal(false, Paths.Read(root, "Null,Missing,False"));
        Assert.Equal(0, Paths.Read(root, "Zero"));
        Assert.Equal("", Paths.Read(root, "Empty"));
        Assert.False(Paths.TryRead(root, "Null,Missing", out _));
        // The existing Signal resolver keeps its deliberately different contract.
        Assert.True(Paths.ResolvePathFromDictionary(root, "Null").Failure());
    }

    [Fact]
    public void QuotingAndSymbolsPreserveLiveIdentity()
    {
        var signal = Signal.Start("live");
        Assert.Same(signal, Paths.Read(signal, "$"));
        var root = ValueData.Dictionary("a.b", ValueData.Dictionary("it's", signal), "@", null);
        Assert.Same(signal, Paths.Read(root, "'a.b'.'it''s'"));
        Assert.True(Paths.TryRead(root, "'@'", out var value));
        Assert.Null(value);
        Assert.Equal("Grid", Paths.Symbol("#"));
        Assert.Throws<FormatException>(() => Paths.Symbol("|"));
        Assert.Throws<FormatException>(() => Paths.Read(root, "'unclosed"));
    }

    [Fact]
    public void ListsSupportIndexesNamesFiltersAndLiteralMemberAccess()
    {
        var first = ValueData.Dictionary("Name", "Alpha", "Code", "A1");
        var second = ValueData.Dictionary("Name", "Beta", "Code", "b2");
        var rows = new object[] { first, second };
        var root = ValueData.Dictionary("Rows", rows);
        Assert.Same(first, Paths.Read(root, "Rows.0"));
        Assert.Same(second, Paths.Read(root, "Rows[1]"));
        Assert.False(Paths.TryRead(root, "Rows[-1]", out _));
        Assert.False(Paths.TryRead(root, "Rows.2", out _));
        Assert.Same(first, Paths.Read(root, "Rows.alpha"));
        Assert.Same(second, Paths.Read(root, "Rows.Code='b2'"));
        Assert.Equal(2, Paths.Read(root, "Rows.'Length'"));
        Assert.Equal(2, Paths.Read(root, "Rows.Count"));
        Assert.Same(first, Assert.Single(Assert.IsType<object[]>(Paths.Read(root, "Rows[Code~=i'a?']"))));
        Assert.Empty(Assert.IsType<object[]>(Paths.Read(root, "Rows[Code~='a*']")));
        Assert.Same(second, Assert.Single(Assert.IsType<object[]>(Paths.Read(root, "Rows[Name!='Alpha']"))));
    }

    [Fact]
    public void LiteralBracketMembersResolveWhenTheirPrefixIsAbsent()
    {
        var root = ValueData.Dictionary("Rows[1]", "literal", "Rows[-1]", null!);
        Assert.True(Paths.TryRead(root, "Rows[1]", out var value));
        Assert.Equal("literal", value);
        Assert.Equal("literal", Paths.Required(root, "Rows[1]"));
        Assert.True(Paths.TryRead(root, "Rows[-1]", out value));
        Assert.Null(value);
        Assert.Null(Paths.Read(root, "Rows[-1]", "fallback"));
        Assert.Null(Paths.Required(root, "Rows[-1]"));
        Assert.False(Paths.TryRead(root, "Rows[2]", out _));
        // A real array prefix keeps index precedence over a literal member.
        Paths.WriteMember(root, "Rows", new object[] { "indexed" });
        Assert.Equal("indexed", Paths.Read(root, "Rows[0]"));
        Assert.False(Paths.TryRead(root, "Rows[1]", out _));
        Assert.False(Paths.TryRead(root, "Rows[-1]", out _));
    }

    [Fact]
    public void FilterAndNamedSelectionUseInvariantText()
    {
        var prior = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var row = ValueData.Dictionary("Name", 1.5m);
            var root = ValueData.Dictionary("Rows", new[] { row });
            Assert.Single(Assert.IsType<object[]>(Paths.Read(root, "Rows[Name='1.5']")));
            Assert.Same(row, Paths.Read(root, "Rows.Name='1.5'"));
        }
        finally { CultureInfo.CurrentCulture = prior; }
    }

    [Fact]
    public void WritesCreateOrderedParentsAndReplaceBoundedLists()
    {
        var root = Paths.NewDictionary();
        Paths.Write(root, "Parent.'a.b'", 3);
        Assert.IsType<OrderedDictionary>(root["Parent"]);
        Assert.Equal(3, Paths.Read(root, "parent.'a.b'"));
        var list = new ArrayList { 1, 2 };
        Paths.Write(list, "1", 9);
        Assert.Equal(new object[] { 1, 9 }, list.Cast<object>().ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => Paths.Write(list, "2", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Paths.Write(list, "-1", 0));
        Assert.Throws<InvalidOperationException>(() => Paths.Write(new Hashtable().AsReadOnly(), "x", 1));
    }

    [Fact]
    public void ClrAccessAndSignalGridWritesKeepReferences()
    {
        var host = new Host();
        Paths.Write(host, "value", 7);
        Assert.Equal(7, Paths.Read(host, "Value"));
        Assert.Equal("label", Paths.Read(host, "Label"));
        Assert.Throws<InvalidOperationException>(() => Paths.Write(host, "Missing", 1));
        var signal = Signal.Start("subject");
        signal.CreateGraph();
        var graph = (Graph)signal.Pointer;
        var payload = Paths.NewDictionary();
        Paths.Write(signal, "*.#.Child", payload);
        Assert.Same(graph, signal.Pointer);
        Assert.Same(payload, Paths.Read(signal, "*.#.Child.@"));
        Assert.IsType<Signal>(Paths.Read(signal, "*.#.Child"));
    }

    [Fact]
    public void XmlTailsReuseCanonicalSelectionAndMissingBehavior()
    {
        var root = ValueData.Dictionary("Xml", "<root><row id='a'>one</row><row id='b'>two</row></root>");
        Assert.Equal("b", Paths.Read(root, "Xml^/root/row[@id='b']/@id"));
        Assert.Equal("a", Paths.Read(root, "Xml^.root.row[id=a].@id"));
        Assert.False(Paths.TryRead(root, "Xml^/absent", out _));
    }
}

static class ReadOnlyTestDictionary
{
    internal static IDictionary AsReadOnly(this Hashtable value) => new ReadOnlyHost(value);
    sealed class ReadOnlyHost : IDictionary
    {
        readonly IDictionary inner;
        internal ReadOnlyHost(IDictionary value) { inner = value; }
        public object? this[object key] { get => inner[key]; set => throw new NotSupportedException(); }
        public ICollection Keys => inner.Keys;
        public ICollection Values => inner.Values;
        public bool IsReadOnly => true;
        public bool IsFixedSize => true;
        public int Count => inner.Count;
        public object SyncRoot => inner.SyncRoot;
        public bool IsSynchronized => false;
        public void Add(object key, object? value) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
        public bool Contains(object key) => inner.Contains(key);
        public IDictionaryEnumerator GetEnumerator() => inner.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public void Remove(object key) => throw new NotSupportedException();
        public void CopyTo(Array array, int index) => inner.CopyTo(array, index);
    }
}
