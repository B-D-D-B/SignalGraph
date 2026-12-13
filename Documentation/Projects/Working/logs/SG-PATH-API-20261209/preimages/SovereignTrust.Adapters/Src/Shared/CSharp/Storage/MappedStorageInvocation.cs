using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using SignalGraph;
using V = SignalGraph.ValueData;

namespace SovereignTrust.Adapters.Storage;

public delegate Signal MappedStorageInvocation(string adapter, string activity, Signal conduction, object plan, Signal item);

internal static class StorageValues
{
    public static object Get(object value, string name, bool exact = false) =>
        V.Members(value).FirstOrDefault(member => string.Equals(member.Key, name, exact ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)).Value;

    public static bool Has(object value, string name, bool exact = false) =>
        V.Members(value).Any(member => string.Equals(member.Key, name, exact ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase));

    public static string Text(object value)
    {
        if (value is bool boolean)
        {
            return boolean ? "True" : "False";
        }

        return V.Text(value);
    }

    public static string S(object value, string name, string fallback = "") => Get(value, name) is { } result ? Text(result) : fallback;

    public static Dictionary<string, object> D(params object[] pairs)
    {
        var result = new Dictionary<string, object>(StringComparer.Ordinal);
        for (var index = 0; index < pairs.Length; index += 2)
        {
            result.Add((string)pairs[index], pairs[index + 1]);
        }

        return result;
    }

    public static bool Structured(object value) => value is IDictionary || value is object[];
    public static Signal Fail(Signal signal, string message) => signal.LogMessage("Critical", message);
    public static string Suffix(string path, string suffix) => !string.IsNullOrEmpty(suffix) && !path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? path + suffix : path;
    public static string EncodedPath(string path) => string.Join("/", path.Split('/').Select(Uri.EscapeDataString));
    public static object Plan(object config) => D("Config", config);

    public static Signal Send(MappedStorageInvocation dispatch, string method, Signal conduction, object config, Signal item)
        => dispatch == null ? throw new InvalidOperationException("Mapped REST invocation is unavailable.") : dispatch("Condenser.Rest", method, conduction, Plan(config), item);

    public static object[] Array(object value) => value is Array array ? array.Cast<object>().ToArray() : throw new ArgumentException("Array required.");

    // PowerShell wildcard grammar used by the characterized List helpers, without a shell dependency.
    static Regex Wildcard(string pattern)
    {
        var regex = new StringBuilder("\\A");
        for (var index = 0; index < pattern.Length; index++)
        {
            var character = pattern[index];
            if (character == '`')
            {
                if (++index == pattern.Length)
                {
                    regex.Append(Regex.Escape("`"));
                }
                else
                {
                    regex.Append(Regex.Escape(pattern[index].ToString()));
                }
            }
            else if (character == '*')
            {
                regex.Append(".*");
            }
            else if (character == '?')
            {
                regex.Append('.');
            }
            else if (character == '[')
            {
                var classEnd = pattern.IndexOf(']', index + 1);
                if (classEnd < 0 || classEnd == index + 1)
                {
                    throw new ArgumentException("Invalid wildcard character class.");
                }

                regex.Append('[');
                for (var classIndex = index + 1; classIndex < classEnd; classIndex++)
                {
                    var classCharacter = pattern[classIndex];
                    if (classCharacter == '`' && classIndex + 1 < classEnd)
                    {
                        regex.Append(Regex.Escape(pattern[++classIndex].ToString()));
                    }
                    else if (classCharacter is '\\' or '^')
                    {
                        regex.Append('\\').Append(classCharacter);
                    }
                    else
                    {
                        regex.Append(classCharacter);
                    }
                }

                regex.Append(']');
                index = classEnd;
            }
            else
            {
                regex.Append(Regex.Escape(character.ToString()));
            }
        }

        return new Regex(regex.Append("\\z").ToString(), RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(1));
    }

    internal static bool MatchesWildcard(string value, string pattern) => Wildcard(pattern).IsMatch(value);

    public static object ListResult(List<Dictionary<string, object>> items, object config)
    {
        var sort = S(config, "SortBy");
        if (string.IsNullOrWhiteSpace(sort))
        {
            sort = "FileName";
        }

        var direction = S(config, "SortDirection");
        if (string.IsNullOrWhiteSpace(direction))
        {
            direction = "Descending";
        }

        var canonicalSort = new[] { "FileName", "DateTime", "Size" }.FirstOrDefault(name => name.Equals(sort, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException("Invalid List SortBy.");
        if (!new[] { "Ascending", "Descending" }.Contains(direction, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Invalid List SortDirection.");
        }

        var filter = S(config, "Filter");
        if (!string.IsNullOrWhiteSpace(filter))
        {
            var pattern = Wildcard(filter);
            items = items.Where(item => pattern.IsMatch(Text(item["FileName"]))).ToList();
        }

        var multiplier = direction.Equals("Descending", StringComparison.OrdinalIgnoreCase) ? -1 : 1;
        items.Sort((first, second) =>
        {
            var firstValue = first[canonicalSort];
            var secondValue = second[canonicalSort];
            if (firstValue == null && secondValue != null)
            {
                return 1;
            }

            if (firstValue != null && secondValue == null)
            {
                return -1;
            }

            if (firstValue != null && secondValue != null)
            {
                int comparison;
                if (canonicalSort == "Size")
                {
                    comparison = Convert.ToInt64(firstValue).CompareTo(Convert.ToInt64(secondValue));
                }
                else if (canonicalSort == "DateTime")
                {
                    comparison = DateTime.Parse(Text(firstValue), CultureInfo.InvariantCulture).CompareTo(DateTime.Parse(Text(secondValue), CultureInfo.InvariantCulture));
                }
                else
                {
                    comparison = StringComparer.OrdinalIgnoreCase.Compare(Text(firstValue), Text(secondValue));
                }

                if (comparison != 0)
                {
                    return multiplier * Math.Sign(comparison);
                }
            }

            var tie = StringComparer.OrdinalIgnoreCase.Compare(Text(first["FileName"]), Text(second["FileName"]));
            if (tie != 0)
            {
                return tie;
            }

            tie = StringComparer.OrdinalIgnoreCase.Compare(Text(first["VirtualPath"]), Text(second["VirtualPath"]));
            return tie != 0 ? tie : StringComparer.Ordinal.Compare(Text(first["VirtualPath"]), Text(second["VirtualPath"]));
        });
        return D("Items", items.Cast<object>().ToArray(), "Count", items.Count);
    }

    public static string ListType(object config)
    {
        // Validate all options before the Directory early return, as in the original helper.
        var sort = S(config, "SortBy");
        var direction = S(config, "SortDirection");
        if (!string.IsNullOrWhiteSpace(sort) && !new[] { "FileName", "DateTime", "Size" }.Contains(sort, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Invalid List SortBy.");
        }

        if (!string.IsNullOrWhiteSpace(direction) && !new[] { "Ascending", "Descending" }.Contains(direction, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Invalid List SortDirection.");
        }

        var type = S(config, "Type");
        if (string.IsNullOrWhiteSpace(type))
        {
            type = "File";
        }

        if (!new[] { "File", "Directory" }.Contains(type, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Invalid List Type.");
        }

        return type;
    }
}
