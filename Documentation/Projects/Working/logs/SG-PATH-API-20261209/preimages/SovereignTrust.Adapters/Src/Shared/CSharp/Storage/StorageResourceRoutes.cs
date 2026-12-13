using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SignalGraph;
using V = SignalGraph.ValueData;
using static SovereignTrust.Adapters.Storage.StorageValues;

namespace SovereignTrust.Adapters.Storage;
public static class StorageResourceRoutes
{
    public static object Normalize(object configuration, string family)
    {
        var value = configuration is Signal signal ? signal.GetResult(true) : configuration;
        if (value == null)
        {
            throw new ArgumentException("Storage jacket is absent.");
        }

        bool Valid(object field) => field is string text && !string.IsNullOrWhiteSpace(text) && !Regex.IsMatch(text, @"\[[A-Za-z][A-Za-z0-9_.]*\.");
        object Exact(object host, string name) => Get(host, name, true);
        var version = Exact(value, "SchemaVersion");
        if (version == null && !Has(value, "Routes", true) && Exact(value, "Resource") is not System.Array)
        {
            return value;
        }

        if (version is not (int or long) || Convert.ToInt64(version) != 2 || !Has(value, "Routes", true) ||
            Has(value, "Addresses", true) || Has(value, "Address", true))
        {
            throw new ArgumentException("Storage v2 jacket has an invalid or mixed envelope.");
        }

        var routes = Array(Exact(value, "Routes"));
        if (routes.Length < 1 || family != "EmbeddedFileSystem" && routes.Length != 1)
        {
            throw new ArgumentException("Storage v2 Routes are invalid.");
        }

        var cloud = family is "AzureStorageAccount" or "AzureKeyVault";
        var allowedFields = cloud ? new[] { "Key", "Address", "ResourceKey" } : new[] { "Key", "Address" };
        var routeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < routes.Length; index++)
        {
            var row = routes[index];
            var fields = V.Members(row).Select(member => member.Key).ToArray();
            if (row == null || row is string || fields.Length != allowedFields.Length ||
                fields.Any(field => !allowedFields.Contains(field, StringComparer.Ordinal)))
            {
                throw new ArgumentException("Storage v2 Route fields are invalid.");
            }

            if (Exact(row, "Key") is not string key || string.IsNullOrWhiteSpace(key) || index == 0 && key != "primary" ||
                !routeKeys.Add(key) || !Valid(Exact(row, "Address")))
            {
                throw new ArgumentException("Storage v2 Route is invalid.");
            }
        }

        object resource = null;
        if (cloud)
        {
            var resourceKey = family == "AzureKeyVault" ? "vault" : "container";
            var resourceField = family == "AzureKeyVault" ? "Vault" : "Container";
            var resources = Array(Exact(value, "Resource"));
            if (resources.Length != 1 || V.Members(resources[0]).Count() != 2 ||
                V.Members(resources[0]).Any(member => member.Key != "Key" && member.Key != resourceField) ||
                !Equals(Exact(resources[0], "Key"), resourceKey) || !Equals(Exact(routes[0], "ResourceKey"), resourceKey) ||
                !Valid(Exact(resources[0], resourceField)))
            {
                throw new ArgumentException("Storage v2 Resource reference is invalid.");
            }

            resource = Exact(resources[0], resourceField);
            if (family == "AzureKeyVault" && (!Regex.IsMatch(Text(resource), "^[A-Za-z0-9-]+$") ||
                !Uri.TryCreate(Text(Exact(routes[0], "Address")), UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                uri.AbsolutePath.Trim('/') != "" || !uri.Host.Equals(resource + ".vault.azure.net", StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("Storage v2 Vault route does not match its Resource.");
            }
        }
        else if (Has(value, "Resource", true) || Has(routes[0], "ResourceKey", true))
        {
            throw new ArgumentException("Storage v2 filesystem Route must not reference a Resource.");
        }

        var normalized = (IDictionary)V.Clone(value);
        normalized.Remove("Routes");
        normalized.Remove("SchemaVersion");
        normalized["Addresses"] = routes.Select(row => Exact(row, "Address")).ToArray();
        if (cloud)
        {
            normalized["Resource"] = resource;
        }

        return normalized;
    }
}
