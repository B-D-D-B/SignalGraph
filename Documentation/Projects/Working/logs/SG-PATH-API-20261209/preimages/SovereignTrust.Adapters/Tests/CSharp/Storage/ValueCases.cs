using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SignalGraph;
using SovereignTrust.Adapters.Storage;
using static Program;

public static class ValueCases
{
    static Dictionary<string, object> Item(string name, string path = null, object size = null, string date = null) => StorageValues.D("FileName", name, "VirtualPath", path ?? name, "Size", size, "DateTime", date);
    static object[] Items(object result) => (object[])((Dictionary<string, object>)result)["Items"];
    static string Name(object item) => (string)((Dictionary<string, object>)item)["FileName"];
    static void Reject(Action action, string message)
    {
        try { action(); }
        catch (ArgumentException error) { Need(error.Message == message, error.Message); return; }
        throw new InvalidOperationException("Expected rejection: " + message);
    }
    public static void Run()
    {
        Check("Values.MemberCaseAndFirstIdentity", () => {
            var marker = new object(); var dictionary = StorageValues.D("Value", marker, "value", "second", "Null", null);
            Need(ReferenceEquals(StorageValues.Get(dictionary, "VALUE"), marker) && StorageValues.Get(dictionary, "VALUE", exact: true) == null, "First ignore-case and exact lookup");
            Need(StorageValues.Has(dictionary, "VALUE") && !StorageValues.Has(dictionary, "VALUE", exact: true) && StorageValues.Has(dictionary, "Null") && StorageValues.Get(null, "missing") == null, "Presence/null");
        });
        Check("Values.TextAndNullStringFallback", () => {
            Need(StorageValues.Text(true) == "True" && StorageValues.Text(false) == "False", "Boolean case");
            Need(StorageValues.S(StorageValues.D("Null", null), "Null", "fallback") == "fallback" && StorageValues.S(StorageValues.D("Empty", ""), "Empty", "fallback") == "", "Null versus empty");
        });
        Check("Values.OrdinalStructureAndArrayBoundary", () => {
            var marker = new object(); var dictionary = StorageValues.D("Key", marker, "key", null);
            Need(dictionary.Count == 2 && ReferenceEquals(dictionary["Key"], marker), "Ordinal identity");
            Need(StorageValues.Structured(dictionary) && StorageValues.Structured(Array.Empty<object>()) && !StorageValues.Structured(new List<object>()), "Structured carriers");
            Need(StorageValues.Array(new int[,] { { 1, 2 } }).SequenceEqual(new object[] { 1, 2 }), "Array row-major boxing");
            Reject(() => StorageValues.Array(new List<object>()), "Array required.");
        });
        Check("Values.SuffixAndPathEncoding", () => {
            Need(StorageValues.Suffix("file.TXT", ".txt") == "file.TXT" && StorageValues.Suffix("file", ".txt") == "file.txt" && StorageValues.Suffix(null, "") == null, "Suffix comparison/null early return");
            Need(StorageValues.EncodedPath("a b//c#/") == "a%20b//c%23/", "Separate path segments/empty segments");
        });
        Check("Values.PlanAndMappedDelegateIdentities", () => {
            var configuration = new object(); var conduction = Signal.Start("conduction"); var item = Signal.Start("item"); var reply = Signal.Start("reply");
            Need(ReferenceEquals(((Dictionary<string, object>)StorageValues.Plan(configuration))["Config"], configuration), "Plan config identity");
            var result = StorageValues.Send((adapter, activity, suppliedConduction, plan, suppliedItem) => {
                Need(adapter == "Condenser.Rest" && activity == "GET" && ReferenceEquals(conduction, suppliedConduction) && ReferenceEquals(item, suppliedItem) && ReferenceEquals(((Dictionary<string, object>)plan)["Config"], configuration), "Delegate boundary"); return reply;
            }, "GET", conduction, configuration, item);
            Need(ReferenceEquals(result, reply), "Delegate result identity");
            try { StorageValues.Send(null, "GET", conduction, configuration, item); }
            catch (InvalidOperationException error) { Need(error.Message == "Mapped REST invocation is unavailable.", "Unavailable message"); return; }
            throw new InvalidOperationException("Missing dispatch accepted");
        });
        Check("Values.FailMutatesOriginalSignal", () => {
            var signal = Signal.Start("failure"); Need(ReferenceEquals(StorageValues.Fail(signal, "fixture-failure"), signal) && signal.Failure(), "Signal identity/failure");
        });
        Check("Values.WildcardGrammarEscapesAndAnchors", () => {
            foreach (var pair in new[] { ("VALUE", "v?l*"), ("b", "[a-c]"), ("star*name", "star`*name"), ("[literal]", "`[literal`]"), ("trail`", "trail`"), ("a\nb", "a*b"), ("^", "[ ^]"), ("\\", "[\\]") }) Need(StorageValues.MatchesWildcard(pair.Item1, pair.Item2), "Wildcard " + pair);
            Need(!StorageValues.MatchesWildcard("prefix-value", "value") && !StorageValues.MatchesWildcard("value-suffix", "value"), "Whole-string anchors");
        });
        Check("Values.WildcardMalformedClassesReject", () => {
            foreach (string pattern in new[] { "[", "[]", "[a" }) Reject(() => StorageValues.MatchesWildcard("value", pattern), "Invalid wildcard character class.");
        });
        Check("Values.DefaultListSortMutatesSuppliedList", () => {
            var list = new List<Dictionary<string, object>> { Item("a"), Item("c"), Item("b") }; var result = StorageValues.ListResult(list, StorageValues.D());
            Need(list.Select(item => (string)item["FileName"]).SequenceEqual(new[] { "c", "b", "a" }) && Items(result).Select(Name).SequenceEqual(new[] { "c", "b", "a" }), "Default FileName descending/in-place sort");
            Need((int)((Dictionary<string, object>)result)["Count"] == 3, "Count");
        });
        Check("Values.FilterOwnsNewListAndKeepsElements", () => {
            var first = Item("b"); var second = Item("a"); var list = new List<Dictionary<string, object>> { first, second }; var result = StorageValues.ListResult(list, StorageValues.D("Filter", "a"));
            Need(ReferenceEquals(list[0], first) && ReferenceEquals(list[1], second) && Items(result).Length == 1 && ReferenceEquals(Items(result)[0], second), "Filter list ownership/element identity");
        });
        Check("Values.NullLastAndOrdinalPathTie", () => {
            foreach (string direction in new[] { "Ascending", "Descending" }) {
                var first = Item("a", "Case/A", 1); var second = Item("A", "case/a", 1); var missing = Item("null", size: null);
                var result = StorageValues.ListResult(new() { missing, second, first }, StorageValues.D("SortBy", "Size", "SortDirection", direction));
                Need(ReferenceEquals(Items(result)[0], first) && ReferenceEquals(Items(result)[1], second) && ReferenceEquals(Items(result)[2], missing), "Null-last/tie order independent of direction");
            }
        });
        Check("Values.NumericAndInvariantDateSort", () => {
            var numeric = StorageValues.ListResult(new() { Item("big", size: "12"), Item("small", size: 2L) }, StorageValues.D("SortBy", "size", "SortDirection", "ascending"));
            Need(Items(numeric).Select(Name).SequenceEqual(new[] { "small", "big" }), "Numeric conversion");
            var dated = StorageValues.ListResult(new() { Item("old", date: "2024-01-01T00:00:00Z"), Item("new", date: "2025-01-01T00:00:00Z") }, StorageValues.D("SortBy", "DateTime"));
            Need(Items(dated).Select(Name).SequenceEqual(new[] { "new", "old" }), "DateTime default descending");
        });
        Check("Values.InvalidListOptionsBeforeFilter", () => {
            Reject(() => StorageValues.ListResult(new(), StorageValues.D("SortBy", "other", "Filter", "[")), "Invalid List SortBy.");
            Reject(() => StorageValues.ListResult(new(), StorageValues.D("SortDirection", "other", "Filter", "[")), "Invalid List SortDirection.");
        });
        Check("Values.ListTypeDefaultsAndPreservesCase", () => {
            Need(StorageValues.ListType(StorageValues.D()) == "File" && StorageValues.ListType(StorageValues.D("Type", "directory")) == "directory", "Default/caller spelling");
            Reject(() => StorageValues.ListType(StorageValues.D("Type", "other")), "Invalid List Type.");
        });
        Check("Values.ListTypeValidatesBeforeDirectory", () => {
            Reject(() => StorageValues.ListType(StorageValues.D("Type", "Directory", "SortBy", "other")), "Invalid List SortBy.");
            Reject(() => StorageValues.ListType(StorageValues.D("Type", "Directory", "SortDirection", "other")), "Invalid List SortDirection.");
        });
    }
}
