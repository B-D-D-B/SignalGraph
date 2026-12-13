using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using SignalGraph;

namespace SignalGraph.Tests;

public class IDictionaryMutationTests
{
    static Dictionary<string, object?> G(params object?[] pairs)
    {
        var d = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < pairs.Length; i += 2) d.Add((string)pairs[i]!, pairs[i + 1]);
        return d;
    }
    static OrderedDictionary O(params object?[] pairs)
    {
        var d = new OrderedDictionary(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < pairs.Length; i += 2) d.Add(pairs[i]!, pairs[i + 1]);
        return d;
    }
    static void Ok(Signal s) => Assert.True(s.Success(), string.Join(" | ", s.Entries.Select(e => e.Exception?.GetType().FullName + ":" + e.Message)));
    static void ActualFault(Signal s, Exception error)
    {
        Assert.True(s.Failure());
        Assert.Contains(s.Entries, e => ReferenceEquals(e.Exception, error));
    }
    [Fact] public void GenericRootWriteComparerValues()
    {
        object keep = new(), value = new(); var d = G("Keep", keep); var comparer = d.Comparer;
        Ok(Mutations.AddPathToDictionary(d, "added", value));
        Assert.Same(keep, d["KEEP"]); Assert.Same(value, d["ADDED"]); Assert.Same(comparer, d.Comparer);
        Assert.Equal(new[] { "Keep", "added" }, d.Keys.ToArray());
    }
    [Fact] public void GenericNestedDictionaryWrite()
    {
        object value = new(); var nested = G("old", 1); var root = O("nested", nested);
        Ok(Mutations.AddPathToDictionary(root, "nested.new", value)); Assert.Same(nested, root["nested"]); Assert.Same(value, nested["new"]);
    }
    [Fact] public void GenericSignalResultReachability()
    {
        var payload = G("Id", "owned-channel"); var signal = Signal.Start("result"); signal.SetResult(payload); object plan = new();
        Ok(Mutations.AddPathToDictionary(signal, "*.#.Plan", plan));
        Assert.Same(payload, signal.GetResult()); var graph = Assert.IsType<Graph>(signal.GetPointer()); Assert.Same(plan, Assert.IsType<Signal>(graph.Grid["Plan"]).GetResult());
    }
    [Fact] public void GenericSignalJacketReachability()
    {
        var filter = G("Name", "Owned"); var signal = Signal.Start("jacket"); signal.SetJacketResult(filter);
        Ok(Mutations.AddPathToDictionary(signal, "*.#.Data", filter));
        Assert.Same(filter, signal.GetJacketResult()); Assert.Same(filter, Assert.IsType<Signal>(Assert.IsType<Graph>(signal.GetPointer()).Grid["Data"]).GetResult());
    }
    [Fact] public void GenericAppendIntoOrdered()
    {
        object marker = new(); var target = O("Keep", 1); var root = O("target", target);
        Ok(Mutations.AddPathToDictionary(root, "target", G("added", marker), "Append"));
        Assert.Same(target, root["target"]); Assert.Same(marker, target["ADDED"]); Assert.Equal(new[] { "Keep", "added" }, target.Keys.Cast<string>());
    }
    [Fact] public void GenericAppendIntoGeneric()
    {
        object marker = new(); var target = G("Keep", 1); var root = G("target", target);
        Ok(Mutations.AddPathToDictionary(root, "target", G("added", marker), "Append")); Assert.Same(target, root["target"]); Assert.Same(marker, target["ADDED"]);
    }
    public sealed class PropertyBox { public object? Value { get; set; } public string? Name { get; set; } }
    [Fact] public void GenericAppendIntoSupportedPoco()
    {
        var target = new PropertyBox(); object marker = new(); var root = O("target", target);
        Ok(Mutations.AddPathToDictionary(root, "target", G("Value", marker, "Name", "updated"), "Append")); Assert.Same(marker, target.Value); Assert.Equal("updated", target.Name);
    }
    [Fact] public void GenericRollbackReferenceComparerOrder()
    {
        object marker = new(); var child = G("value", marker); var root = G("Keep", marker, "child", child); var keys = root.Keys.ToArray(); var comparer = root.Comparer;
        var failed = Mutations.AddPathToDictionary(root, "new.parent", 2, "Unsupported");
        Assert.True(failed.Failure()); Assert.Contains(failed.Entries, e => e.Exception is ArgumentException && e.Message.Contains("AddStyle"));
        Assert.Equal(keys, root.Keys); Assert.Same(marker, root["KEEP"]); Assert.Same(child, root["child"]); Assert.Same(marker, child["value"]); Assert.Same(comparer, root.Comparer); Assert.False(root.ContainsKey("new"));
    }
    [Fact] public void PartialAppendFaultReachedAndRolledBack()
    {
        object a = new(), b = new(), replacement = new(); var expected = new InvalidOperationException("owned-indexer-second-write");
        var target = new DualDictionary(); target.Add("A", a); target.Add("B", b); target.FaultKey = "B"; target.Fault = expected; var root = O("target", target);
        var operation = Mutations.AddPathToDictionary(root, "target", G("A", replacement, "B", replacement), "Append");
        Assert.Equal(2, target.Writes); Assert.Same(replacement, target.FirstWrittenValue); ActualFault(operation, expected);
        Assert.Same(a, target["A"]); Assert.Same(b, target["B"]); Assert.Same(target, root["target"]); Assert.Equal(new[] { "A", "B" }, target.Keys.Cast<string>());
    }
    [Fact] public void CustomDualEnumerationSnapshot()
    {
        var root = new DualDictionary(); object value = new(); root.Add("Keep", 1);
        Ok(Mutations.AddPathToDictionary(root, "value", value)); Assert.Same(value, root["VALUE"]); Assert.True(root.DictionaryEnumerations > 0); Assert.Equal(0, root.GeneralEnumerations);
    }
    [Fact] public void CustomDualEnumerationAppend()
    {
        var incoming = new DualDictionary(); object value = new(); incoming.Add("added", value); var target = O();
        Ok(Mutations.AddPathToDictionary(O("target", target), "target", incoming, "Append"));
        Assert.Same(value, target["ADDED"]); Assert.True(incoming.DictionaryEnumerations > 0); Assert.Equal(0, incoming.GeneralEnumerations);
    }
    [Fact] public void OrderedDictionaryOrderRetained()
    {
        object a = new(), b = new(); var root = O("B", b, "A", a); Ok(Mutations.AddPathToDictionary(root, "C", 0));
        Assert.Equal(new[] { "B", "A", "C" }, root.Keys.Cast<string>()); Assert.Same(b, root["b"]); Assert.Same(a, root["a"]);
    }
    [Fact] public void ReadonlyFixedDictionaryRejectsWithoutMutation()
    {
        object value = new(); IDictionary root = new ReadOnlyDictionary<string, object?>(G("Keep", value));
        Assert.True(root.IsReadOnly); Assert.True(root.IsFixedSize); var op = Mutations.AddPathToDictionary(root, "new", 1);
        Assert.True(op.Failure()); Assert.Contains(op.Entries, e => e.Exception is InvalidOperationException && e.Message.Contains("Read-only")); Assert.Single(root.Keys.Cast<object>()); Assert.Same(value, root["Keep"]);
    }
    [Fact] public void AliasCycleReferencesRetained()
    {
        var root = G(); var shared = G("marker", 1); root["self"] = root; root["left"] = shared; root["right"] = shared;
        Ok(Mutations.AddPathToDictionary(root, "left.new", false)); Assert.Same(root, root["self"]); Assert.Same(shared, root["left"]); Assert.Same(root["left"], root["right"]); Assert.Equal(false, shared["new"]);
    }
    [Fact] public void FalseZeroEmptyAndNullPreserved()
    {
        var root = G("sentinel", 1); foreach (var pair in new[] { new KeyValuePair<string, object?>("false", false), new("zero", 0), new("empty", ""), new("null", null) })
        { Ok(Mutations.AddPathToDictionary(root, pair.Key, pair.Value)); Assert.True(root.ContainsKey(pair.Key)); Assert.Equal(pair.Value, root[pair.Key]); }
    }
    [Fact] public void EnumerationFailureNoPartialWrites()
    {
        object value = new(); var expected = new InvalidOperationException("owned-enumerator-failure"); var root = new DualDictionary(); root.Add("Keep", value); root.EnumerationFault = expected;
        var operation = Mutations.AddPathToDictionary(root, "new.parent", 1); ActualFault(operation, expected); Assert.True(root.DictionaryEnumerations > 0); Assert.Equal(0, root.Writes); Assert.Single(root.Keys.Cast<object>()); Assert.Same(value, root["Keep"]);
    }
    public sealed class DualDictionary : IDictionary
    {
        readonly OrderedDictionary data = new(StringComparer.OrdinalIgnoreCase);
        public int GeneralEnumerations, DictionaryEnumerations, Writes; public object? FirstWrittenValue; public string? FaultKey; public Exception? Fault, EnumerationFault;
        public object? this[object key] { get => data[key]; set { Writes++; FirstWrittenValue ??= value; if (string.Equals(Convert.ToString(key), FaultKey, StringComparison.OrdinalIgnoreCase) && Fault != null) throw Fault; data[key] = value; } }
        public ICollection Keys => data.Keys; public ICollection Values => data.Values; public bool IsReadOnly => false; public bool IsFixedSize => false; public int Count => data.Count; public object SyncRoot => this; public bool IsSynchronized => false;
        public void Add(object key, object? value) => data.Add(key, value); public void Clear() => data.Clear(); public bool Contains(object key) => data.Contains(key); public void Remove(object key) => data.Remove(key); public void CopyTo(Array array, int index) => data.CopyTo(array, index);
        public IDictionaryEnumerator GetEnumerator() { DictionaryEnumerations++; return new EntryEnumerator(data.GetEnumerator(), EnumerationFault); }
        IEnumerator IEnumerable.GetEnumerator() { GeneralEnumerations++; return data.Keys.Cast<object>().Select(k => new KeyValuePair<object, object?>(k, data[k])).GetEnumerator(); }
        sealed class EntryEnumerator : IDictionaryEnumerator, IDisposable
        {
            readonly IDictionaryEnumerator inner; readonly Exception? fault; int moves;
            public EntryEnumerator(IDictionaryEnumerator inner, Exception? fault) { this.inner = inner; this.fault = fault; }
            public bool MoveNext() { if (moves++ > 0 && fault != null) throw fault; return inner.MoveNext(); } public void Reset() => inner.Reset(); public object Current => Entry; public DictionaryEntry Entry => inner.Entry; public object Key => inner.Key; public object? Value => inner.Value; public void Dispose() => (inner as IDisposable)?.Dispose();
        }
    }
}