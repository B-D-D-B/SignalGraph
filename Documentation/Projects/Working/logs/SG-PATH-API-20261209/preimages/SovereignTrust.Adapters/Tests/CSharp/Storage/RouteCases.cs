using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SignalGraph;
using SovereignTrust.Adapters.Storage;
using V = SignalGraph.ValueData;
using static Program;

public static class RouteCases
{
    static Dictionary<string, object> Local(object version = null) => StorageValues.D("SchemaVersion", version ?? 2, "Routes", new object[] { StorageValues.D("Key", "primary", "Address", "owned-path") });
    static Dictionary<string, object> Cloud(string family)
    {
        bool vault = family == "AzureKeyVault"; string key = vault ? "vault" : "container";
        return StorageValues.D("SchemaVersion", 2, "Routes", new object[] { StorageValues.D("Key", "primary", "Address", vault ? "https://fixture.vault.azure.net" : "https://storage.invalid", "ResourceKey", key) }, "Resource", new object[] { StorageValues.D("Key", key, vault ? "Vault" : "Container", vault ? "fixture" : "CaseContainer") });
    }
    static Dictionary<string, object> Row(Dictionary<string, object> configuration) => (Dictionary<string, object>)((object[])configuration["Routes"])[0];
    static void Reject(object configuration, string message, string family = "LocalFileSystem")
    {
        try { StorageResourceRoutes.Normalize(configuration, family); }
        catch (ArgumentException error) { Need(error.Message == message, error.Message); return; }
        throw new InvalidOperationException("Expected rejection: " + message);
    }
    public static void Run()
    {
        Check("Routes.LegacySignalAndExactCaseIdentity", () => {
            var legacy = StorageValues.D("schemaversion", 2, "routes", new object[] { "ignored" });
            Need(ReferenceEquals(StorageResourceRoutes.Normalize(legacy, "LocalFileSystem"), legacy), "Exact-field legacy early return");
            var signal = Signal.Start("storage-jacket"); signal.SetResult(legacy);
            Need(ReferenceEquals(StorageResourceRoutes.Normalize(signal, "LocalFileSystem"), legacy), "Signal result unwrapping");
            Reject(null, "Storage jacket is absent.");
        });
        Check("Routes.LocalCloneAndSourceOwnership", () => {
            var configuration = Local(); var extra = StorageValues.D("Value", 7); configuration["Extra"] = extra; var before = V.Json(configuration);
            var result = (IDictionary)StorageResourceRoutes.Normalize(configuration, "LocalFileSystem");
            Need(!ReferenceEquals(result, configuration) && !ReferenceEquals(result["Extra"], extra) && V.Json(configuration) == before, "Clone/source ownership");
            Need(!result.Contains("Routes") && !result.Contains("SchemaVersion") && (string)((object[])result["Addresses"])[0] == "owned-path", "Normalized envelope");
        });
        Check("Routes.NativeVersionAndMixedEnvelope", () => {
            foreach (object version in new object[] { 2, 2L }) Need(StorageResourceRoutes.Normalize(Local(version), "LocalFileSystem") != null, "Native typed version2");
            foreach (object version in new object[] { "2", true, 2d, 1, 3L }) Reject(Local(version), "Storage v2 jacket has an invalid or mixed envelope.");
            foreach (string field in new[] { "Addresses", "Address" }) { var configuration = Local(); configuration[field] = null; Reject(configuration, "Storage v2 jacket has an invalid or mixed envelope."); }
        });
        Check("Routes.ArrayAndFamilyCardinality", () => {
            var nonArray = Local(); nonArray["Routes"] = new List<object>(); Reject(nonArray, "Array required.");
            var empty = Local(); empty["Routes"] = Array.Empty<object>(); Reject(empty, "Storage v2 Routes are invalid.");
            var multiple = Local(); multiple["Routes"] = new object[] { Row(multiple), StorageValues.D("Key", "secondary", "Address", "other-path") };
            Reject(multiple, "Storage v2 Routes are invalid.");
            var normalized = (IDictionary)StorageResourceRoutes.Normalize(multiple, "EmbeddedFileSystem");
            Need(((object[])normalized["Addresses"]).Cast<string>().SequenceEqual(new[] { "owned-path", "other-path" }), "Embedded ordered multiple routes");
            Reject(multiple, "Storage v2 Routes are invalid.", "embeddedfilesystem");
        });
        Check("Routes.ExactFieldsAndPrimaryKey", () => {
            foreach (string change in new[] { "case", "extra", "missing" }) {
                var configuration = Local(); var row = Row(configuration);
                if (change == "extra") row["Extra"] = "value"; else { row.Remove("Key"); if (change == "case") row["key"] = "primary"; }
                Reject(configuration, "Storage v2 Route fields are invalid.");
            }
            var primaryCase = Local(); Row(primaryCase)["Key"] = "Primary"; Reject(primaryCase, "Storage v2 Route is invalid.");
        });
        Check("Routes.EmbeddedKeysAreIgnoreCaseUnique", () => {
            var configuration = Local(); configuration["Routes"] = new object[] { Row(configuration), StorageValues.D("Key", "PRIMARY", "Address", "other-path") };
            Reject(configuration, "Storage v2 Route is invalid.", "EmbeddedFileSystem");
        });
        Check("Routes.LiteralAddressRequired", () => {
            foreach (object address in new object[] { null, 7, "", " ", "[Config.Value]" }) { var configuration = Local(); Row(configuration)["Address"] = address; Reject(configuration, "Storage v2 Route is invalid."); }
        });
        Check("Routes.FilesystemMustNotReferenceResource", () => {
            var configuration = Local(); configuration["Resource"] = null; Reject(configuration, "Storage v2 filesystem Route must not reference a Resource.");
            var rowReference = Local(); Row(rowReference)["ResourceKey"] = "container"; Reject(rowReference, "Storage v2 Route fields are invalid.");
        });
        Check("Routes.CloudReferenceCardinalityAndExactFields", () => {
            foreach (string family in new[] { "AzureStorageAccount", "AzureKeyVault" }) {
                foreach (string change in new[] { "count", "field", "reference", "key" }) {
                    var configuration = Cloud(family); var resources = (object[])configuration["Resource"]; var resource = (Dictionary<string, object>)resources[0];
                    if (change == "count") configuration["Resource"] = new object[] { resource, resource };
                    else if (change == "field") { var value = resource["Key"]; resource.Remove("Key"); resource["key"] = value; }
                    else if (change == "reference") Row(configuration)["ResourceKey"] = "wrong";
                    else resource["Key"] = "wrong";
                    Reject(configuration, "Storage v2 Resource reference is invalid.", family);
                }
            }
        });
        Check("Routes.VaultBindingRequiresHttpsRootAndMatchingName", () => {
            foreach (string address in new[] { "http://fixture.vault.azure.net", "https://other.vault.azure.net", "https://fixture.vault.azure.net/path", "not-a-uri" }) {
                var configuration = Cloud("AzureKeyVault"); Row(configuration)["Address"] = address; Reject(configuration, "Storage v2 Vault route does not match its Resource.", "AzureKeyVault");
            }
            var badName = Cloud("AzureKeyVault"); ((Dictionary<string, object>)((object[])badName["Resource"])[0])["Vault"] = "bad.name"; Reject(badName, "Storage v2 Vault route does not match its Resource.", "AzureKeyVault");
            var caseHost = Cloud("AzureKeyVault"); Row(caseHost)["Address"] = "https://FIXTURE.vault.azure.net/"; Need(StorageResourceRoutes.Normalize(caseHost, "AzureKeyVault") != null, "Ordinal-ignore-case host");
        });
        Check("Routes.RejectedInputRemainsUnchanged", () => {
            var configuration = Cloud("AzureStorageAccount"); Row(configuration)["ResourceKey"] = "wrong"; var before = V.Json(configuration);
            Reject(configuration, "Storage v2 Resource reference is invalid.", "AzureStorageAccount"); Need(V.Json(configuration) == before, "No mutation on reject");
        });
    }
}
