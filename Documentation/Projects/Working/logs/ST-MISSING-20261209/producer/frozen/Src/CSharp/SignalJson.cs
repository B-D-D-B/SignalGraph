using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SignalGraph
{
    internal static class SignalJson
    {
        const string Marker = "$signalGraphDto";

        internal static string Write(Signal signal)
        {
            var active = new HashSet<object>(ReferenceComparer.Instance);
            Func<object, int, JToken> payload = null;
            Func<Signal, int, JObject> dto = null;
            payload = (value, depth) =>
            {
                if (depth > 64)
                    throw new JsonSerializationException("Maximum DTO nesting exceeded.");
                if (value == null)
                    return JValue.CreateNull();
                if (value is Graph)
                    throw new JsonSerializationException("Graph slots require ToGraphJson().");
                if (value is Signal nested)
                    return new JObject { [Marker] = "signal", ["value"] = dto(nested, depth + 1) };
                if (value is JValue scalar)
                    return scalar.DeepClone();
                if (value is string || value.GetType().IsValueType)
                    return JToken.FromObject(value);
                if (!active.Add(value))
                    throw new JsonSerializationException("Cyclic DTO requires ToGraphJson().");
                try
                {
                    JObject result = null;
                    if (value is JObject obj)
                    {
                        result = new JObject();
                        foreach (var p in obj.Properties())
                            result[p.Name] = payload(p.Value, depth + 1);
                    }
                    else if (value is IDictionary dict)
                    {
                        result = new JObject();
                        foreach (DictionaryEntry p in dict)
                            result[Convert.ToString(p.Key)] = payload(p.Value, depth + 1);
                    }
                    else if (value is IEnumerable items)
                        return new JArray(items.Cast<object>().Select(v => payload(v, depth + 1)));
                    else
                    {
                        result = new JObject();
                        foreach (
                            var p in value
                                .GetType()
                                .GetProperties()
                                .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
                        )
                            result[p.Name] = payload(p.GetValue(value), depth + 1);
                    }
                    return result.Property(Marker) == null
                        ? result
                        : new JObject { [Marker] = "dictionary", ["value"] = result };
                }
                finally
                {
                    active.Remove(value);
                }
            };
            dto = (s, depth) =>
            {
                if (depth > 64 || !active.Add(s))
                    throw new JsonSerializationException(
                        "Cyclic or excessive DTO nesting requires ToGraphJson()."
                    );
                try
                {
                    var entries = new JArray(
                        s.Entries.Select(e => Entry(e, v => payload(v, depth + 1)))
                    );
                    return new JObject
                    {
                        ["Name"] = s.Name,
                        ["Id"] = s.Id,
                        ["CreatedDate"] = s.CreatedDate,
                        ["ModifiedDate"] = s.ModifiedDate,
                        ["Level"] = Severity.ToWireName(s.Level),
                        ["Tags"] = JArray.FromObject(s.Tags),
                        ["Meta"] = payload(s.Meta, depth + 1),
                        ["Result"] = payload(s.Result, depth + 1),
                        ["Jacket"] = payload(s.Jacket, depth + 1),
                        ["Pointer"] = payload(s.Pointer, depth + 1),
                        ["Control"] = payload(s.Control, depth + 1),
                        ["Entries"] = entries,
                    };
                }
                finally
                {
                    active.Remove(s);
                }
            };
            return dto(signal, 0).ToString(Formatting.None);
        }

        internal static JObject Entry(SignalEntry e, Func<object, JToken> payload)
        {
            object metadata = e.Meta;
            if (e.Exception != null)
            {
                var diagnostics = ValueData.NewDictionary();
                if (e.Meta is IDictionary dictionary)
                    foreach (DictionaryEntry pair in dictionary)
                        diagnostics[pair.Key] = pair.Value;
                else if (e.Meta != null)
                    foreach (var property in JObject.FromObject(e.Meta).Properties())
                        diagnostics[property.Name] = property.Value;
                diagnostics["ExceptionMessage"] = e.Exception.Message;
                diagnostics["ExceptionStackTrace"] = e.Exception.StackTrace;
                metadata = diagnostics;
            }
            return new JObject
            {
                ["Level"] = Severity.ToWireName(e.Level),
                ["Tags"] = JArray.FromObject(e.Tags),
                ["Message"] = e.Message,
                ["CreatedDate"] = e.CreatedDate,
                ["ModifiedDate"] = e.ModifiedDate,
                ["LastModifiedDate"] = e.LastModifiedDate,
                ["CreatedBy"] = e.CreatedBy,
                ["LastModifiedBy"] = e.LastModifiedBy,
                ["IsReadOnly"] = e.IsReadOnly,
                ["Meta"] = payload(metadata),
            };
        }

        internal static Signal Read(string json)
        {
            try
            {
                var root =
                    GraphJson.Parse(json) as JObject
                    ?? throw new JsonSerializationException("Signal DTO must be an object.");
                if ((string)root["format"] == "SignalGraph")
                    return GraphJson.Read(json) as Signal
                        ?? throw new JsonSerializationException("Root must be Signal.");
                Func<JToken, int, object> payload = null;
                Func<JObject, int, Signal> dto = null;
                payload = (token, depth) =>
                {
                    if (depth > 64)
                        throw new JsonSerializationException("Maximum DTO nesting exceeded.");
                    if (token == null || token.Type == JTokenType.Null)
                        return null;
                    if (token is JValue scalar)
                        return scalar.Value;
                    if (token is JArray array)
                        return array.Select(t => payload(t, depth + 1)).ToList();
                    var obj = (JObject)token;
                    if (
                        (string)obj[Marker] == "signal"
                        && obj.Count == 2
                        && obj["value"] is JObject nested
                    )
                        return dto(nested, depth + 1);
                    if (
                        (string)obj[Marker] == "dictionary"
                        && obj.Count == 2
                        && obj["value"] is JObject escaped
                    )
                        obj = escaped;
                    var dictionary = ValueData.NewDictionary();
                    foreach (var p in obj.Properties())
                        dictionary[p.Name] = payload(p.Value, depth + 1);
                    return dictionary;
                };
                dto = (obj, depth) =>
                {
                    if (depth > 64)
                        throw new JsonSerializationException("Maximum DTO nesting exceeded.");
                    var s = new Signal
                    {
                        Name = (string)obj["Name"],
                        Id = (string)obj["Id"] ?? Guid.NewGuid().ToString(),
                        Level = ReadLevel(obj["Level"]),
                    };
                    if (obj["CreatedDate"] != null)
                        s.CreatedDate = Date(obj["CreatedDate"]);
                    if (obj["ModifiedDate"] != null)
                        s.ModifiedDate = Date(obj["ModifiedDate"]);
                    s.Tags = obj["Tags"]?.ToObject<List<string>>() ?? new List<string>();
                    s.Meta = payload(obj["Meta"], depth + 1) ?? ValueData.NewDictionary();
                    s.Result = payload(obj["Result"], depth + 1);
                    s.Jacket = payload(obj["Jacket"], depth + 1);
                    s.Pointer = payload(obj["Pointer"], depth + 1);
                    s.Control = payload(obj["Control"], depth + 1);
                    var entryToken = obj["Entries"];
                    // Omitted/null collections represent no entries. A present value
                    // of any other kind must not silently discard operation feedback.
                    if (entryToken != null && entryToken.Type != JTokenType.Null)
                    {
                        if (!(entryToken is JArray entries))
                            throw new JsonSerializationException(
                                "Entries must be an array or null."
                            );
                        foreach (var token in entries)
                        {
                            if (!(token is JObject entry))
                                throw new JsonSerializationException(
                                    "Every Entries item must be an entry object."
                                );
                            s.Entries.Add(ReadEntry(entry, t => payload(t, depth + 1)));
                        }
                    }
                    return s;
                };
                return dto(root, 0);
            }
            catch (JsonException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new JsonSerializationException("Invalid Signal DTO.", ex);
            }
        }

        internal static SignalLevel ReadLevel(JToken token)
        {
            if (token == null || token.Type != JTokenType.String)
                throw new JsonSerializationException("Severity must be a supported textual name.");
            try
            {
                return Severity.ParseWireName((string)token);
            }
            catch (ArgumentException ex)
            {
                throw new JsonSerializationException("Invalid textual severity.", ex);
            }
        }

        static DateTime Date(JToken value) =>
            DateTime.Parse(
                (string)value,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind
            );

        internal static SignalEntry ReadEntry(JObject obj, Func<JToken, object> payload)
        {
            var entry = new SignalEntry
            {
                Level = ReadLevel(obj["Level"]),
                Message = (string)obj["Message"],
                Tags = obj["Tags"]?.ToObject<List<string>>() ?? new List<string>(),
                Meta = payload(obj["Meta"]) ?? ValueData.NewDictionary(),
                CreatedBy = (string)obj["CreatedBy"],
                LastModifiedBy = (string)obj["LastModifiedBy"],
                IsReadOnly = (bool?)obj["IsReadOnly"] ?? false,
            };
            if (obj["CreatedDate"] != null)
                entry.CreatedDate = Date(obj["CreatedDate"]);
            if (obj["ModifiedDate"] != null)
                entry.ModifiedDate = Date(obj["ModifiedDate"]);
            if (obj["LastModifiedDate"] != null && obj["LastModifiedDate"].Type != JTokenType.Null)
                entry.LastModifiedDate = Date(obj["LastModifiedDate"]);
            // PowerShell-produced Exception objects become diagnostics only; no activation.
            if (obj["Exception"] is JObject exception)
            {
                entry.AddProperty("ExceptionMessage", (string)exception["Message"]);
                entry.AddProperty("ExceptionStackTrace", (string)exception["StackTrace"]);
            }
            return entry;
        }
    }
}
