using System;
using System.Collections.Generic;
using System.Linq;
using SignalGraph;
using SovereignTrust.Adapters.Lifecycle;
using V = SignalGraph.ValueData;

partial class Program
{
    static Dictionary<string, object> RouteConfiguration(object version = null) => D("SchemaVersion", version ?? 2, "Routes", new object[] { D("Key", "source", "Address", "source-path"), D("Key", "modules", "Address", "module-path") });
    static Dictionary<string, object> Route(Dictionary<string, object> configuration, int index) => (Dictionary<string, object>)((object[])configuration["Routes"])[index];
    static void RejectRoute(object configuration, string message)
    {
        try { LifecycleValues.Normalize(configuration); }
        catch (ArgumentException error) { Need(error.Message == message, error.Message); return; }
        throw new InvalidOperationException("Expected rejection: " + message);
    }
    static void Values()
    {
        Check("Values.FirstIgnoreCaseMemberAndNullFallback", () => {
            var marker = new object(); var fallback = new object(); var dictionary = D("Value", marker, "value", "second", "Null", null);
            Need(ReferenceEquals(LifecycleValues.Get(dictionary, "VALUE"), marker), "First match identity");
            Need(LifecycleValues.Get(dictionary, "NULL", fallback) == null && ReferenceEquals(LifecycleValues.Get(dictionary, "missing", fallback), fallback), "Null versus missing fallback");
            Need(ReferenceEquals(LifecycleValues.Get(null, "missing", fallback), fallback), "Null host fallback");
        });
        Check("Values.TextDictionaryAndItemBoundaries", () => {
            Need(LifecycleValues.Text(false) == "False" && LifecycleValues.Text(true) == "True" && LifecycleValues.S(D(), "missing", "fallback") == "fallback", "Boolean/string defaults");
            var marker = new object(); var dictionary = LifecycleValues.D("Key", marker, "key", null);
            Need(dictionary.Count == 2 && ReferenceEquals(dictionary["Key"], marker) && dictionary.Keys.SequenceEqual(new[] { "Key", "key" }), "Ordinal ownership/order");
            var items = LifecycleValues.Items(new object[] { marker, null }); Need(items.Length == 2 && ReferenceEquals(items[0], marker) && items[1] == null && LifecycleValues.Items(null).Length == 0, "Items identity/null");
        });
        Check("Values.ReadResultAndMissingSeverity", () => {
            var marker = new object(); var dictionary = D("Value", marker);
            var result = LifecycleValues.Read(dictionary, "Value"); Need(!result.Failure() && ReferenceEquals(result.GetResult(), marker), "Read identity");
            var missing = LifecycleValues.Read(dictionary, "missing", "Information"); Need(!missing.Failure() && !missing.HasResult(), "Optional missing path");
        });
        Check("Values.LegacyReferenceAndNullConfiguration", () => {
            var legacy = D("addresses", new object[] { "source", "modules" }); Need(ReferenceEquals(LifecycleValues.Normalize(legacy), legacy), "Legacy early return/reference");
            RejectRoute(null, "Configuration required.");
        });
        Check("Values.NormalizedCloneAndOrderedAddresses", () => {
            var configuration = RouteConfiguration(); var nested = D("Value", 7); configuration["Extra"] = nested; var before = V.Json(configuration);
            var result = (Dictionary<string, object>)LifecycleValues.Normalize(configuration);
            Need(!ReferenceEquals(result, configuration) && V.Json(configuration) == before && !ReferenceEquals(result["Extra"], nested), "Clone/source immutability");
            Need(!result.ContainsKey("SchemaVersion") && !result.ContainsKey("Routes") && result.Comparer.Equals(StringComparer.Ordinal), "Removed schema and ordinal output");
            Need(((object[])result["Addresses"]).Cast<string>().SequenceEqual(new[] { "source-path", "module-path" }), "source/modules address order");
        });
        Check("Values.NativeVersionTypesOnly", () => {
            foreach (object version in new object[] { 2, 2L }) Need(LifecycleValues.Normalize(RouteConfiguration(version)) != null, "Native version2");
            foreach (object version in new object[] { "2", 2d, 2m, true, 1, 3L }) RejectRoute(RouteConfiguration(version), "Invalid Conduction route schema.");
            var nullVersion = RouteConfiguration(); nullVersion["SchemaVersion"] = null; RejectRoute(nullVersion, "Invalid Conduction route schema.");
        });
        Check("Values.ReservedCaseIsExact", () => {
            foreach (string key in new[] { "SchemaVersion", "Routes", "Addresses", "Address", "Resource" }) {
                var configuration = RouteConfiguration(); var value = configuration.TryGetValue(key, out var existing) ? existing : null;
                configuration.Remove(key); configuration[key.ToLowerInvariant()] = value; RejectRoute(configuration, "Wrong-case reserved field.");
            }
        });
        Check("Values.ForbiddenLegacyFieldsInSchema", () => {
            foreach (string key in new[] { "Addresses", "Address", "Resource" }) { var configuration = RouteConfiguration(); configuration[key] = null; RejectRoute(configuration, "Invalid Conduction route schema."); }
        });
        Check("Values.RoutesRequireArrayAndExactlyTwo", () => {
            foreach (object value in new object[] { null, "text", new List<object>() }) { var configuration = RouteConfiguration(); configuration["Routes"] = value; RejectRoute(configuration, "Invalid Conduction route schema."); }
            foreach (int count in new[] { 0, 1, 3 }) { var configuration = RouteConfiguration(); configuration["Routes"] = new object[count]; RejectRoute(configuration, "Exactly source/modules routes required."); }
        });
        Check("Values.RouteFieldNamesAndOrder", () => {
            foreach (string mutation in new[] { "extra", "missing", "case", "order" }) {
                var configuration = RouteConfiguration(); var route = Route(configuration, 0);
                if (mutation == "extra") route["Extra"] = "value";
                else if (mutation == "missing") route.Remove("Key");
                else if (mutation == "case") { route["key"] = route["Key"]; route.Remove("Key"); }
                else { route["Key"] = "modules"; Route(configuration, 1)["Key"] = "source"; }
                RejectRoute(configuration, "Invalid Conduction route.");
            }
        });
        Check("Values.RouteAddressTypeLiteralAndWhitespace", () => {
            foreach (int index in new[] { 0, 1 })
                foreach (object value in new object[] { null, 7, "", " ", "[Config.Value]" }) { var configuration = RouteConfiguration(); Route(configuration, index)["Address"] = value; RejectRoute(configuration, "Invalid Conduction route."); }
        });
        Check("Values.RejectionPreservesSource", () => {
            var configuration = RouteConfiguration(); Route(configuration, 1)["Key"] = "Modules"; var before = V.Json(configuration);
            RejectRoute(configuration, "Invalid Conduction route."); Need(V.Json(configuration) == before, "No mutation on reject");
        });
    }
}
