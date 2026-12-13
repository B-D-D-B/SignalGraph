using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Xml;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SignalGraph
{
public static class ValueData
{
    public static System.Collections.Specialized.OrderedDictionary NewDictionary() => new System.Collections.Specialized.OrderedDictionary(StringComparer.OrdinalIgnoreCase);
    public static string Text(object value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
    public static object[] Items(object value)
    {
        return value is IEnumerable e && !(value is string) && !(value is IDictionary) ? e.Cast<object>().ToArray() : value == null ? Array.Empty<object>() : new[]
        {
            value
        };
    }

    public static IEnumerable<KeyValuePair<string, object>> Members(object value)
    {
        if (value is IDictionary dictionary)
            foreach (DictionaryEntry entry in dictionary)
                yield return new KeyValuePair<string, object>(Text(entry.Key), entry.Value);
    }

    public static object JsonValue(object value)
    {
        if (value is Signal || value is SignalGraph.Graph)
            throw new ArgumentException("A live Signal/Graph is not a JSON value clone.");
        if (value is XmlNode node)
            return node.OuterXml;
        if (value is IDictionary)
        {
            var d = ValueData.NewDictionary();
            foreach (var p in Members(value))
                d[p.Key] = JsonValue(p.Value);
            return d;
        }

        if (value is IEnumerable list && !(value is string))
            return list.Cast<object>().Select(JsonValue).ToArray();
        return value;
    }

    public static object FromToken(JToken token)
    {
        if (token is JObject obj) return Object(obj);
        if (token is JArray array) return array.Select(FromToken).ToArray();
        if (token is JValue value) return value.Value;
        return null;
    }
    static object Object(JObject obj)
    {
        var d = ValueData.NewDictionary();
        foreach (var p in obj.Properties())
            d[p.Name] = FromToken(p.Value);
        return d;
    }

    public static string Json(object value, bool pretty = false) => JsonConvert.SerializeObject(JsonValue(value), pretty ? Newtonsoft.Json.Formatting.Indented : Newtonsoft.Json.Formatting.None);
    public static object Parse(string json) => FromToken(JToken.Parse(json));
    public static object Clone(object value) => Parse(Json(value));
    public static bool Truth(object value)
    {
        if (value == null)
            return false;
        if (value is bool b)
            return b;
        if (value is string s)
            return s.Length > 0;
        if (value is Array a)
            return a.Length > 1 || a.Length == 1 && Truth(a.GetValue(0));
        if (value is IConvertible && !(value is DateTime))
        {
            try
            {
                return Convert.ToDouble(value, CultureInfo.InvariantCulture) != 0;
            }
            catch
            {
            }
        }

        return true;
    }

    public static object Dictionary(params object[] pairs)
    {
        var d = ValueData.NewDictionary();
        for (int i = 0; i < pairs.Length; i += 2)
            d[Text(pairs[i])] = pairs[i + 1];
        return d;
    }
}
}
