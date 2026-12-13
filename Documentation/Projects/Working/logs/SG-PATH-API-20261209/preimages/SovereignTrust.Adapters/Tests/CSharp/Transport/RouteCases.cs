using System;
using System.Collections.Generic;
using System.Linq;
using SignalGraph;
using SovereignTrust.Adapters.Transport;
using V = SignalGraph.ValueData;
using static Program;

public static class RouteCases
{
    static Dictionary<string, object> Configuration(bool queue = true, object version = null) => TransportValues.D("SchemaVersion", version ?? 2, "Routes", new object[] { TransportValues.D("Key", "primary", "Address", "https://offline.invalid", "ResourceKey", queue ? "queue" : "instrumentation") }, "Resource", new object[] { TransportValues.D("Key", queue ? "queue" : "instrumentation", queue ? "QueuePath" : "InstrumentationKey", "owned-value") });
    static Dictionary<string, object> Route(Dictionary<string, object> configuration) => (Dictionary<string, object>)((object[])configuration["Routes"])[0];
    static Dictionary<string, object> Resource(Dictionary<string, object> configuration) => (Dictionary<string, object>)((object[])configuration["Resource"])[0];
    static void Reject(object configuration, string message, string family = "AzureStorageQueue")
    {
        try { TransportResourceRoutes.Normalize(configuration, family); }
        catch (ArgumentException error) { Need(error.Message == message, error.Message); return; }
        throw new InvalidOperationException("Expected route rejection: " + message);
    }
    public static void Run()
    {
        Check("Routes.SignalLegacyAndNull", () => {
            var legacy = TransportValues.D("Addresses", new object[] { "legacy" }, "Resource", "resource"); var signal = Signal.Start("jacket"); signal.SetResult(legacy);
            Need(ReferenceEquals(TransportResourceRoutes.Normalize(legacy, "AzureStorageQueue"), legacy) && ReferenceEquals(TransportResourceRoutes.Normalize(signal, "AzureStorageQueue"), legacy));
            Reject(null, "Adapter jacket is absent.");
        });
        Check("Routes.CloneNormalizedEnvelopeAndIdentity", () => {
            var configuration = Configuration(); var nested = TransportValues.D("Value", 7); configuration["Extra"] = nested; var before = V.Json(configuration);
            var result = (Dictionary<string, object>)TransportResourceRoutes.Normalize(configuration, "AzureStorageQueue");
            Need(!ReferenceEquals(result, configuration) && !ReferenceEquals(result["Extra"], nested) && V.Json(configuration) == before);
            Need(!result.ContainsKey("Routes") && !result.ContainsKey("SchemaVersion") && result.Comparer.Equals(StringComparer.Ordinal) && (string)result["Resource"] == "owned-value" && (string)((object[])result["Addresses"])[0] == "https://offline.invalid");
        });
        Check("Routes.NativeTypedVersion", () => {
            foreach (object version in new object[] { 2, 2L }) Need(TransportResourceRoutes.Normalize(Configuration(version: version), "AzureStorageQueue") != null);
            foreach (object version in new object[] { "2", 2d, true, 1, 3L }) Reject(Configuration(version: version), "Invalid route envelope.");
            var missing = Configuration(); missing.Remove("SchemaVersion"); Reject(missing, "Invalid route envelope.");
        });
        Check("Routes.ReservedNamesRequireExactCase", () => {
            foreach (string name in new[] { "SchemaVersion", "Routes", "Addresses", "Address", "Resource" }) { var configuration = Configuration(); var value = configuration.TryGetValue(name, out var existing) ? existing : null; configuration.Remove(name); configuration[name.ToLowerInvariant()] = value; Reject(configuration, "Wrong-case reserved field."); }
        });
        Check("Routes.MixedLegacyEnvelopeRejected", () => {
            foreach (string name in new[] { "Addresses", "Address" }) { var configuration = Configuration(); configuration[name] = null; Reject(configuration, "Invalid route envelope."); }
        });
        Check("Routes.ArrayAndSingleCardinality", () => {
            foreach (string name in new[] { "Routes", "Resource" })
                foreach (object value in new object[] { null, "text", new List<object>(), Array.Empty<object>(), new object[] { null, null } }) { var configuration = Configuration(); configuration[name] = value; Reject(configuration, "Invalid route/resource count."); }
        });
        Check("Routes.ExactFieldSets", () => {
            foreach (bool route in new[] { false, true })
                foreach (string mutation in new[] { "extra", "case", "missing" }) { var configuration = Configuration(); var row = route ? Route(configuration) : Resource(configuration); if (mutation == "extra") row["Extra"] = "value"; else { var key = row["Key"]; row.Remove("Key"); if (mutation == "case") row["key"] = key; } Reject(configuration, "Invalid route fields."); }
        });
        Check("Routes.BindingKeysAreExactNativeStrings", () => {
            foreach (string field in new[] { "Key", "ResourceKey", "Resource.Key" }) { var configuration = Configuration(); if (field == "Resource.Key") Resource(configuration)["Key"] = "Queue"; else Route(configuration)[field] = field == "Key" ? "Primary" : "Queue"; Reject(configuration, "Invalid route binding."); }
        });
        Check("Routes.LiteralTextBindingsRequired", () => {
            foreach (bool address in new[] { false, true })
                foreach (object value in new object[] { null, 7, "", " ", "[Config.Value]" }) { var configuration = Configuration(); (address ? Route(configuration) : Resource(configuration))[address ? "Address" : "QueuePath"] = value; Reject(configuration, "Invalid route binding."); }
        });
        Check("Routes.ExactQueueFamilyElseInstrumentation", () => {
            foreach (string family in new[] { "AzureApplicationInsights", "azurestoragequeue", "unknown" }) Need(TransportResourceRoutes.Normalize(Configuration(queue: false), family) != null);
            Reject(Configuration(), "Invalid route fields.", "azurestoragequeue");
        });
        Check("Routes.RejectionDoesNotMutateSource", () => {
            var configuration = Configuration(); Route(configuration)["ResourceKey"] = "wrong"; var before = V.Json(configuration); Reject(configuration, "Invalid route binding."); Need(V.Json(configuration) == before);
        });
    }
}
