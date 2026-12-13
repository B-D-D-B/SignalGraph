using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Text.RegularExpressions;
using System.IO;
using System.Xml;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;

using V = SignalGraph.ValueData;

namespace SovereignTrust.Foundation.Utilities.Adapters.Token;
public static partial class TokenFunctions
{
    public static Signal ResolveDynamic(string path, Conductor owner, Signal conduction, Signal item, object plan)
    {
        var operation = Signal.Start("Resolve-TokenDynamic", conduction);
        try
        {
            operation.SetResult(Dynamic(path, owner, conduction, item, plan));
        }
        catch (Exception error)
        {
            operation.LogMessage("Critical", error.Message, null, error);
        }

        return operation;
    }

    public static Signal Invoke(string kind, Conductor owner, string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operation = Signal.Start("Token_" + kind + ".Invoke", item);
        try
        {
            if (!string.Equals(activity, "Get", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Unsupported Token_" + kind + " activity: " + activity);
            }
            var path = V.String(plan, "Path", V.String(plan, "Key"));
            if (string.IsNullOrWhiteSpace(path))
            {
                operation.LogMessage("Warning", "Token path is empty.");
                return operation;
            }

            object result = null;
            bool found = true;
            switch (kind)
            {
                case "Dynamic":
                    result = Dynamic(path, owner, conduction, item, plan);
                    break;
                case "Memory":
                    result = Memory(path, conduction, item, plan, out found);
                    break;
                case "Environment":
                case "System":
                    var environmentPath = path.StartsWith("Environment.", StringComparison.Ordinal) ? path[12..] : path;
                    var segments = environmentPath.Split('.');
                    var scope = segments.Length == 2 ? segments[0] : "";
                    var key = segments.Length == 2 ? segments[1] : segments[0];
                    result = scope.ToLowerInvariant() switch
                    {
                        "process" => Environment.GetEnvironmentVariable(key, EnvironmentVariableTarget.Process),
                        "user" => Environment.GetEnvironmentVariable(key, EnvironmentVariableTarget.User),
                        "machine" => Environment.GetEnvironmentVariable(key, EnvironmentVariableTarget.Machine),
                        _ => Environment.GetEnvironmentVariable(key, EnvironmentVariableTarget.Process) is string p && p.Length > 0 ? p : Environment.GetEnvironmentVariable(key, EnvironmentVariableTarget.User) is string u && u.Length > 0 ? u : Environment.GetEnvironmentVariable(key, EnvironmentVariableTarget.Machine)
                    };
                    found = result != null;
                    break;
                case "Formatter":
                    result = Formatter(path, plan);
                    break;
                case "Storage":
                    var storage = path.Split('.');
                    if (storage.Length < 3)
                    {
                        throw new ArgumentException("Storage token needs family.slot.activity.");
                    }
                    if (!V.Truth(Paths.Read(plan, "Config.VirtualPath")))
                    {
                        Paths.Write(plan, "Config.VirtualPath", path);
                    }
                    var response = owner.InvokeFamily(storage[0], storage[1], storage[2], conduction, plan, item);
                    if (operation.MergeSignalAndVerifyFailure(response))
                    {
                        return operation;
                    }
                    result = response.Result;
                    found = response.HasResult();
                    break;
                case "Conduction":
                case "Generator":
                case "Navigator":
                    // These exact source handlers name absent System.<owner> variable APIs.
                    throw new NotSupportedException("Source System." + kind + " variable API is unavailable.");
                default:
                    throw new ArgumentException("Unknown built-in token: " + kind);
            }

            if (found)
            {
                operation.SetResult(result);
            }
            else
            {
                operation.LogMessage("Warning", "Token path did not resolve: " + path);
            }
        }
        catch (Exception error)
        {
            operation.LogMessage("Critical", error.Message, null, error);
        }

        return operation;
    }

    public static object Evaluate(string token, Conductor owner, Signal conduction, Signal item, object plan)
    {
        var first = token.IndexOf('.');
        var kind = first < 0 ? token : token[..first];
        var request = V.Dictionary("Path", token);
        if (Paths.TryMember(plan, "Config", out var config))
        {
            Paths.WriteMember(request, "Config", config);
        }
        var result = owner.InvokeFamily("Token", kind, "Get", conduction, request, item);
        if (result.Failure())
        {
            throw new InvalidOperationException(string.Join("; ", result.Entries.Where(e => e.Level == "Critical").Select(e => e.Message)));
        }
        if (!result.HasResult())
        {
            return Missing;
        }
        return result.Result;
    }

    public static readonly object Missing = new();
    public static object Memory(string path, Signal conduction, Signal item, object plan, out bool found)
    {
        if (path.StartsWith("Memory.", StringComparison.Ordinal))
        {
            path = path[7..];
        }
        var scopeSeparator = path.IndexOf('.');
        var scope = scopeSeparator < 0 ? "Item" : path[..scopeSeparator];
        var memberPath = scopeSeparator < 0 ? path : path[(scopeSeparator + 1)..];
        object fallback = null;
        bool hasDefault = false;
        foreach (char delimiter in new[] { '|', '=' })
        {
            var at = FallbackDelimiter(memberPath, delimiter);
            if (at >= 0)
            {
                fallback = memberPath[(at + 1)..];
                memberPath = memberPath[..at];
                hasDefault = true;
            }
        }

        object scopeValue = null;
        bool needsValueSuffix = false;
        switch (scope.ToLowerInvariant())
        {
            case "item":
                scopeValue = item;
                break;
            case "signal":
            case "conduction":
                scopeValue = conduction;
                break;
            case "control":
                scopeValue = conduction.GetControl(true);
                break;
            case "plan":
                scopeValue = plan;
                break;
            case "cache":
                scopeValue = Paths.Read(conduction.GetControl(true), "*.#");
                needsValueSuffix = true;
                break;
            case "generation":
                scopeValue = Paths.Read(item, "*.#");
                needsValueSuffix = true;
                break;
            case "adapters":
                scopeValue = Paths.Read(conduction, "*.#.Adapters.@.@.#");
                break;
        }

        if (needsValueSuffix && !memberPath.Contains(".@"))
        {
            var at = memberPath.IndexOfAny(new[] { '.', '^' });
            memberPath = at < 0 ? memberPath + ".@" : memberPath[..at] + ".@." + memberPath[(at + 1)..];
        }

        found = Paths.TryRead(scopeValue, memberPath, out var value);
        if (hasDefault && (!found || value == null))
        {
            found = true;
            return fallback;
        }

        return value;
    }

    static int FallbackDelimiter(string text, char delimiter)
    {
        int brackets = 0;
        char quote = '\0';
        for (int i = 0; i < text.Length; i++)
        {
            var current = text[i];
            if (quote != '\0')
            {
                if (current == quote)
                {
                    if (i + 1 < text.Length && text[i + 1] == quote)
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
            if (current is '\'' or '"')
            {
                quote = current;
            }
            else if (current == '[')
            {
                brackets++;
            }
            else if (current == ']')
            {
                brackets--;
            }
            else if (current == delimiter && brackets == 0)
            {
                return i;
            }
        }
        return -1;
    }

    public static object Formatter(string path, object plan)
    {
        var pieces = path.Split('.', 3);
        var kind = pieces.Length > 1 ? pieces[1] : "";
        var content = pieces.Length > 2 ? pieces[2] : "";
        switch (kind.ToLowerInvariant())
        {
            case "string":
                return V.Json(content);
            case "json":
                return V.Parse(content);
            case "filepath":
                if (content.Contains('/') || content.Contains('\\'))
                {
                    return content;
                }
                var segments = content.Split('.');
                var separator = Path.DirectorySeparatorChar;
                return segments[0].Length == 1 ? segments[0] + ":" + separator + string.Join(separator, segments.Skip(1)) : new string(separator, 2) + segments[0] + separator + string.Join(separator, segments.Skip(1));
            case "virtualfolder":
                return content.Replace('.', '/') + "/";
            default:
                throw new ArgumentException("Formatter handler unavailable: " + kind);
        }
    }

    public static bool Boolean(object value)
    {
        if (value is bool b)
        {
            return b;
        }
        if (value is string s)
        {
            return s.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        return V.Truth(value);
    }

    public static object Equal(object left, object right)
    {
        if (left is Array a)
        {
            return a.Cast<object>().Where(v => V.Truth(Equal(v, right))).ToArray();
        }
        if (left == null)
        {
            return right == null;
        }
        if (left is string s)
        {
            return string.Equals(s, V.Text(right), StringComparison.OrdinalIgnoreCase);
        }
        if (left is bool b)
        {
            return b == V.Truth(right);
        }
        if (left is IConvertible && left is not DateTime)
        {
            try
            {
                return Convert.ToDecimal(left, CultureInfo.InvariantCulture) == Convert.ToDecimal(right, CultureInfo.InvariantCulture);
            }
            catch
            {
                return false;
            }
        }

        return Equals(left, right);
    }
}
