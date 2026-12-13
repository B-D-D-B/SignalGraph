using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SignalGraph;
using V = SignalGraph.ValueData;

namespace SovereignTrust.Adapters.Data;
internal static class DataValues
{
    public static object Get(object value, string name, object fallback = null)
    {
        var member = V.Members(value).FirstOrDefault(candidate =>
            string.Equals(candidate.Key, name, StringComparison.OrdinalIgnoreCase));
        return member.Key != null ? member.Value : fallback;
    }

    public static bool Has(object value, string name) =>
        V.Members(value).Any(member => string.Equals(member.Key, name, StringComparison.OrdinalIgnoreCase));

    public static bool Exact(object value, string name) => V.Members(value).Any(member => member.Key == name);

    public static string Text(object value)
    {
        if (value is bool boolean)
        {
            return boolean ? "True" : "False";
        }

        return V.Text(value);
    }

    public static string S(object value, string name, string fallback = "") => Text(Get(value, name, fallback));

    public static Dictionary<string, object> D(params object[] pairs)
    {
        var dictionary = new Dictionary<string, object>(StringComparer.Ordinal);
        for (int index = 0; index < pairs.Length; index += 2)
        {
            dictionary.Add((string)pairs[index], pairs[index + 1]);
        }

        return dictionary;
    }

    public static object[] A(object value) => V.Items(value);
    public static bool Structured(object value) => value is IDictionary;

    public static bool Truth(object value)
    {
        if (value == null)
        {
            return false;
        }

        if (value is bool boolean)
        {
            return boolean;
        }

        if (value is string text)
        {
            return text.Length != 0;
        }

        if (value is int number)
        {
            return number != 0;
        }

        return true;
    }

    public static Signal Fail(Signal op, string message) => op.LogMessage("Critical", message);

    public static int Int(object value, int min, int max)
    {
        if (value == null || value is bool ||
            !int.TryParse(Text(value), NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) ||
            number < min || number > max)
        {
            throw new ArgumentException("Invalid integer.");
        }

        return number;
    }
}
