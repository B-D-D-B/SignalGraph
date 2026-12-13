using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Text.RegularExpressions;
using System.IO;
using SovereignTrust.Foundation.Classes.Conduction;
using SignalGraph;
using V = SignalGraph.ValueData;

namespace SovereignTrust.Foundation.Utilities.Adapters.Token;
public static partial class TokenFunctions
{
    public static List<string> SplitArguments(string raw)
    {
        var result = new List<string>();
        int start = 0;
        int depth = 0;
        char quote = '\0';
        for (int i = 0; i < raw.Length; i++)
        {
            var character = raw[i];
            if (quote != '\0')
            {
                if (character == quote)
                {
                    if (i + 1 < raw.Length && raw[i + 1] == quote)
                    {
                        i++;
                    }
                    else
                    {
                        quote = '\0';
                    }
                }

                continue;
            }

            if (character == '\'' || character == '"')
            {
                quote = character;
            }
            else if (character == '[' || character == '(' || character == '{')
            {
                depth++;
            }
            else if (character == ']' || character == ')' || character == '}')
            {
                depth--;
            }
            else if (character == ',' && depth == 0)
            {
                result.Add(raw[start..i]);
                start = i + 1;
            }

            if (depth < 0)
            {
                throw new FormatException("Unbalanced dynamic argument.");
            }
        }

        if (depth != 0 || quote != '\0')
        {
            throw new FormatException("Unclosed dynamic argument.");
        }
        if (raw.Length > 0)
        {
            result.Add(raw[start..]);
        }
        return result;
    }

    static string Literal(string text)
    {
        text = text.Trim();
        if (text.Length >= 2 && (text[0] == '\'' || text[0] == '"') && text[^1] == text[0])
        {
            text = text[1..^1];
        }
        return text;
    }

    static int Integer(object value) => value is string argumentText ? Convert.ToInt32(double.Parse(argumentText, CultureInfo.InvariantCulture)) : Convert.ToInt32(value, CultureInfo.InvariantCulture);
    static object[] Collection(object value)
    {
        if (value == null)
        {
            return Array.Empty<object>();
        }
        if (value is string json && json.Trim().StartsWith('[') && json.Trim().EndsWith(']'))
        {
            return V.Items(V.Parse(json));
        }
        if (value is IDictionary)
        {
            return new[] { value };
        }
        if (value is string || value is not IEnumerable)
        {
            throw new ArgumentException("A native collection is required.");
        }
        return ((IEnumerable)value).Cast<object>().ToArray();
    }

