using System;
using System.Collections.Generic;
using System.Linq;
using SignalGraph;
using SovereignTrust.Adapters.Data;
using static DataChecks;

public static class DataRouteCases
{
    static Dictionary<string, object> Configuration(object version = null, string database = "reviewed_db") => D(
        "SchemaVersion", version ?? 2,
        "Routes", new object[] { D("Key", "primary", "Address", "reviewed.database.windows.net", "ResourceKey", "database") },
        "Resource", new object[] { D("Key", "database", "Database", database) });
    static Dictionary<string, object> Route(Dictionary<string, object> configuration) => (Dictionary<string, object>)((object[])configuration["Routes"])[0];
    static Dictionary<string, object> Resource(Dictionary<string, object> configuration) => (Dictionary<string, object>)((object[])configuration["Resource"])[0];
    static void Reject(object configuration, string message, string family = "AzureSql")
    {
        try { DataResourceRoutes.Normalize(configuration, family); }
        catch (ArgumentException error) { Need(error.Message == message, error.Message); return; }
        throw new InvalidOperationException("Expected route rejection: " + message);
    }

    public static void Run()
    {
        Check("DataRoutes.LegacyReferenceAndEarlyReturn", () => {
            var legacy = D("addresses", new object[] { "legacy" }, "Resource", "db");
            Need(ReferenceEquals(DataResourceRoutes.Normalize(legacy, "AzureSql"), legacy));
            var empty = D(); Need(ReferenceEquals(DataResourceRoutes.Normalize(empty, "AzureSql"), empty));
        });
        Check("DataRoutes.NullConfiguration", () => Reject(null, "Configuration required."));
        Check("DataRoutes.CloneNormalizationAndSourceImmutability", () => {
            var configuration = Configuration(); var nested = D("Value", 7); configuration["Extra"] = nested;
            var original = ValueData.Json(configuration);
            var normalized = (Dictionary<string, object>)DataResourceRoutes.Normalize(configuration, "AzureSql");
            Need(!ReferenceEquals(configuration, normalized) && ValueData.Json(configuration) == original);
            Need(!normalized.ContainsKey("Routes") && !normalized.ContainsKey("SchemaVersion"));
            Need((string)normalized["Resource"] == "reviewed_db" && (string)((object[])normalized["Addresses"])[0] == "reviewed.database.windows.net");
            Need(!ReferenceEquals(normalized["Extra"], nested) && normalized.Comparer.Equals(StringComparer.Ordinal));
        });
        Check("DataRoutes.NativeIntOrLongVersionOnly", () => {
            foreach (object version in new object[] { 2, 2L }) Need(DataResourceRoutes.Normalize(Configuration(version), "AzureSql") != null);
            foreach (object version in new object[] { "2", 2d, 2m, true, 1, 3L }) Reject(Configuration(version), "Invalid route schema.");
            var missing = Configuration(); missing.Remove("SchemaVersion"); Reject(missing, "Invalid route schema.");
        });
        Check("DataRoutes.ReservedCaseIsExact", () => {
            foreach (string field in new[] { "SchemaVersion", "Routes", "Resource", "Addresses", "Address" }) {
                var configuration = Configuration();
                var value = configuration.TryGetValue(field, out var existing) ? existing : "forbidden";
                configuration.Remove(field); configuration[field.ToLowerInvariant()] = value;
                Reject(configuration, "Wrong-case reserved field.");
            }
        });
        Check("DataRoutes.LegacyFieldsForbiddenInSchema", () => {
            foreach (string field in new[] { "Addresses", "Address" }) { var configuration = Configuration(); configuration[field] = null; Reject(configuration, "Invalid route schema."); }
        });
        Check("DataRoutes.ArraysRequired", () => {
            foreach (string field in new[] { "Routes", "Resource" })
                foreach (object value in new object[] { null, "text", new List<object>(), D() }) {
                    var configuration = Configuration(); configuration[field] = value; Reject(configuration, "Array routes/resources required.");
                }
        });
        Check("DataRoutes.SingleRouteAndResource", () => {
            foreach (string field in new[] { "Routes", "Resource" }) {
                var empty = Configuration(); empty[field] = Array.Empty<object>(); Reject(empty, "Invalid route cardinality.");
                var multiple = Configuration(); var item = ((object[])multiple[field])[0]; multiple[field] = new object[] { item, item }; Reject(multiple, "Invalid route cardinality.");
            }
        });
        Check("DataRoutes.FieldNamesAndCardinality", () => {
            foreach (bool route in new[] { true, false })
                foreach (string mutation in new[] { "extra", "missing", "case" }) {
                    var configuration = Configuration(); var fields = route ? Route(configuration) : Resource(configuration);
                    if (mutation == "extra") fields["Extra"] = "x";
                    else { var key = fields["Key"]; fields.Remove("Key"); if (mutation == "case") fields["key"] = key; }
                    Reject(configuration, "Invalid route fields.");
                }
        });
        Check("DataRoutes.BindingValuesAreExact", () => {
            foreach (string field in new[] { "Key", "ResourceKey", "Resource.Key" }) {
                var configuration = Configuration();
                if (field == "Resource.Key") Resource(configuration)["Key"] = "Database";
                else Route(configuration)[field] = field == "Key" ? "Primary" : "Database";
                Reject(configuration, "Invalid route binding.");
            }
        });
        Check("DataRoutes.AddressAndDatabaseMustBeLiteralText", () => {
            foreach (bool address in new[] { true, false })
                foreach (object value in new object[] { null, 2, "", " ", "[Config.Value]" }) {
                    var configuration = Configuration(); (address ? Route(configuration) : Resource(configuration))[address ? "Address" : "Database"] = value;
                    Reject(configuration, "Invalid route binding.");
                }
        });
        Check("DataRoutes.SqlDatabaseAndExactFamilyRules", () => {
            foreach (string database in new[] { "a", "a-b_c", new string('a', 128) }) Need(DataResourceRoutes.Normalize(Configuration(database: database), "AzureSql") != null);
            foreach (string database in new[] { "bad.name", "_bad", new string('a', 129) }) Reject(Configuration(database: database), "Invalid SQL database.");
            foreach (string family in new[] { "AzureDataExplorer", "azuresql", "unknown" }) Need(DataResourceRoutes.Normalize(Configuration(database: "bad.name"), family) != null);
        });
        Check("DataRoutes.RejectionDoesNotMutateInput", () => {
            var configuration = Configuration(database: "bad.name"); var original = ValueData.Json(configuration);
            Reject(configuration, "Invalid SQL database."); Need(ValueData.Json(configuration) == original);
        });
        Check("DataRoutes.ProviderConstructAcceptsNormalizedRoutes", () => {
            var sql = new AzureSqlAdapter(_ => new RecordingSqlConnection());
            Need(sql.Construct(Configuration()).Success());
            var adx = new AzureDataExplorerAdapter(null, () => new RecordingAdxHandler(), null);
            var configuration = Configuration(database: "db"); Route(configuration)["Address"] = "https://free-test.westus3.kusto.windows.net";
            Need(adx.Construct(configuration).Success());
        });
    }
}
