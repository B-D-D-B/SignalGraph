using System;
using System.Linq;
using System.Text.RegularExpressions;
using V = SignalGraph.ValueData;
using static SovereignTrust.Adapters.Data.DataValues;

namespace SovereignTrust.Adapters.Data;
internal static class DataResourceRoutes
{
    static bool Valid(object value) => value is string text && !string.IsNullOrWhiteSpace(text) &&
        !Regex.IsMatch(text, @"\[[A-Za-z][A-Za-z0-9_.]*\.");

    static void Fields(object value, params string[] fields)
    {
        var keys = V.Members(value).Select(member => member.Key).ToArray();
        if (keys.Length != fields.Length || keys.Any(key => !fields.Contains(key, StringComparer.Ordinal)))
        {
            throw new ArgumentException("Invalid route fields.");
        }
    }

    public static object Normalize(object configuration, string family)
    {
        if (configuration == null)
        {
            throw new ArgumentException("Configuration required.");
        }

        if (!Has(configuration, "SchemaVersion") && !Has(configuration, "Routes") &&
            Get(configuration, "Resource") is not Array)
        {
            return configuration;
        }

        foreach (var name in V.Members(configuration).Select(member => member.Key))
        {
            foreach (var reserved in new[] { "SchemaVersion", "Routes", "Addresses", "Address", "Resource" })
            {
                if (name.Equals(reserved, StringComparison.OrdinalIgnoreCase) && name != reserved)
                {
                    throw new ArgumentException("Wrong-case reserved field.");
                }
            }
        }

        if (Get(configuration, "SchemaVersion") is not int and not long || S(configuration, "SchemaVersion") != "2" ||
            Has(configuration, "Addresses") || Has(configuration, "Address"))
        {
            throw new ArgumentException("Invalid route schema.");
        }

        if (Get(configuration, "Routes") is not Array || Get(configuration, "Resource") is not Array)
        {
            throw new ArgumentException("Array routes/resources required.");
        }

        var routes = A(Get(configuration, "Routes"));
        var resources = A(Get(configuration, "Resource"));
        if (routes.Length != 1 || resources.Length != 1)
        {
            throw new ArgumentException("Invalid route cardinality.");
        }

        Fields(routes[0], "Key", "Address", "ResourceKey");
        Fields(resources[0], "Key", "Database");
        if (S(routes[0], "Key") != "primary" || S(routes[0], "ResourceKey") != "database" ||
            S(resources[0], "Key") != "database" || !Valid(Get(routes[0], "Address")) ||
            !Valid(Get(resources[0], "Database")))
        {
            throw new ArgumentException("Invalid route binding.");
        }

        var database = S(resources[0], "Database");
        if (family == "AzureSql" && !Regex.IsMatch(database, @"^[A-Za-z0-9][A-Za-z0-9_-]{0,127}$"))
        {
            throw new ArgumentException("Invalid SQL database.");
        }

        var result = V.Members(V.Clone(configuration)).ToDictionary(member => member.Key, member => member.Value, StringComparer.Ordinal);
        result.Remove("Routes");
        result.Remove("SchemaVersion");
        result["Addresses"] = new object[] { Get(routes[0], "Address") };
        result["Resource"] = database;
        return result;
    }
}
