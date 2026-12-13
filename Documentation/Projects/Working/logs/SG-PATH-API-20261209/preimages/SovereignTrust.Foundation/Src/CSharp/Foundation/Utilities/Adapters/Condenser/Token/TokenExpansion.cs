using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Utilities.Adapters.Token;
using V = SignalGraph.ValueData;

namespace SovereignTrust.Foundation.Utilities.Adapters.Condenser.Token;
public static class TokenExpansion
{
    public static Signal InvokeFromContext(Signal conduction, object plan, Signal item)
    {
        var control = conduction?.GetControl(true) ?? conduction;
        var mapped = Paths.Read(control, "%.*.#.Adapters.*.#.MappedToken.@") as SovereignTrust.Foundation.Classes.Adapters.NativeMappedFamily;
        if (mapped == null)
        {
            return Signal.Start("Invoke-JsonTokenCondenser", conduction).LogMessage("Critical", "Native token owner was not found in the selected context.");
        }
        return Invoke(mapped.Conductor, conduction, plan, item);
    }

    public static Signal InvokeFromContext(Signal conduction, object plan, Signal item, string regexPattern)
    {
        // Deferred source hydration overrides the caller's immediate regex entirely.
        if (V.String(plan, "HydrationStyle").Equals("Deferred", StringComparison.OrdinalIgnoreCase) || regexPattern == null)
        {
            return InvokeFromContext(conduction, plan, item);
        }
        var operation = Signal.Start("Invoke-JsonTokenCondenser", conduction);
        try
        {
            var control = conduction?.GetControl(true) ?? conduction;
            var mapped = Paths.Read(control, "%.*.#.Adapters.*.#.MappedToken.@") as SovereignTrust.Foundation.Classes.Adapters.NativeMappedFamily;
            if (mapped == null)
            {
                throw new ArgumentException("Native token owner was not found in the selected context.");
            }
            var pattern = new Regex(regexPattern, RegexOptions.None, TimeSpan.FromSeconds(1));
            var path = V.String(plan, "Path");
            var source = Paths.Required(item, path) ?? throw new ArgumentException("Token source path resolved to null.");
            var value = CrawlPattern(source, mapped.Conductor, conduction, item, plan, pattern);
            Paths.Write(item, path, value);
            operation.SetResult(value);
        }
        catch (Exception error)
        {
            operation.LogMessage("Critical", error.Message, null, error);
        }
        return operation;
    }

