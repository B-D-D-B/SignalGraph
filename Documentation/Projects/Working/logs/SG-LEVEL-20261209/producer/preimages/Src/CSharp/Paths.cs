using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.XPath;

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

    internal static class PathEngine
    {
        internal readonly struct Traversal
        {
            internal bool Found { get; }
            internal object Value { get; }
            internal Exception Error { get; }
            internal string MissingFilterArrayKey { get; }
            internal string MissingFilterArraySegment { get; }
            internal Traversal(bool found, object value, Exception error = null,
                string missingFilterArrayKey = null, string missingFilterArraySegment = null)
            {
                Found = found; Value = value; Error = error;
                MissingFilterArrayKey = missingFilterArrayKey; MissingFilterArraySegment = missingFilterArraySegment;
            }
        }

        internal sealed class ParsedSegment
        {
            internal string Raw { get; }
            internal string Key { get; }
            internal bool IsQuoted { get; }
            internal FilterSegment Filter { get; }
            internal int? Index { get; }
            internal int? MemberIndex { get; }
            internal string NameProperty { get; }
            internal string NameExpected { get; }
            internal ParsedSegment(string raw, string key, bool quoted, FilterSegment filter)
            {
                Raw = raw; Key = key; IsQuoted = quoted; Filter = filter;
                if (filter != null && !filter.IsFilter && int.TryParse(raw.Substring(raw.IndexOf('[') + 1).TrimEnd(']'), out int index))
                    Index = index;
                if (int.TryParse(key, out int memberIndex)) MemberIndex = memberIndex;
                NameProperty = "Name"; NameExpected = key;
                int equals = key.IndexOf('=');
                if (!quoted && equals >= 0)
                { NameProperty = key.Substring(0, equals); NameExpected = Literal(key.Substring(equals + 1)); }
            }
        }

        internal sealed class ParsedCandidate
        {
            internal string Path { get; }
            internal IReadOnlyList<ParsedSegment> Segments { get; }
            internal XPathExpression XPath { get; }
            internal ParsedCandidate(string path, IEnumerable<ParsedSegment> segments, XPathExpression xpath)
            { Path = path; Segments = Array.AsReadOnly(segments.ToArray()); XPath = xpath; }
        }

        internal static void ValidateSegment(string segment)
        { ParseSegment(segment); }

        static ParsedSegment ParseSegment(string segment)
        {
            if (string.IsNullOrWhiteSpace(segment)) throw new FormatException("Empty path segment.");
            if (segment[0] == '\'' || segment[0] == '"')
            {
                char quote = segment[0];
                for (int i = 1; i < segment.Length; i++)
                    if (segment[i] == quote)
                    {
                        if (i + 1 < segment.Length && segment[i + 1] == quote) { i++; continue; }
                        if (i != segment.Length - 1) throw new FormatException("Text after quoted segment.");
                        return new ParsedSegment(segment, Key(segment), true, null);
                    }
                throw new FormatException("Unclosed quoted segment.");
            }
            var key = Key(segment);
            var filter = segment.IndexOf('[') >= 0 ? InvokeParseFilterSegment(segment) : null;
            return new ParsedSegment(segment, key, false, filter);
        }

        internal static List<ParsedCandidate> ParseResolution(string path)
        {
            if (path == null) throw new FormatException("Path cannot be null.");
            if (path.Length == 0) return new List<ParsedCandidate> { new ParsedCandidate(path, Array.Empty<ParsedSegment>(), null) };
            var candidates = Split(path, ',');
            var parsed = new List<ParsedCandidate>();
            foreach (var candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate)) throw new FormatException("Empty alternative path.");
                var tails = Split(candidate, '^');
                if (tails.Count > 2) throw new FormatException("Only one XPath tail is supported.");
                var segments = Split(tails[0], '.').Select(ParseSegment).ToArray();
                XPathExpression xpath = null;
                if (tails.Count == 2)
                {
                    if (string.IsNullOrWhiteSpace(tails[1])) throw new FormatException("Empty XPath tail.");
                    xpath = XPathExpression.Compile(XPath(tails[1]));
                }
                parsed.Add(new ParsedCandidate(candidate, segments, xpath));
            }
            return parsed;
        }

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
            string actual = ValueData.Text(value);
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

        internal static Traversal ReadStep(object host, string segment)
        {
            try { return ReadStep(host, ParseSegment(segment)); }
            catch (Exception error) { return new Traversal(false, null, error); }
        }

        static Traversal ReadStep(object host, ParsedSegment segment)
        {
            try
            {
                bool found = StepCore(host, segment, out var value, out var missingArray);
                return new Traversal(found, value, missingFilterArrayKey: missingArray,
                    missingFilterArraySegment: missingArray == null ? null : segment.Raw);
            }
            catch (Exception error) { return new Traversal(false, null, error); }
        }

        internal static bool Step(object host, string segment, out object value)
        {
            var step = ReadStep(host, segment);
            if (step.Error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(step.Error).Throw();
            value = step.Value;
            return step.Found;
        }

        static bool StepCore(object host, ParsedSegment segment, out object value, out string missingArray)
        {
            value = null;
            missingArray = null;
            string key = segment.Key;
            if (host == null) return false;
            if (segment.IsQuoted) return TryMember(host, key, out value);
            if (segment.Raw == "$" && host is Signal)
            {
                value = host;
                return true;
            }
            if (segment.Filter != null)
            {
                var f = segment.Filter;
                object array;
                if (!TryMember(host, f.ArrayKey, out array))
                {
                    if (f.IsFilter) missingArray = f.ArrayKey;
                    return false;
                }
                if (array == null) return false;
                if (!(array is IEnumerable items) || array is string)
                    throw new InvalidOperationException("Index/filter host must be a collection.");
                if (f.IsFilter)
                {
                    value = items
                        .Cast<object>()
                        .Where(item => f.Filters.All(filter => FilterMatch(item, filter)))
                        .ToList();
                    return ((List<object>)value).Count > 0;
                }
                if (!segment.Index.HasValue) return false;
                int index = segment.Index.Value;
                var seq = items.Cast<object>().ToList();
                if (index < 0 || index >= seq.Count)
                    return false;
                value = seq[index];
                return true;
            }
            if (host is IList list)
            {
                if (key == "Count")
                {
                    value = list.Count;
                    return true;
                }
                if (segment.MemberIndex.HasValue)
                {
                    int index = segment.MemberIndex.Value;
                    if (index < 0 || index >= list.Count)
                        return false;
                    value = list[index];
                    return true;
                }
                foreach (var item in list)
                    if (
                        TryMember(item, segment.NameProperty, out var v)
                        && string.Equals(
                            ValueData.Text(v),
                            segment.NameExpected,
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
            return false;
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

        internal static Traversal Resolve(object root, ParsedCandidate candidate)
        {
            try { return ResolveOne(root, candidate); }
            catch (Exception error) { return new Traversal(false, null, error); }
        }

        internal static string XPath(string tail)
        {
            if (tail.StartsWith("/")) return tail;
            if (tail.StartsWith(".")) tail = tail.Substring(1);
            var parts = Split(tail, '.');
            if (parts.Any(string.IsNullOrWhiteSpace)) throw new FormatException("Empty XPath segment.");
            return Regex.Replace("//" + string.Join("/", parts), @"\[(?<k>[^=\]]+?)=(?<v>[^\]]+?)\]", m =>
                "[@" + m.Groups["k"].Value.Trim() + "='" + m.Groups["v"].Value.Trim().Trim('\'', '"') + "']");
        }

        static Traversal ResolveOne(object root, ParsedCandidate candidate)
        {
            object value = root;
            foreach (var segment in candidate.Segments)
            {
                var step = ReadStep(value, segment);
                if (step.Error != null || !step.Found) return step;
                value = step.Value;
            }
            if (candidate.XPath != null)
            {
                if (value == null) return new Traversal(false, null);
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
                var nodes = document.CreateNavigator().Select(candidate.XPath);
                var values = new List<object>();
                while (nodes.MoveNext()) values.Add(XmlValue(((IHasXmlNode)nodes.Current).GetNode()));
                if (values.Count == 0) return new Traversal(false, null);
                value =
                    values.Count == 0 ? null
                    : values.Count == 1 ? values[0]
                    : (object)values;
            }
            return new Traversal(true, value);
        }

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
