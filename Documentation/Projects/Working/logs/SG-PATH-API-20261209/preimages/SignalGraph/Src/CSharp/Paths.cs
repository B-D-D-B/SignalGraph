using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace SignalGraph
{
    public sealed class PathFilter
    {
        public string Key { get; set; }
        public string Op { get; set; }
        public string Value { get; set; }
    }

    public sealed class FilterSegment
    {
        public bool IsFilter => Filters.Count > 0;
        public string Raw { get; set; }
        public string ArrayKey { get; set; }
        public List<PathFilter> Filters { get; } = new List<PathFilter>();
    }

    public static class Paths
    {
        public static OrderedDictionary NewDictionary() =>
            new OrderedDictionary(StringComparer.OrdinalIgnoreCase);

        public static List<string> Split(string text, char separator)
        {
            if (text == null)
                throw new ArgumentNullException(nameof(text));
            var list = new List<string>();
            char quote = '\0';
            int depth = 0,
                start = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quote != '\0')
                {
                    if (c == quote)
                    {
                        if (i + 1 < text.Length && text[i + 1] == quote)
                            i++;
                        else
                            quote = '\0';
                    }
                }
                else if (c == '\'' || c == '"')
                    quote = c;
                else if (c == '[')
                    depth++;
                else if (c == ']')
                {
                    if (--depth < 0)
                        throw new FormatException("Unbalanced brackets.");
                }
                else if (c == separator && depth == 0)
                {
                    list.Add(text.Substring(start, i - start).Trim());
                    start = i + 1;
                }
            }
            if (quote != '\0' || depth != 0)
                throw new FormatException("Unclosed quote or bracket.");
            list.Add(text.Substring(start).Trim());
            return list;
        }

        static bool Quoted(string s) =>
            s.Length >= 2 && (s[0] == '\'' || s[0] == '"') && s[s.Length - 1] == s[0];

        static string Literal(string s) =>
            Quoted(s)
                ? s.Substring(1, s.Length - 2).Replace(new string(s[0], 2), s[0].ToString())
                : s;

        public static string Quote(string value) => "'" + value.Replace("'", "''") + "'";

        static string Key(string s)
        {
            if (Quoted(s))
                return Literal(s);
            switch (s)
            {
                case "%":
                    return "Jacket";
                case "*":
                    return "Pointer";
                case "@":
                    return "Result";
                case "!":
                    return "ReversePointer";
                case "~":
                    return "Control";
                case "#":
                    return "Grid";
                case "$":
                    return "Signal";
                case "|":
                case ":":
                case "&":
                    throw new FormatException("Provisional symbol is unsupported.");
                default:
                    if (s.Length == 0)
                        throw new FormatException("Empty path segment.");
                    return s;
            }
        }

        public static FilterSegment InvokeParseFilterSegment(string segment)
        {
            var result = new FilterSegment { Raw = segment };
            int bracket = segment.IndexOf('[');
            result.ArrayKey =
                bracket < 0 ? Literal(segment) : Literal(segment.Substring(0, bracket));
            if (bracket < 0)
                return result;
            string tail = segment.Substring(bracket);
            if (Regex.IsMatch(tail, @"^\[\d+\]$"))
                return result;
            var matches = Regex.Matches(
                tail,
                "\\[\\s*([^\\[\\]=!~]+?)\\s*(!=|~=i|~=|=)\\s*(['\"])(.*?)\\3\\s*\\]"
            );
            if (
                matches.Count == 0
                || string.Concat(matches.Cast<Match>().Select(x => x.Value)) != tail
            )
                throw new FormatException("Malformed filter.");
            foreach (Match m in matches)
                result.Filters.Add(
                    new PathFilter
                    {
                        Key = Literal(m.Groups[1].Value.Trim()),
                        Op = m.Groups[2].Value,
                        Value = m.Groups[4]
                            .Value.Replace(new string(m.Groups[3].Value[0], 2), m.Groups[3].Value),
                    }
                );
            return result;
        }

        static object DictKey(IDictionary dictionary, string key)
        {
            foreach (var k in dictionary.Keys)
                if (string.Equals(Convert.ToString(k), key, StringComparison.OrdinalIgnoreCase))
                    return k;
            return key;
        }

        public static bool TryMember(object host, string key, out object value)
        {
            value = null;
            if (host == null)
                return false;
            if (host is IDictionary dict)
            {
                var actual = DictKey(dict, key);
                if (!dict.Contains(actual))
                    return false;
                value = dict[actual];
                return true;
            }
            var property = host.GetType()
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(p =>
                    p.GetIndexParameters().Length == 0
                    && string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase)
                );
            if (property != null && property.CanRead)
            {
                value = property.GetValue(host);
                return true;
            }
            var method = host.GetType()
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m =>
                    m.GetParameters().Length == 0
                    && string.Equals(m.Name, "Get" + key, StringComparison.OrdinalIgnoreCase)
                );
            if (method == null)
                return false;
            value = method.Invoke(host, null);
            return true;
        }

        public static void WriteMember(object host, string key, object value)
        {
            if (host is IDictionary dict)
            {
                if (dict.IsReadOnly)
                    throw new InvalidOperationException("Read-only dictionary.");
                if (host is SignalGrid && !(value is Signal))
                {
                    var s = Signal.Start(key);
                    s.Result = value;
                    value = s;
                }
                dict[DictKey(dict, key)] = value;
                return;
            }
            if (host == null)
                throw new InvalidOperationException("Null write host.");
            var property = host.GetType()
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(p =>
                    p.GetIndexParameters().Length == 0
                    && string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase)
                );
            if (property == null || !property.CanWrite)
                throw new InvalidOperationException("Property is not writable: " + key);
            property.SetValue(host, value);
        }

        static bool FilterMatch(object item, PathFilter filter)
        {
            if (!TryMember(item, filter.Key, out var value))
                return false;
            string actual = Convert.ToString(value);
            if (filter.Op == "=")
                return string.Equals(actual, filter.Value, StringComparison.OrdinalIgnoreCase);
            if (filter.Op == "!=")
                return !string.Equals(actual, filter.Value, StringComparison.OrdinalIgnoreCase);
            var pattern =
                "^" + Regex.Escape(filter.Value).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            return Regex.IsMatch(
                actual,
                pattern,
                RegexOptions.CultureInvariant
                    | (filter.Op == "~=i" ? RegexOptions.IgnoreCase : RegexOptions.None)
            );
        }

        public static string Symbol(string key) => Key(key);

        internal static bool Step(object host, string segment, out object value) => StepCore(host, segment, out value, false);

        static bool StepCore(object host, string segment, out object value, bool raw)
        {
            value = null;
            string key = Key(segment);
            if (raw && Quoted(segment))
                return TryMember(host, key, out value);
            if (!Quoted(segment) && segment == "$" && host is Signal)
            {
                value = host;
                return true;
            }
            int bracket = segment.IndexOf('[');
            object rawArray = null;
            bool rawPrefix = raw && bracket > 0
                && TryMember(host, segment.Substring(0, bracket), out rawArray);
            if (!Quoted(segment) && bracket >= 0 && (!raw || rawPrefix))
            {
                if (raw && Regex.IsMatch(segment, @"\[-\d+\]$"))
                    return false;
                var f = InvokeParseFilterSegment(segment);
                object array = rawArray;
                if (!raw && !TryMember(host, f.ArrayKey, out array))
                    return false;
                if (!(array is IEnumerable items) || array is string)
                    return false;
                if (f.IsFilter)
                {
                    value = items
                        .Cast<object>()
                        .Where(item => f.Filters.All(filter => raw ? RawFilterMatch(item, filter) : FilterMatch(item, filter)))
                        .ToList();
                    if (raw) value = ((List<object>)value).ToArray();
                    return true;
                }
                var index = int.Parse(segment.Substring(segment.IndexOf('[') + 1).TrimEnd(']'));
                var seq = items.Cast<object>().ToList();
                if ((raw && index < 0) || index >= seq.Count)
                    return false;
                value = seq[index];
                return true;
            }
            if (host is IList list)
            {
                if (!Quoted(segment) && key == "Count")
                {
                    value = list.Count;
                    return true;
                }
                if (int.TryParse(key, out int index))
                {
                    if (index < 0 || index >= list.Count)
                        return false;
                    value = list[index];
                    return true;
                }
                string prop = "Name",
                    expected = key;
                int equals = key.IndexOf('=');
                if (!Quoted(segment) && equals >= 0)
                {
                    prop = key.Substring(0, equals);
                    expected = Literal(key.Substring(equals + 1));
                }
                foreach (var item in list)
                    if (
                        TryMember(item, prop, out var v)
                        && string.Equals(
                            raw ? ValueData.Text(v) : Convert.ToString(v),
                            expected,
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    {
                        value = item;
                        return true;
                    }
                return false;
            }
            if (TryMember(host, key, out value))
                return true;
            if (raw)
            {
                var resolved = ResolvePathFromDictionary(host, segment);
                if (!resolved.Failure() && resolved.HasResult())
                {
                    value = resolved.Result;
                    return true;
                }
            }
            return false;
        }

        static bool RawFilterMatch(object item, PathFilter filter)
        {
            if (!TryMember(item, filter.Key, out var member)) return false;
            var actual = ValueData.Text(member);
            if (filter.Op == "=") return actual.Equals(filter.Value, StringComparison.OrdinalIgnoreCase);
            if (filter.Op == "!=") return !actual.Equals(filter.Value, StringComparison.OrdinalIgnoreCase);
            var pattern = "^" + Regex.Escape(filter.Value).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            return Regex.IsMatch(actual, pattern, RegexOptions.CultureInvariant | (filter.Op == "~=i" ? RegexOptions.IgnoreCase : RegexOptions.None));
        }

    public static bool TryRead(object root, string path, out object value)
    {
        value = root;
        if (path == null)
            return false;
        if (path.Length == 0)
            return true;
        var alternatives = Paths.Split(path, ',');
        if (alternatives.Count > 1)
        {
            foreach (var candidate in alternatives)
                if (TryRead(root, candidate, out value) && value != null) return true;
            value = null; return false;
        }
        var tails = Paths.Split(path, '^');
        if (tails.Count > 2) throw new FormatException("Only one XPath tail is supported.");
        if (tails.Count == 2)
        {
            if (!TryRead(root, tails[0], out var xml)) return false;
            var dictionary = Paths.NewDictionary(); dictionary["Xml"] = xml;
            // Canonical SG owns slash XPath, dotted predicates, quoting and XML values.
            var resolved = Paths.ResolvePathFromDictionary(dictionary, "Xml^" + tails[1]);
            if (resolved.Failure() || !resolved.HasResult()) { value = null; return false; }
            value = resolved.Result; return true;
        }

        foreach (var segment in Paths.Split(path, '.'))
            if (!StepCore(value, segment, out value, true))
                return false;
        return true;
    }

    public static object Read(object root, string path, object fallback = null) => TryRead(root, path, out var value) ? value : fallback;
    public static object Required(object root, string path)
    {
        if (!TryRead(root, path, out var value))
            throw new ArgumentException("Missing required path: " + path);
        return value;
    }

    public static void Write(object root, string path, object value)
    {
        var parts = Paths.Split(path, '.');
        object current = root;
        for (int i = 0; i < parts.Count - 1; i++)
        {
            if (!StepCore(current, parts[i], out var next, true) || next == null)
            {
                next = Paths.NewDictionary();
                WriteMember(current, Symbol(parts[i]), next);
                if (!StepCore(current, parts[i], out next, true))
                    throw new InvalidOperationException("Path creation failed.");
            }

            current = next;
        }

        var last = parts[parts.Count - 1];
        if (current is IList list && int.TryParse(last, out var index))
        {
            list[index] = value;
            return;
        }

        WriteMember(current, Symbol(last), value);
    }

        static object XmlValue(XmlNode node)
        {
            if (node is XmlAttribute || node is XmlText)
                return node.Value;
            if (
                !node.ChildNodes.Cast<XmlNode>().Any(n => n is XmlElement)
                && (node.Attributes == null || node.Attributes.Count == 0)
            )
                return node.InnerText;
            var result = NewDictionary();
            if (node.Attributes != null)
                foreach (XmlAttribute a in node.Attributes)
                    result["@" + a.Name] = a.Value;
            foreach (XmlElement child in node.ChildNodes.OfType<XmlElement>())
            {
                var value = XmlValue(child);
                if (result.Contains(child.Name))
                {
                    if (!(result[child.Name] is List<object> values))
                        result[child.Name] = values = new List<object> { result[child.Name] };
                    values.Add(value);
                }
                else
                    result[child.Name] = value;
            }
            return result;
        }

        static bool ResolveOne(object root, string path, out object value)
        {
            var tails = Split(path, '^');
            if (tails.Count > 2)
                throw new FormatException("Only one XPath tail is supported.");
            value = root;
            foreach (var segment in Split(tails[0], '.'))
                if (!Step(value, segment, out value))
                    return false;
            if (tails.Count == 2)
            {
                var document = new XmlDocument { XmlResolver = null };
                if (value is XmlNode node)
                    document.LoadXml(node.OuterXml);
                else
                {
                    using (
                        var reader = XmlReader.Create(
                            new System.IO.StringReader(Convert.ToString(value)),
                            new XmlReaderSettings
                            {
                                DtdProcessing = DtdProcessing.Prohibit,
                                XmlResolver = null,
                            }
                        )
                    )
                        document.Load(reader);
                }
                var xpath = tails[1];
                if (!xpath.StartsWith("/"))
                {
                    if (xpath.StartsWith("."))
                        xpath = xpath.Substring(1);
                    xpath = "//" + string.Join("/", Split(xpath, '.'));
                    xpath = Regex.Replace(xpath, @"\[(?<k>[^=\]]+?)=(?<v>[^\]]+?)\]", m =>
                        "[@"
                        + m.Groups["k"].Value.Trim()
                        + "='"
                        + m.Groups["v"].Value.Trim().Trim('\'', '"')
                        + "']"
                    );
                }
                var nodes = document.SelectNodes(xpath);
                var values = nodes.Cast<XmlNode>().Select(XmlValue).ToList();
                value =
                    values.Count == 0 ? null
                    : values.Count == 1 ? values[0]
                    : (object)values;
            }
            return true;
        }

        public static Signal ResolvePathFromDictionary(object dictionary, string path) =>
            Resolve(dictionary, path, false, null, "Critical", null);

        public static Signal ResolveInnerPathFromDictionary(object dictionary, string path) =>
            ResolvePathFromDictionary(dictionary, path);

        public static Signal ResolvePathFromDictionary(
            object dictionary,
            string path,
            string signalLevel,
            string[] signalTags
        ) => Resolve(dictionary, path, false, null, signalLevel, signalTags);

        public static Signal ResolvePathFromDictionary(
            object dictionary,
            string path,
            object defaultValue,
            string signalLevel = "Critical",
            string[] signalTags = null
        ) => Resolve(dictionary, path, true, defaultValue, signalLevel, signalTags);

        public static Signal ResolveInnerPathFromDictionary(
            object dictionary,
            string path,
            string signalLevel,
            string[] signalTags
        ) => ResolvePathFromDictionary(dictionary, path, signalLevel, signalTags);

        public static Signal ResolveInnerPathFromDictionary(
            object dictionary,
            string path,
            object defaultValue,
            string signalLevel = "Critical",
            string[] signalTags = null
        ) => ResolvePathFromDictionary(dictionary, path, defaultValue, signalLevel, signalTags);

        static Signal Resolve(
            object root,
            string path,
            bool hasDefault,
            object fallback,
            string level,
            string[] tags
        )
        {
            level = Severity.Validate(level);
            var op = Signal.Start("Resolve-PathFromDictionary", root);
            try
            {
                foreach (var candidate in Split(path, ','))
                    if (
                        !string.IsNullOrWhiteSpace(candidate)
                        && ResolveOne(root, candidate, out var value)
                        && value != null
                    )
                    {
                        op.Result = value;
                        return op;
                    }
                if (hasDefault)
                    op.Result = fallback;
                else
                    op.LogMessage(level, "No supplied path resolved: " + path, tags);
            }
            catch (Exception ex)
            {
                if (hasDefault)
                    op.Result = fallback;
                else
                    op.LogMessage(level, ex.Message, tags, ex);
            }
            return op;
        }

        public static Signal GetResolvedValueFromPathSignal(object dictionary, string path) =>
            ResolvePathFromDictionary(dictionary, path);

        public static Signal ResolvePathHydration(string compactPath, bool signalFirst = true)
        {
            var op = Signal.Start("Resolve-PathHydration");
            try
            {
                var parts = Split(compactPath, '.');
                if (parts.Any(string.IsNullOrWhiteSpace))
                    throw new FormatException("Empty compact segment.");
                string prefix = signalFirst ? "$.*.#." : "";
                var result =
                    prefix + string.Join(".*.#.", parts.Take(Math.Max(0, parts.Count - 1)));
                if (parts.Count > 1)
                    result += ".";
                op.Result = result + "@.$.*.#." + parts.Last();
            }
            catch (Exception ex)
            {
                op.LogCritical(ex.Message);
            }
            return op;
        }
    }
}
