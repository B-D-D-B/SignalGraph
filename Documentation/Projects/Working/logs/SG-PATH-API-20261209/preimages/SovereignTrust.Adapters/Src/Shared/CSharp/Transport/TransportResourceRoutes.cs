using System;
using System.Linq;
using System.Text.RegularExpressions;
using V = SignalGraph.ValueData;
using static SovereignTrust.Adapters.Transport.TransportValues;

namespace SovereignTrust.Adapters.Transport;
internal static class TransportResourceRoutes
{
    static bool Valid(object value) => value is string text && !string.IsNullOrWhiteSpace(text) && !Regex.IsMatch(text, @"\[[A-Za-z][A-Za-z0-9_.]*\.");
    static bool Exact(object value, string name) => V.Members(value).Any(member => member.Key == name);

    static void Fields(object value, params string[] names)
    {
        var keys = V.Members(value).Select(member => member.Key).ToArray();
        if (keys.Length != names.Length || keys.Any(key => !names.Contains(key, StringComparer.Ordinal)))
        {
            throw new ArgumentException("Invalid route fields.");
        }
    }

    internal static object Normalize(object configuration, string family)
    {
        if (configuration is SignalGraph.Signal signal)
        {
            configuration = signal.GetResult(true);
        }

        if (configuration == null)
        {
            throw new ArgumentException("Adapter jacket is absent.");
        }

        if (!Has(configuration, "SchemaVersion") && !Has(configuration, "Routes") && Get(configuration, "Resource") is not Array)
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
            !Exact(configuration, "Routes") || Exact(configuration, "Addresses") || Exact(configuration, "Address"))
        {
            throw new ArgumentException("Invalid route envelope.");
        }

        if (Get(configuration, "Routes") is not Array routes || routes.Length != 1 ||
            Get(configuration, "Resource") is not Array resources || resources.Length != 1)
        {
            throw new ArgumentException("Invalid route/resource count.");
        }

        var expectedResourceKey = family == "AzureStorageQueue" ? "queue" : "instrumentation";
        var resourceField = family == "AzureStorageQueue" ? "QueuePath" : "InstrumentationKey";
        var route = routes.GetValue(0);
        var resource = resources.GetValue(0);
        Fields(route, "Key", "Address", "ResourceKey");
        Fields(resource, "Key", resourceField);
        if (Get(route, "Key") is not string routeKey || routeKey != "primary" ||
            Get(route, "ResourceKey") is not string resourceKey || resourceKey != expectedResourceKey ||
            Get(resource, "Key") is not string selected || selected != expectedResourceKey ||
            !Valid(Get(route, "Address")) || !Valid(Get(resource, resourceField)))
        {
            throw new ArgumentException("Invalid route binding.");
        }

        var copy = V.Members(Clone(configuration)).ToDictionary(member => member.Key, member => member.Value, StringComparer.Ordinal);
        copy.Remove("Routes");
        copy.Remove("SchemaVersion");
        copy["Addresses"] = new object[] { Get(route, "Address") };
        copy["Resource"] = Get(resource, resourceField);
        return copy;
    }
}
