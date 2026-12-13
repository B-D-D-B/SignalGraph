using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SignalGraph;
using SovereignTrust.Adapters.Data;
using static DataChecks;

public static class DataValuesCases
{
    static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    public static void Run()
    {
        Check("DataValues.FirstIgnoreCaseMatchKeepsIdentity", () => {
            var first = new object();
            var value = new Dictionary<string, object>(StringComparer.Ordinal) { ["Name"] = first, ["name"] = new object() };
            Need(ReferenceEquals(DataValues.Get(value, "NAME"), first));
            Need(DataValues.Has(value, "NAME") && DataValues.Exact(value, "Name") && !DataValues.Exact(value, "NAME"));
        });
        Check("DataValues.NullMemberVersusMissingFallback", () => {
            var value = D("Null", null); var fallback = new object();
            Need(DataValues.Get(value, "Null", fallback) == null);
            Need(ReferenceEquals(DataValues.Get(value, "missing", fallback), fallback));
            Need(ReferenceEquals(DataValues.Get(null, "missing", fallback), fallback));
            Need(!DataValues.Has(null, "missing") && !DataValues.Exact(value, "null"));
        });
        Check("DataValues.BooleanTextAndStringFallback", () => {
            Need(DataValues.Text(true) == "True" && DataValues.Text(false) == "False");
            Need(DataValues.S(D("Value", false), "value") == "False");
            Need(DataValues.S(D(), "missing") == "" && DataValues.S(D(), "missing", "fallback") == "fallback");
            Need(DataValues.Text("original") == "original" && DataValues.Text(17) == "17");
        });
        Check("DataValues.OrdinalDictionaryAndValueIdentity", () => {
            var value = new object(); var dictionary = DataValues.D("Key", value, "key", null);
            Need(dictionary.Count == 2 && ReferenceEquals(dictionary["Key"], value) && dictionary["key"] == null);
            Need(dictionary.Keys.SequenceEqual(new[] { "Key", "key" }));
        });
        Check("DataValues.DictionaryFailuresUnchanged", () => {
            Throws<ArgumentException>(() => DataValues.D("key", 1, "key", 2));
            Throws<IndexOutOfRangeException>(() => DataValues.D("key"));
            Throws<InvalidCastException>(() => DataValues.D(1, "value"));
            Throws<ArgumentNullException>(() => DataValues.D(null, "value"));
        });
        Check("DataValues.ItemsPreserveElementIdentity", () => {
            var item = new object(); var result = DataValues.A(new object[] { item, null });
            Need(result.Length == 2 && ReferenceEquals(result[0], item) && result[1] == null);
            Need(DataValues.A(null).Length == 0);
        });
        Check("DataValues.StructuredRequiresIDictionary", () => {
            Need(DataValues.Structured(new Hashtable()) && DataValues.Structured(D()));
            Need(!DataValues.Structured(null) && !DataValues.Structured(new object()) && !DataValues.Structured(Array.Empty<object>()));
        });
        Check("DataValues.TruthOnlySpecialCasesNativeInt", () => {
            foreach (object value in new object[] { null, false, "", 0 }) Need(!DataValues.Truth(value));
            foreach (object value in new object[] { true, "false", " ", -1, 1, 0L, 0d, Array.Empty<object>(), new Hashtable() }) Need(DataValues.Truth(value));
        });
        Check("DataValues.IntegerInclusiveBoundsAndWhitespace", () => {
            Need(DataValues.Int(" -2 ", -2, 2) == -2 && DataValues.Int("+2", -2, 2) == 2);
            Need(DataValues.Int(0, 0, 0) == 0);
        });
        Check("DataValues.IntegerRejectsNullBoolRangeAndOverflow", () => {
            foreach (object value in new object[] { null, true, false, "", "1.5", "2147483648", "1,000", -3, 3 })
                Throws<ArgumentException>(() => DataValues.Int(value, -2, 2));
            Throws<ArgumentException>(() => DataValues.Int(1, 2, 0));
        });
        Check("DataValues.IntegerParseIsInvariant", () => {
            var prior = CultureInfo.CurrentCulture;
            try {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                Need(DataValues.Int(" 12 ", 0, 20) == 12);
                Throws<ArgumentException>(() => DataValues.Int("1,5", 0, 20));
            }
            finally { CultureInfo.CurrentCulture = prior; }
        });
        Check("DataValues.FailMutatesOriginalSignal", () => {
            var signal = Signal.Start("DataValuesFixture");
            Need(ReferenceEquals(DataValues.Fail(signal, "fixture-message"), signal));
            Need(Entries(signal).Contains("fixture-message") && signal.Failure());
        });
    }
}