    public static object CrawlPattern(object value, Conductor owner, Signal conduction, Signal item, object plan, Regex pattern, int depth = 0)
    {
        if (depth > 100)
        {
            throw new InvalidOperationException("Hydration object depth exceeds source JSON bound100.");
        }
        if (value is string text)
        {
            // Source custom patterns select matches; dispatch still uses [key/] tokens.
            foreach (Match match in pattern.Matches(text))
            {
                if (!match.Value.StartsWith('[') || !match.Value.EndsWith("/]") || match.Length < 4)
                {
                    continue;
                }
                var key = match.Value[1..^2];
                var replacement = TokenFunctions.Evaluate(key, owner, conduction, item, plan);
                if (ReferenceEquals(replacement, TokenFunctions.Missing))
                {
                    continue;
                }
                if (replacement is Array && replacement is not string[] || match.Value == text)
                {
                    return CrawlPattern(replacement, owner, conduction, item, plan, pattern, depth + 1);
                }
                var token = new Regex(@"\[" + Regex.Escape(key) + @".*?/\]", RegexOptions.Singleline, TimeSpan.FromSeconds(1));
                text = token.Replace(text, Interpolate(replacement));
            }
            return text;
        }
        if (value == null || value is Signal || value is SignalGraph.Graph || value is System.Xml.XmlNode)
        {
            return value;
        }
        if (value is IList list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                list[i] = CrawlPattern(list[i], owner, conduction, item, plan, pattern, depth + 1);
            }
            return value;
        }
        foreach (var member in V.Members(value).ToArray())
        {
            Paths.WriteMember(value, member.Key, CrawlPattern(member.Value, owner, conduction, item, plan, pattern, depth + 1));
        }
        return value;
    }

    static string Interpolate(object value)
    {
        if (value == null)
        {
            return "";
        }
        if (value is DateTime date)
        {
            return date.ToUniversalTime().ToString("o");
        }
        if (value is string[] strings)
        {
            return string.Join(", ", strings.Select(s => "\"" + s + "\""));
        }
        if (value is IDictionary || value is Array)
        {
            return V.Json(value);
        }
        return V.Text(value);
    }

    public static object ExpandString(string source, Conductor owner, Signal conduction, Signal item, object plan, bool deferred, int depth = 0)
    {
        if (depth > 32)
        {
            throw new InvalidOperationException("Token nesting limit (32) exhausted.");
        }
        var closingMarker = deferred ? '|' : '/';
        for (int pass = 0; pass < 128; pass++)
        {
            var openingPositions = new Stack<int>();
            int tokenStart = -1;
            int tokenEnd = -1;
            for (int i = 0; i < source.Length; i++)
            {
                if (source[i] == '[')
                {
                    openingPositions.Push(i);
                }
                else if (source[i] == ']' && openingPositions.Count > 0)
                {
                    var opening = openingPositions.Pop();
                    if (i > opening + 1 && source[i - 1] == closingMarker)
                    {
                        tokenStart = opening;
                        tokenEnd = i;
                        break;
                    }
                }
            }

            if (tokenStart < 0)
            {
                return source;
            }
            var key = source[(tokenStart + 1)..(tokenEnd - 1)];
            // Immediate inner paths may occur inside an outer deferred expression.
            key = V.Text(ExpandString(key, owner, conduction, item, plan, false, depth + 1));
            var replacement = TokenFunctions.Evaluate(key, owner, conduction, item, plan);
            if (ReferenceEquals(replacement, TokenFunctions.Missing))
            {
                return source;
            }
            if (replacement is Array && replacement is not string[])
            {
                return replacement;
            }
            if (tokenStart == 0 && tokenEnd == source.Length - 1)
            {
                return replacement;
            }
            var next = source[..tokenStart] + Interpolate(replacement) + source[(tokenEnd + 1)..];
            if (next == source)
            {
                return source;
            }
            source = next;
        }

        throw new InvalidOperationException("Token replacement limit (128) exhausted.");
    }

    public static object Crawl(object value, Conductor owner, Signal conduction, Signal item, object plan, bool deferred, int depth = 0)
    {
        if (depth > 100)
        {
            throw new InvalidOperationException("Hydration object depth exceeds source JSON bound100.");
        }
        if (value is string text)
        {
            var expanded = ExpandString(text, owner, conduction, item, plan, deferred);
            if (expanded is string unchanged && unchanged == text)
            {
                return text;
            }
            return Crawl(expanded, owner, conduction, item, plan, deferred, depth + 1);
        }

        if (value == null || value is Signal || value is SignalGraph.Graph || value is System.Xml.XmlNode)
        {
            return value;
        }
        if (value is IList list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                list[i] = Crawl(list[i], owner, conduction, item, plan, deferred, depth + 1);
            }
            return value;
        }

        foreach (var member in V.Members(value).ToArray())
        {
            Paths.WriteMember(value, member.Key, Crawl(member.Value, owner, conduction, item, plan, deferred, depth + 1));
        }
        return value;
    }

    public static Signal Invoke(Conductor owner, Signal conduction, object plan, Signal item)
    {
        var operation = Signal.Start("Invoke-JsonTokenCondenser", conduction);
        try
        {
            var path = V.String(plan, "Path");
            var value = Paths.Required(item, path) ?? throw new ArgumentException("Token source path resolved to null.");
            var deferred = V.String(plan, "HydrationStyle").Equals("Deferred", StringComparison.OrdinalIgnoreCase);
            // The source crawls objects in place; scalar strings are wrapped by Map.Invoke.
            value = Crawl(value, owner, conduction, item, plan, deferred);
            Paths.Write(item, path, value);
            operation.SetResult(value);
        }
        catch (Exception error)
        {
            operation.LogMessage("Critical", error.Message, null, error);
        }

        return operation;
    }
}
