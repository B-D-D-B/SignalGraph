using SignalGraph;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using V = SignalGraph.ValueData;

namespace SDAFusion.Adapters.Domain;
internal static class D
{
    internal static object Get(object o, string p, object fallback = null) => Paths.Read(o, p, fallback);
    internal static string Text(object o) => V.Text(o);
    internal static string Str(object o, string p, string fallback = "") => V.Text(Get(o, p, fallback) ?? fallback);
    internal static object[] Items(object o) => V.Items(o);
    internal static bool Truth(object o) => V.Truth(o);
    internal static Dictionary<string, object> Map(params object[] kv)
    {
        var dictionary = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        for (int pairIndex = 0; pairIndex < kv.Length; pairIndex += 2)
            dictionary[(string)kv[pairIndex]] = kv[pairIndex + 1];
        return dictionary;
    }

    internal static void Set(object o, string k, object value) => Paths.WriteMember(o, k, value);
    internal static void Need(bool condition, string why)
    {
        if (!condition)
            throw new InvalidOperationException(why);
    }

    internal static JToken Token(object value, int depth = 0)
    {
        if (value == null)
            return JValue.CreateNull();
        if (depth > 100)
            throw new InvalidOperationException("Source JSON depth limit.");
        if (value is JToken token)
            return token.DeepClone();
        if (value is string textValue)
            return new JValue(textValue);
        if (value is char characterValue)
            return new JValue(characterValue.ToString());
        if (value is ValueType)
            return JToken.FromObject(value);
        if (value is IDictionary dictionary)
        {
            var o = new JObject();
            foreach (DictionaryEntry entry in dictionary)
                o.Add(Text(entry.Key), Token(entry.Value, depth + 1));
            return o;
        }

        if (value is IEnumerable enumerable)
        {
            var array = new JArray();
            foreach (var element in enumerable)
                array.Add(Token(element, depth + 1));
            return array;
        }

        var record = new JObject();
        foreach (var pair in V.Members(value))
            record.Add(pair.Key, Token(pair.Value, depth + 1));
        return record;
    }

    internal static object Plain(JToken value)
    {
        if (value.Type == JTokenType.Null || value.Type == JTokenType.Undefined)
            return null;
        if (value is JObject o)
        {
            var dictionary = Map();
            foreach (var p in o.Properties())
            {
                if (dictionary.ContainsKey(p.Name))
                    throw new InvalidOperationException("JSON contains different-cased duplicate keys.");
                dictionary[p.Name] = Plain(p.Value);
            }

            return dictionary;
        }

        if (value is JArray array)
            return array.Select(Plain).ToArray();
        return ((JValue)value).Value;
    }

    internal static object Parse(string json) => Plain(JToken.Parse(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Replace }));
    internal static string Json(object value, bool pretty = false) => Token(value).ToString(pretty ? Formatting.Indented : Formatting.None);
    internal static object ReadValue(object value) => value is string textValue ? (string.IsNullOrWhiteSpace(textValue) ? null : Parse(textValue)) : value;
    internal static object Copy(object value) => value == null ? null : Parse(Json(value));
    internal static string Digest(object value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Json(value)))).ToLowerInvariant();
    internal static int Integer(object value) => Convert.ToInt32(value ?? 0, CultureInfo.InvariantCulture);
    internal static SignalPathScope Scope(object root, string path) => new(root, path);
    internal readonly struct SignalPathScope
    {
        internal readonly object Root;
        internal readonly string Path;
        internal SignalPathScope(object root, string path)
        {
            Root = root;
            Path = path;
        }
    }
}
