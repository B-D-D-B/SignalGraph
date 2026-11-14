using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SignalGraph
{
    internal static class GraphJson
    {
        const int MaximumDepth = 64;
        // A dictionary level has object/items/tuple wrappers on the wire. The
        // semantic validator below applies the same 64-edge limit as the writer.
        const int MaximumWireDepth = MaximumDepth * 3 + 16;

        internal static string Write(object root)
        {
            var ids = new Dictionary<object, string>(ReferenceComparer.Instance);
            var nodes = new JArray();
            Func<object, int, JToken> encode = null;
            encode = (value, depth) =>
            {
                if (depth > MaximumDepth)
                    throw new JsonSerializationException("Maximum depth exceeded.");
                if (value == null)
                    return JValue.CreateNull();
                if (value is JValue scalar)
                    return scalar.DeepClone();
                if (value is JObject jsonObject)
                {
                    var properties = Paths.NewDictionary();
                    foreach (var property in jsonObject.Properties())
                        properties[property.Name] = property.Value;
                    return encode(properties, depth);
                }
                if (value is JToken jsonToken && !(jsonToken is JArray))
                    throw new JsonSerializationException("Unsupported JSON token kind.");
                if (value is Signal || value is Graph)
                {
                    if (ids.TryGetValue(value, out var known))
                        return new JObject { ["ref"] = known };
                    var id = "n" + ids.Count;
                    ids.Add(value, id);
                    var node = new JObject
                    {
                        ["id"] = id,
                        ["kind"] = value is Signal ? "signal" : "graph",
                    };
                    nodes.Add(node);
                    if (value is Signal s)
                    {
                        node["name"] = s.Name;
                        node["signalId"] = s.Id;
                        node["created"] = s.CreatedDate;
                        node["modified"] = s.ModifiedDate;
                        node["level"] = (int)s.Level;
                        node["tags"] = JArray.FromObject(s.Tags);
                        node["meta"] = encode(s.Meta, depth + 1);
                        node["result"] = encode(s.Result, depth + 1);
                        node["jacket"] = encode(s.Jacket, depth + 1);
                        node["pointer"] = encode(s.Pointer, depth + 1);
                        node["control"] = encode(s.Control, depth + 1);
                        node["entries"] = JArray.FromObject(s.Entries);
                    }
                    else
                    {
                        var g = (Graph)value;
                        node["signal"] = encode(g.Signal, depth + 1);
                        var registrations = new JArray();
                        foreach (DictionaryEntry entry in g.Grid)
                            registrations.Add(
                                new JObject
                                {
                                    ["key"] = Convert.ToString(entry.Key),
                                    ["value"] = encode(entry.Value, depth + 1),
                                }
                            );
                        node["grid"] = registrations;
                    }
                    return new JObject { ["ref"] = id };
                }
                if (value is IDictionary dictionary)
                {
                    var pairs = new JArray();
                    foreach (DictionaryEntry entry in dictionary)
                        pairs.Add(
                            new JArray(Convert.ToString(entry.Key), encode(entry.Value, depth + 1))
                        );
                    return new JObject { ["kind"] = "dictionary", ["items"] = pairs };
                }
                if (value is IEnumerable items && !(value is string))
                    return new JObject
                    {
                        ["kind"] = "array",
                        ["items"] = new JArray(
                            items.Cast<object>().Select(item => encode(item, depth + 1))
                        ),
                    };
                var token = JToken.FromObject(value);
                return encode(token, depth);
            };
            var rootToken = encode(root, 0);
            return new JObject
            {
                ["format"] = "SignalGraph",
                ["version"] = 1,
                ["root"] = rootToken,
                ["nodes"] = nodes,
            }.ToString(Formatting.None);
        }

        internal static JToken Parse(string json)
        {
            using (
                var reader = new JsonTextReader(new System.IO.StringReader(json))
                {
                    MaxDepth = MaximumWireDepth,
                    DateParseHandling = DateParseHandling.None,
                }
            )
            {
                var token = JToken.Load(
                    reader,
                    new JsonLoadSettings
                    {
                        DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error,
                    }
                );
                if (reader.Read())
                    throw new JsonSerializationException("Trailing JSON content.");
                return token;
            }
        }

        internal static Signal ReadSignal(string json)
        {
            try
            {
                return ReadSignalCore(json);
            }
            catch (JsonException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new JsonSerializationException("Invalid Signal JSON.", ex);
            }
        }

        static Signal ReadSignalCore(string json)
        {
            var token = Parse(json);
            if (token is JObject envelope && (string)envelope["format"] == "SignalGraph")
            {
                var result = Read(json);
                if (!(result is Signal s))
                    throw new JsonSerializationException("Root must be a Signal.");
                return s;
            }
            if (!(token is JObject obj))
                throw new JsonSerializationException("Signal must be an object.");
            ValidateEnum(obj["Level"], typeof(SignalFeedbackLevel));
            var signal = obj.ToObject<Signal>();
            foreach (var entry in signal.Entries)
            {
                ValidateEnum(JToken.FromObject(entry.Level), typeof(SignalFeedbackLevel));
                ValidateEnum(JToken.FromObject(entry.Nature), typeof(SignalFeedbackNature));
            }
            return signal;
        }

        static void ValidateEnum(JToken token, Type type)
        {
            if (token == null || token.Type == JTokenType.Null)
                return;
            try
            {
                object value =
                    token.Type == JTokenType.String
                        ? Enum.Parse(type, (string)token, true)
                        : Enum.ToObject(type, (int)token);
                if (!Enum.IsDefined(type, value))
                    throw new Exception();
            }
            catch
            {
                throw new JsonSerializationException("Invalid enum: " + token);
            }
        }

        internal static object Read(string json)
        {
            var envelope = Parse(json) as JObject;
            if (
                envelope == null
                || (string)envelope["format"] != "SignalGraph"
                || (int?)envelope["version"] != 1
                || !(envelope["nodes"] is JArray nodes)
            )
                throw new JsonSerializationException("Unknown graph envelope.");
            var objects = new Dictionary<string, object>(StringComparer.Ordinal);
            var definitions = new Dictionary<string, JObject>(StringComparer.Ordinal);
            foreach (var item in nodes)
            {
                if (!(item is JObject node))
                    throw new JsonSerializationException("Invalid node.");
                var id = (string)node["id"];
                var kind = (string)node["kind"];
                if (string.IsNullOrEmpty(id) || objects.ContainsKey(id))
                    throw new JsonSerializationException("Duplicate or missing node ID.");
                objects.Add(
                    id,
                    kind == "signal" ? (object)new Signal()
                        : kind == "graph" ? new Graph()
                        : throw new JsonSerializationException("Unknown node kind.")
                );
                definitions.Add(id, node);
            }
            Func<JToken, int, object> decode = null;
            decode = (token, depth) =>
            {
                if (depth > MaximumDepth)
                    throw new JsonSerializationException("Maximum depth exceeded.");
                if (token == null)
                    throw new JsonSerializationException("Missing value.");
                if (token.Type == JTokenType.Null)
                    return null;
                if (token is JObject obj)
                {
                    if (obj["ref"] != null)
                    {
                        if (
                            obj.Count != 1
                            || !objects.TryGetValue((string)obj["ref"], out var referenced)
                        )
                            throw new JsonSerializationException("Invalid reference.");
                        return referenced;
                    }
                    var kind = (string)obj["kind"];
                    if (!(obj["items"] is JArray items))
                        throw new JsonSerializationException("Invalid payload.");
                    if (kind == "array")
                        return items.Select(t => decode(t, depth + 1)).ToList();
                    if (kind == "dictionary")
                    {
                        var dictionary = Paths.NewDictionary();
                        foreach (var pair in items)
                        {
                            if (
                                !(pair is JArray tuple)
                                || tuple.Count != 2
                                || tuple[0].Type != JTokenType.String
                                || dictionary.Contains((string)tuple[0])
                            )
                                throw new JsonSerializationException("Invalid dictionary member.");
                            dictionary.Add((string)tuple[0], decode(tuple[1], depth + 1));
                        }
                        return dictionary;
                    }
                    throw new JsonSerializationException("Unknown payload kind.");
                }
                if (!(token is JValue v))
                    throw new JsonSerializationException("Invalid scalar.");
                return v.Value;
            };
            // Validate reference expansion depth independently of the JSON nesting depth; cycles are allowed.
            Action<JToken, int, HashSet<string>> validate = null;
            validate = (token, depth, stack) =>
            {
                if (depth > MaximumDepth)
                    throw new JsonSerializationException("Maximum graph depth exceeded.");
                if (token is JObject o && o["ref"] != null)
                {
                    var id = (string)o["ref"];
                    if (!definitions.ContainsKey(id))
                        throw new JsonSerializationException("Unknown reference.");
                    if (stack.Add(id))
                    {
                        var definition = definitions[id];
                        if ((string)definition["kind"] == "signal")
                        {
                            foreach (var field in new[] { "meta", "result", "jacket", "pointer", "control" })
                                validate(definition[field], depth + 1, stack);
                        }
                        else
                        {
                            validate(definition["signal"], depth + 1, stack);
                            if (definition["grid"] is JArray registrations)
                                foreach (var registration in registrations.OfType<JObject>())
                                    validate(registration["value"], depth + 1, stack);
                        }
                        stack.Remove(id);
                    }
                }
                else if (token is JObject payload && payload["items"] is JArray items)
                {
                    if ((string)payload["kind"] == "dictionary")
                    {
                        foreach (var pair in items.OfType<JArray>())
                            if (pair.Count == 2)
                                validate(pair[1], depth + 1, stack);
                    }
                    else if ((string)payload["kind"] == "array")
                        foreach (var item in items)
                            validate(item, depth + 1, stack);
                }
            };
            validate(envelope["root"], 0, new HashSet<string>());
            foreach (var pair in definitions)
            {
                var node = pair.Value;
                if (objects[pair.Key] is Signal s)
                {
                    ValidateEnum(node["level"], typeof(SignalFeedbackLevel));
                    s.Level = (SignalFeedbackLevel)
                        (int)(
                            node["level"] ?? throw new JsonSerializationException("Missing level.")
                        );
                    s.Name = (string)node["name"];
                    s.Id = (string)node["signalId"];
                    s.CreatedDate = DateTime.Parse(
                        (string)(node["created"] ?? throw new JsonSerializationException("Missing timestamp.")),
                        System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind);
                    s.ModifiedDate = DateTime.Parse(
                        (string)(node["modified"] ?? throw new JsonSerializationException("Missing timestamp.")),
                        System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind);
                    s.Tags = node["tags"]?.ToObject<List<string>>()
                        ?? throw new JsonSerializationException("Missing tags.");
                    s.Meta = decode(node["meta"], 0);
                    s.Result = decode(node["result"], 0);
                    s.Jacket = decode(node["jacket"], 0);
                    s.Pointer = decode(node["pointer"], 0);
                    s.Control = decode(node["control"], 0);
                    s.Entries = node["entries"]?.ToObject<List<SignalFeedbackEntry>>()
                        ?? throw new JsonSerializationException("Missing entries.");
                    foreach (var e in s.Entries)
                    {
                        if (e == null)
                            throw new JsonSerializationException("Null entry.");
                        ValidateEnum(JToken.FromObject(e.Level), typeof(SignalFeedbackLevel));
                        ValidateEnum(JToken.FromObject(e.Nature), typeof(SignalFeedbackNature));
                    }
                }
                else
                {
                    var g = (Graph)objects[pair.Key];
                    g.Signal =
                        decode(node["signal"], 0) as Signal
                        ?? throw new JsonSerializationException("Invalid graph signal.");
                    if (!(node["grid"] is JArray grid))
                        throw new JsonSerializationException("Invalid grid.");
                    foreach (var registration in grid)
                    {
                        if (
                            !(registration is JObject r)
                            || r["key"]?.Type != JTokenType.String
                            || string.IsNullOrWhiteSpace((string)r["key"])
                            || g.Grid.Contains((string)r["key"])
                        )
                            throw new JsonSerializationException("Invalid registration.");
                        var signal =
                            decode(r["value"], 0) as Signal
                            ?? throw new JsonSerializationException(
                                "Graph members must be signals."
                            );
                        g.Grid[(string)r["key"]] = signal;
                    }
                }
            }
            return decode(envelope["root"], 0);
        }
    }
}
