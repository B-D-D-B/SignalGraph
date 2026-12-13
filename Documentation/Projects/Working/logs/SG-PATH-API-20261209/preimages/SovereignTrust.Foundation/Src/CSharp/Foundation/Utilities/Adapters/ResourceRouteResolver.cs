using System;
using System.Collections;
using System.Linq;
using System.Text.RegularExpressions;
using SignalGraph;
using V = SignalGraph.ValueData;

namespace SovereignTrust.Foundation.Utilities.Adapters;

public static class ResourceRouteResolver
{
    static object Get(object value, string name) => V.Members(value).FirstOrDefault(p => p.Key == name).Value;
    static bool Has(object value, string name) => V.Members(value).Any(p => p.Key == name);
    public static bool IsVersioned(object value) => V.Members(value).Any(p => p.Key.Equals("SchemaVersion", StringComparison.OrdinalIgnoreCase) || p.Key.Equals("Routes", StringComparison.OrdinalIgnoreCase)) || Get(value, "Resource") is Array;
    public static string Family(string kind, string provider)
    {
        if (kind.Equals("Conduction", StringComparison.OrdinalIgnoreCase) && provider.Equals("ST", StringComparison.OrdinalIgnoreCase))
        {
            return "Conduction_ST";
        }
        return (kind.ToLowerInvariant(), provider.ToLowerInvariant()) switch
        {
            ("satellite", "azureapplicationinsights") => "AzureApplicationInsights",
            ("queue", "azurestoragequeue") => "AzureStorageQueue",
            ("data", "azuredataexplorer") => "AzureDataExplorer",
            ("data", "azuresql") => "AzureSql",
            _ => null
        };
    }
    public static Signal Normalize(object jacket, string family, bool allowUnresolved = false, bool validateNormalizedV2 = false)
    {
        var operation = Signal.Start("Resolve-RemainingResourceRoutesJacket");
        Signal Fail(string message) => operation.LogMessage("Critical", message);
        try
        {
            var value = jacket is Signal signal ? signal.GetResult(true) : jacket;
            if (value == null)
            {
                return Fail("Adapter jacket is absent.");
            }
            var canonicalFamily = new[] { "AzureApplicationInsights", "AzureStorageQueue", "AzureDataExplorer", "AzureSql", "Conduction_ST" }.FirstOrDefault(f => f.Equals(family, StringComparison.OrdinalIgnoreCase));
            if (canonicalFamily == null)
            {
                return Fail("Unsupported remaining resource route family.");
            }
            family = canonicalFamily;
            var resourceField = family switch
            {
                "AzureApplicationInsights" => "InstrumentationKey",
                "AzureStorageQueue" => "QueuePath",
                "AzureDataExplorer" or "AzureSql" => "Database",
                _ => null
            };
            var resourceKey = family switch
            {
                "AzureApplicationInsights" => "instrumentation",
                "AzureStorageQueue" => "queue",
                "AzureDataExplorer" or "AzureSql" => "database",
                _ => null
            };
            var expectedRouteKeys = family == "Conduction_ST" ? new[] { "source", "modules" } : new[] { "primary" };
            bool HasUnresolvedToken(object item) => item is string text && Regex.IsMatch(text, @"\[[A-Za-z][A-Za-z0-9_.]*\.");
            bool IsValidText(object item) => item is string text && !string.IsNullOrWhiteSpace(text) && (allowUnresolved || !HasUnresolvedToken(text));
            bool IsSqlDatabaseName(object item) => item is string text && Regex.IsMatch(text, @"^[A-Za-z0-9][A-Za-z0-9_-]{0,127}$");
            if (validateNormalizedV2)
            {
                if (Get(value, "Addresses") is not Array addresses || addresses.Length != expectedRouteKeys.Length || addresses.Cast<object>().Any(a => !IsValidText(a)))
                {
                    return Fail("Adapter v2 selected Address is invalid after hydration.");
                }
                if (resourceField != null && (!IsValidText(Get(value, "Resource")) || family == "AzureSql" && !IsSqlDatabaseName(Get(value, "Resource"))))
                {
                    return Fail("Adapter v2 selected Resource is invalid after hydration.");
                }
                operation.SetResult(value);
                return operation;
            }
            if (!IsVersioned(value))
            {
                operation.SetResult(value);
                return operation;
            }
            var reserved = new[] { "SchemaVersion", "Routes", "Addresses", "Address", "Resource" };
            if (V.Members(value).Any(p => reserved.Any(r => r.Equals(p.Key, StringComparison.OrdinalIgnoreCase) && r != p.Key)))
            {
                return Fail("Adapter v2 jacket has a wrong-case reserved field.");
            }
            var version = Get(value, "SchemaVersion");
            if (version is not (int or long) || Convert.ToInt64(version) != 2 || !Has(value, "Routes") || Has(value, "Addresses") || Has(value, "Address"))
            {
                return Fail("Adapter v2 jacket has an invalid or mixed envelope.");
            }
            if (Get(value, "Routes") is not Array routes || routes.Length != expectedRouteKeys.Length)
            {
                return Fail("Adapter v2 route count is invalid.");
            }
            var selectedAddresses = new object[expectedRouteKeys.Length];
            for (var i = 0; i < routes.Length; i++)
            {
                var route = routes.GetValue(i);
                var allowed = resourceField == null ? new[] { "Key", "Address" } : new[] { "Key", "Address", "ResourceKey" };
                var routeFields = V.Members(route).Select(p => p.Key).ToArray();
                if (routeFields.Length != allowed.Length || routeFields.Any(n => !allowed.Contains(n)) || Get(route, "Key") is not string key || key != expectedRouteKeys[i] || !IsValidText(Get(route, "Address")))
                {
                    return Fail("Adapter v2 Route is invalid.");
                }
                if (resourceField != null && (Get(route, "ResourceKey") is not string reference || reference != resourceKey))
                {
                    return Fail("Adapter v2 Resource reference is invalid.");
                }
                selectedAddresses[i] = Get(route, "Address");
            }
            object resource = null;
            if (resourceField == null)
            {
                if (Has(value, "Resource"))
                {
                    return Fail("Adapter v2 Resource is unexpected.");
                }
            }
            else
            {
                if (Get(value, "Resource") is not Array resources || resources.Length != 1)
                {
                    return Fail("Adapter v2 Resource is invalid.");
                }
                var resourceRow = resources.GetValue(0);
                var resourceFields = V.Members(resourceRow).Select(p => p.Key).ToArray();
                if (resourceFields.Length != 2 || resourceFields.Any(n => n != "Key" && n != resourceField) || Get(resourceRow, "Key") is not string key || key != resourceKey || !IsValidText(Get(resourceRow, resourceField)))
                {
                    return Fail("Adapter v2 Resource payload is invalid.");
                }
                resource = Get(resourceRow, resourceField);
                if (family == "AzureSql" && !(allowUnresolved && HasUnresolvedToken(resource)) && !IsSqlDatabaseName(resource))
                {
                    return Fail("Adapter v2 SQL database name is invalid.");
                }
            }
            var copy = (IDictionary)V.Clone(value);
            copy.Remove("Routes");
            copy.Remove("SchemaVersion");
            copy["Addresses"] = selectedAddresses;
            if (resourceField != null)
            {
                copy["Resource"] = resource;
            }
            operation.SetResult(copy);
        }
        catch
        {
            operation.LogMessage("Critical", "Adapter v2 jacket could not be resolved.");
        }
        return operation;
    }
}
