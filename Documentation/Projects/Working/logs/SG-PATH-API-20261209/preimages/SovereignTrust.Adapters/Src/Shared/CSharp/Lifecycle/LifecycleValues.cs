using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SignalGraph;
using V = SignalGraph.ValueData;

namespace SovereignTrust.Adapters.Lifecycle;
internal static class LifecycleValues
{
    internal static Signal Read(object value, string path, string level = "Critical") =>
        Paths.ResolvePathFromDictionary(value, path, level, null);

    internal static object Get(object value, string key, object fallback = null)
    {
        var member = V.Members(value).FirstOrDefault(candidate => candidate.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        return member.Key != null ? member.Value : fallback;
    }

    internal static string Text(object value)
    {
        if (value is bool boolean)
        {
            return boolean ? "True" : "False";
        }

        return V.Text(value);
    }

    internal static string S(object value, string key, string fallback = "") => Text(Get(value, key, fallback));

    internal static Dictionary<string, object> D(params object[] pairs)
    {
        var dictionary = new Dictionary<string, object>(StringComparer.Ordinal);
        for (int index = 0; index < pairs.Length; index += 2)
        {
            dictionary.Add((string)pairs[index], pairs[index + 1]);
        }

        return dictionary;
    }

    internal static object[] Items(object value) => V.Items(value);

    internal static object Normalize(object value)
    {
        if (value == null)
        {
            throw new ArgumentException("Configuration required.");
        }

        bool Has(string key) => V.Members(value).Any(member => member.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        object Exact(object host, string key) => V.Members(host).FirstOrDefault(member => member.Key == key).Value;
        if (!Has("SchemaVersion") && !Has("Routes") && Get(value, "Resource") is not Array)
        {
            return value;
        }

        foreach (var member in V.Members(value))
        {
            foreach (var key in new[] { "SchemaVersion", "Routes", "Addresses", "Address", "Resource" })
            {
                if (member.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && member.Key != key)
                {
                    throw new ArgumentException("Wrong-case reserved field.");
                }
            }
        }

        if (Exact(value, "SchemaVersion") is not int and not long || Text(Exact(value, "SchemaVersion")) != "2" ||
            Has("Addresses") || Has("Address") || Has("Resource") || Exact(value, "Routes") is not Array)
        {
            throw new ArgumentException("Invalid Conduction route schema.");
        }

        var routes = Items(Exact(value, "Routes"));
        if (routes.Length != 2)
        {
            throw new ArgumentException("Exactly source/modules routes required.");
        }

        var expectedKeys = new[] { "source", "modules" };
        var addresses = new object[2];
        for (int index = 0; index < 2; index++)
        {
            var names = V.Members(routes[index]).Select(member => member.Key).ToArray();
            if (names.Length != 2 || !names.Contains("Key", StringComparer.Ordinal) ||
                !names.Contains("Address", StringComparer.Ordinal) || Text(Exact(routes[index], "Key")) != expectedKeys[index] ||
                Exact(routes[index], "Address") is not string address || string.IsNullOrWhiteSpace(address) ||
                Regex.IsMatch(address, @"\[[A-Za-z][A-Za-z0-9_.]*\."))
            {
                throw new ArgumentException("Invalid Conduction route.");
            }

            addresses[index] = address;
        }

        var clone = V.Members(V.Clone(value)).ToDictionary(member => member.Key, member => member.Value, StringComparer.Ordinal);
        clone.Remove("SchemaVersion");
        clone.Remove("Routes");
        clone["Addresses"] = addresses;
        return clone;
    }
}
