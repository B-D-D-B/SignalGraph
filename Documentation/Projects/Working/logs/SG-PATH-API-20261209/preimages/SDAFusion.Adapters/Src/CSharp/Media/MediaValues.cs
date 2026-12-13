using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using SignalGraph;
using V = SignalGraph.ValueData;

namespace SDAFusion.Adapters.Media;
internal static class MediaValues
{
    // Traverse only Media's fixed internal paths through native member access.
    public static Signal MediaPath(object root, string path)
    {
        if (path != "%.@.Config" && path != "*.#.VisionResponse_OpenAI.@.choices.0.message.content" && path != "*.#.VisionResponse_FoundryOpenAI.@.choices.0.message.content" && path != "*.#.GeneratedResponse_OpenAI.@" && path != "*.#.GeneratedResponse_FoundryOpenAI.@")
            throw new ArgumentException("Unsupported internal Media path");
        var operationSignal = SignalGraph.Signal.Start("Resolve-PathFromDictionary", root);
        try
        {
            if (!Paths.TryRead(root, path, out var current) || current == null)
                throw new ArgumentException("Media path result is absent.");
            operationSignal.SetResult(current);
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", error.Message, null, error);
        }

        return operationSignal;
    }

    public static object Get(object host, string name, object fallback = null) => Paths.TryMember(host, name, out var v) ? v : fallback;
    public static Dictionary<string, object> D(params object[] pairs)
    {
        var dictionary = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < pairs.Length; i += 2)
            dictionary.Add((string)pairs[i], pairs[i + 1]);
        return dictionary;
    }

    public static string Text(object value)
    {
        return value == null ? "" : value is string s ? s : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    public static int Int(object value, int fallback = 0)
    {
        if (value == null)
            return fallback;
        if (value is string s && s.Length == 0)
            return 0;
        if (value is Array)
            throw new ArgumentException("Array cannot bind to Int32.");
        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    public static double Double(object value, double fallback)
    {
        if (value == null)
            return fallback;
        if (value is string s && s.Length == 0)
            return 0;
        if (value is Array)
            throw new ArgumentException("Array cannot bind to Double.");
        return Convert.ToDouble(value, CultureInfo.InvariantCulture);
    }

    public static bool Bool(object value)
    {
        if (value == null)
            return false;
        if (value is string s)
            return s.Length != 0;
        if (value is Array a)
            return a.Length > 1 || (a.Length == 1 && Bool(a.GetValue(0)));
        return Convert.ToBoolean(value, CultureInfo.InvariantCulture);
    }

    public static object[] Items(object value)
    {
        if (value == null)
            return Array.Empty<object>();
        return value is Array a ? a.Cast<object>().ToArray() : new[]
        {
            value
        };
    }

    public static bool Leaf(string path, bool wildcard)
    {
        if (string.IsNullOrEmpty(path))
            return false;
        if (!wildcard || path.IndexOfAny(new[] { '*', '?', '[' }) < 0)
            return File.Exists(path);
        var parent = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(parent))
            parent = Directory.GetCurrentDirectory();
        if (!Directory.Exists(parent))
            return false;
        var pattern = Path.GetFileName(path);
        var regex = "^";
        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c == '`' && i + 1 < pattern.Length)
                regex += Regex.Escape(pattern[++i].ToString());
            else if (c == '*')
                regex += ".*";
            else if (c == '?')
                regex += ".";
            else if (c == '[')
            {
                int end = pattern.IndexOf(']', i + 1);
                if (end < 0)
                    throw new ArgumentException("Invalid wildcard pattern");
                regex += pattern.Substring(i, end - i + 1);
                i = end;
            }
            else
                regex += Regex.Escape(c.ToString());
        }

        return Directory.EnumerateFiles(parent).Any(p => Regex.IsMatch(Path.GetFileName(p), regex + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
    }

    public static int PropertyCount(object value)
    {
        if (value == null)
            return 0;
        return value.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public).Count(p => p.GetIndexParameters().Length == 0);
    }
}