    public static object Dynamic(string expression, Conductor owner = null, Signal conduction = null, Signal item = null, object plan = null)
    {
        if (expression.StartsWith("Dynamic.", StringComparison.OrdinalIgnoreCase))
        {
            expression = expression[8..];
        }
        if (expression.StartsWith("::"))
        {
            expression = expression[2..];
        }
        var match = Regex.Match(expression, @"^(?<name>[A-Za-z_]\w*)\s*(?:\((?<args>.*)\))?$", RegexOptions.Singleline);
        if (!match.Success)
        {
            throw new FormatException("Invalid dynamic expression.");
        }
        var functionName = match.Groups["name"].Value.ToLowerInvariant();
        var raw = match.Groups["args"].Value.Trim();
        var syntax = SplitArguments(raw);
        bool hasTypedReferences = false;
        var referenceCache = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        var arguments = syntax.Select(argument =>
        {
            var argumentText = argument.Trim();
            if (argumentText.Length >= 2 && (argumentText[0] == '\'' || argumentText[0] == '"') && argumentText[^1] == argumentText[0])
            {
                return (object)Literal(argumentText);
            }
            if (argumentText.StartsWith('[') && argumentText.EndsWith("~]"))
            {
                hasTypedReferences = true;
                var path = argumentText[1..^2].Trim();
                if (path.Length == 0 || path.StartsWith("Dynamic.", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException("Invalid or recursive Dynamic typed reference.");
                }
                if (!referenceCache.TryGetValue(path, out var value))
                {
                    value = Evaluate(path, owner, conduction, item, plan);
                    referenceCache.Add(path, value);
                }

                if (ReferenceEquals(value, Missing))
                {
                    throw new ArgumentException("Typed reference did not resolve.");
                }
                return value;
            }

            if (argumentText.Contains("~]"))
            {
                throw new ArgumentException("Typed references must be whole unquoted arguments.");
            }
            return (object)Literal(argumentText);
        }).ToArray();
        void RequireArgumentCount(int n)
        {
            if (arguments.Length != n)
            {
                throw new ArgumentException(functionName + " requires " + n + " arguments.");
            }
        }

        (object Value, object[] Tail) Tail(int count)
        {
            if (hasTypedReferences)
            {
                RequireArgumentCount(count + 1);
                return (arguments[0], arguments.Skip(1).ToArray());
            }

            if (syntax.Count < count + 1)
            {
                throw new ArgumentException("Missing trailing argument.");
            }
            return (Literal(string.Join(",", syntax.Take(syntax.Count - count))), arguments.TakeLast(count).ToArray());
        }

        object firstArgument = arguments.Length > 0 ? arguments[0] : null;
        switch (functionName)
        {
            case "null":
                return null;
            case "guid":
            case "newguid":
                return Guid.NewGuid().ToString();
            case "random":
                RequireArgumentCount(2);
                var bounds = new int[2];
                for (int i = 0; i < 2; i++)
                {
                    var v = arguments[i];
                    if (v is string text)
                    {
                        if (!Regex.IsMatch(text.Trim(), @"^[+-]?[0-9]+$") || !int.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out bounds[i]))
                        {
                            throw new ArgumentException("Random requires Int32 bounds.");
                        }
                    }
                    else if (v is sbyte or byte or short or ushort or int or uint or long or ulong)
                    {
                        bounds[i] = checked(Convert.ToInt32(v));
                    }
                    else
                    {
                        throw new ArgumentException("Random requires Int32 bounds.");
                    }
                }

                if (bounds[0] >= bounds[1])
                {
                    throw new ArgumentException("Random bounds out of order.");
                }
                return Random.Shared.Next(bounds[0], bounds[1]);
            case "count":
                RequireArgumentCount(1);
                if (!hasTypedReferences || !Regex.IsMatch(raw, @"^\[.+~\]$", RegexOptions.Singleline) || firstArgument is not Array array || array.Rank != 1)
                {
                    throw new ArgumentException("Count requires one native array reference.");
                }
                return array.Length;
            case "gt":
                RequireArgumentCount(2);
                return Convert.ToDouble(arguments[0], CultureInfo.InvariantCulture) > Convert.ToDouble(arguments[1], CultureInfo.InvariantCulture);
            case "lt":
                RequireArgumentCount(2);
                decimal SourceDecimal(object v) => v is string text ? Convert.ToDecimal(double.Parse(text, CultureInfo.InvariantCulture)) : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
                return SourceDecimal(arguments[0]) < SourceDecimal(arguments[1]);
            case "add":
                RequireArgumentCount(2);
                return checked(Integer(arguments[0]) + Integer(arguments[1]));
            case "subtract":
                RequireArgumentCount(2);
                return checked(Integer(arguments[0]) - Integer(arguments[1]));
            case "if":
                var choice = Tail(2);
                var selected = Boolean(choice.Value) ? choice.Tail[0] : choice.Tail[1];
                return !Boolean(choice.Value) && selected is string nullText && nullText == "null" ? null : selected;
            case "toarray":
                var split = Tail(1);
                var delimiter = V.Text(split.Tail[0]);
                if (delimiter.Length == 0 || !hasTypedReferences && V.Text(split.Value).Length == 0)
                {
                    throw new ArgumentException("ToArray requires source and nonempty delimiter.");
                }
                return split.Value is IEnumerable enumerable && split.Value is not string ? enumerable.Cast<object>().ToArray() : V.Text(split.Value).Split(delimiter, StringSplitOptions.None);
            case "substring":
                var part = Tail(2);
                var value = V.Text(part.Value);
                var position = V.Text(part.Tail[0]);
                var length = Integer(part.Tail[1]);
                if (length < 0)
                {
                    throw new ArgumentException("Negative substring length.");
                }
                var start = position.ToLowerInvariant() switch
                {
                    "first" => 0,
                    "last" => Math.Max(0, value.Length - length),
                    _ => Integer(position)
                };
                if (start < 0 || start > value.Length)
                {
                    throw new ArgumentException("Substring position out of bounds.");
                }
                return value.Substring(start, Math.Min(length, value.Length - start));
            case "getindex":
                object[] items;
                int index;
                if (hasTypedReferences)
                {
                    RequireArgumentCount(2);
                    items = Collection(firstArgument);
                    index = Integer(arguments[1]);
                }
                else
                {
                    if (arguments.Length < 2)
                    {
                        throw new ArgumentException("GetIndex needs collection/index.");
                    }
                    items = arguments[..^1];
                    index = Integer(arguments[^1]);
                }

                if (index < 0)
                {
                    index += items.Length;
                }
                return index < 0 || index >= items.Length ? null : items[index];
            case "toint":
                RequireArgumentCount(1);
                return Integer(firstArgument);
            case "tojson":
                RequireArgumentCount(1);
                return V.Json(firstArgument);
            case "fromjson":
                RequireArgumentCount(1);
                if (firstArgument is not string json)
                {
                    throw new ArgumentException("FromJson needs a string.");
                }
                return V.Parse(json);
            case "join":
                RequireArgumentCount(2);
                return string.Join(V.Text(arguments[1]), Collection(firstArgument).Select(V.Text));
            case "joinvalues":
                RequireArgumentCount(2);
                if (firstArgument is string objectJson)
                {
                    firstArgument = V.Parse(objectJson);
                }
                if (firstArgument is string || firstArgument == null || !(firstArgument is IDictionary))
                {
                    throw new ArgumentException("JoinValues needs an object.");
                }
                return string.Join(V.Text(arguments[1]), V.Members(firstArgument).Select(p => V.Text(p.Value)));
            case "joinarrays":
                RequireArgumentCount(2);
                return string.Join(V.Text(arguments[1]), Collection(firstArgument).Select(inner => string.Concat(Collection(inner).Select(V.Text))));
            case "filldigits":
                RequireArgumentCount(2);
                return Integer(firstArgument).ToString("D" + Integer(arguments[1]), CultureInfo.InvariantCulture);
            case "not":
                RequireArgumentCount(1);
                return !Boolean(firstArgument);
            case "equals":
            case "notequals":
                var equalityArguments = Tail(1);
                var equal = Equal(equalityArguments.Value, equalityArguments.Tail[0]);
                if (functionName == "equals")
                {
                    return equal;
                }
                return equal is Array selectedValues ? Collection(equalityArguments.Value).Where(v => !V.Truth(Equal(v, equalityArguments.Tail[0]))).ToArray() : !V.Truth(equal);
            case "equalsordinalstring":
                RequireArgumentCount(2);
                if (!Regex.IsMatch(syntax[0].Trim(), @"^\[[^\[\]]+~\]$") || firstArgument is not string first || arguments[1] is not string second || Regex.IsMatch(syntax[1], @"[\[\]()]|dynamic\.", RegexOptions.IgnoreCase))
                {
                    throw new ArgumentException("EqualsOrdinalString requires native string reference and literal.");
                }
                return string.Equals(first, second, StringComparison.Ordinal);
            case "in":
            case "notin":
                RequireArgumentCount(2);
                object[] Membership(object source, bool split)
                {
                    if (source is string json && json.Trim().StartsWith('[') && json.Trim().EndsWith(']'))
                    {
                        return V.Items(V.Parse(json));
                    }
                    if (source is string text && split)
                    {
                        return text.Split(',').Select(part => part.Trim()).Where(part => part.Length > 0).Cast<object>().ToArray();
                    }
                    return source is string ? new[] { source } : V.Items(source);
                }
                var values = Membership(firstArgument, false);
                var allowed = Membership(arguments[1], true);
                var overlap = allowed.Any(x => values.Any(y => V.Truth(Equal(y, x))));
                return functionName == "in" ? overlap : !overlap;
            case "and":
                return arguments.Length > 0 && arguments.All(Boolean);
            case "or":
                return arguments.Length > 0 && arguments.Any(Boolean);
            case "isnull":
                if (hasTypedReferences)
                {
                    RequireArgumentCount(1);
                }
                return raw.Length == 0 || firstArgument == null;
            case "isnotnull":
                if (hasTypedReferences)
                {
                    RequireArgumentCount(1);
                }
                return raw.Length > 0 && firstArgument != null;
            case "isnullorempty":
                if (hasTypedReferences)
                {
                    RequireArgumentCount(1);
                }
                return raw.Length == 0 || V.Text(firstArgument).Length == 0;
            case "isnotnullorempty":
                if (hasTypedReferences)
                {
                    RequireArgumentCount(1);
                }
                return raw.Length > 0 && V.Text(firstArgument).Length > 0;
            case "isnonblankstring":
                RequireArgumentCount(1);
                if (!hasTypedReferences || !Regex.IsMatch(raw, @"^\[[^\[\]]+~\]$"))
                {
                    throw new ArgumentException("IsNonBlankString needs one whole typed reference.");
                }
                return firstArgument is string str && !string.IsNullOrWhiteSpace(str);
            case "getfileextension":
                RequireArgumentCount(1);
                return Path.GetExtension(V.Text(firstArgument)).TrimStart('.');
            case "getinitials":
                if (hasTypedReferences)
                {
                    RequireArgumentCount(1);
                }
                return Regex.Replace(hasTypedReferences ? V.Text(firstArgument) : raw, "[^A-Z]", "");
            case "removequotes":
                if (hasTypedReferences)
                {
                    RequireArgumentCount(1);
                }
                return (hasTypedReferences ? V.Text(firstArgument) : raw).Replace("\"", "").Replace("'", "");
            case "replace":
                var replacement = Tail(2);
                return Regex.Replace(V.Text(replacement.Value), Regex.Escape(V.Text(replacement.Tail[0])), V.Text(replacement.Tail[1]), RegexOptions.IgnoreCase);
            case "formatdatetime":
                RequireArgumentCount(2);
                var date = DateTimeOffset.Parse(V.Text(firstArgument), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
                var format = V.Text(arguments[1]);
                if (format.Length == 0)
                {
                    throw new ArgumentException("Empty date format.");
                }
                if (format.Equals("filedate", StringComparison.OrdinalIgnoreCase))
                {
                    format = "MM-dd-yyyy--HH-mm-ss";
                }
                return format == "U" ? date.UtcDateTime.ToString(format, CultureInfo.InvariantCulture) : date.ToString(format, CultureInfo.InvariantCulture);
            case "utcnow":
                if (arguments.Length > 1)
                {
                    throw new ArgumentException("UtcNow accepts at most one offset.");
                }
                double seconds = 0;
                if (arguments.Length == 1 && V.Text(firstArgument).Length > 0)
                {
                    var offset = V.Text(firstArgument);
                    var matches = Regex.Matches(offset, @"([+-]?\d+(?:\.\d+)?)\s*([smhdw])", RegexOptions.IgnoreCase);
                    if (matches.Count == 0 || string.Concat(matches.Select(offsetMatch => offsetMatch.Value)).Replace(" ", "") != offset.Replace(" ", ""))
                    {
                        throw new ArgumentException("Invalid UTC offset.");
                    }
                    foreach (Match offsetMatch in matches)
                    {
                        seconds += double.Parse(offsetMatch.Groups[1].Value, CultureInfo.InvariantCulture) * (offsetMatch.Groups[2].Value.ToLowerInvariant() switch
                        {
                            "s" => 1,
                            "m" => 60,
                            "h" => 3600,
                            "d" => 86400,
                            _ => 604800
                        });
                    }
                }

                return DateTime.UtcNow.AddSeconds(seconds).ToString("o", CultureInfo.InvariantCulture);
            case "get12hourtime":
                RequireArgumentCount(1);
                return DateTime.Parse(V.Text(firstArgument), CultureInfo.InvariantCulture).ToString("h:mm tt", CultureInfo.InvariantCulture);
            case "localtoutc":
                RequireArgumentCount(3);
                var local = DateTime.SpecifyKind(DateTime.Parse(V.Text(firstArgument) + " " + V.Text(arguments[1]), CultureInfo.InvariantCulture), DateTimeKind.Unspecified);
                var zone = TimeZoneInfo.FindSystemTimeZoneById(V.Text(arguments[2]));
                if (zone.IsInvalidTime(local))
                {
                    throw new ArgumentException("Invalid local time.");
                }
                return TimeZoneInfo.ConvertTimeToUtc(local, zone).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            case "formatjsonastext":
                RequireArgumentCount(1);
                var data = firstArgument is string inputJson ? V.Parse(inputJson) : firstArgument;
                return FormatData(data);
            default:
                throw new ArgumentException("Unknown dynamic function: " + functionName);
        }
    }

    static string FormatData(object value, int level = 0)
    {
        string Scalar(object scalar) => scalar == null ? "<null>" : V.Text(scalar);
        string Indent(string text, int depth) => string.Join("\n", text.Split('\n').Select(line => new string(' ', depth * 2) + line));
        bool Object(object node) => node is IDictionary;
        if (Object(value))
        {
            var lines = new List<string>();
            foreach (var member in V.Members(value))
            {
                if (Object(member.Value))
                {
                    lines.Add(member.Key + ":\n" + Indent(FormatData(member.Value, level + 1), level + 1));
                }
                else if (member.Value is IEnumerable array && member.Value is not string)
                {
                    lines.Add(member.Key + ":\n" + string.Join("\n", array.Cast<object>().Select(item => Indent(Object(item) ? FormatData(item, level + 1) : Scalar(item), level + 1))));
                }
                else
                {
                    lines.Add(member.Key + ": " + Scalar(member.Value));
                }
            }
            return string.Join("\n", lines);
        }
        if (value is IEnumerable items && value is not string)
        {
            return string.Join("\n\n", items.Cast<object>().Select(item => Object(item) ? FormatData(item, level) : Scalar(item)));
        }
        return Scalar(value);
    }
}
