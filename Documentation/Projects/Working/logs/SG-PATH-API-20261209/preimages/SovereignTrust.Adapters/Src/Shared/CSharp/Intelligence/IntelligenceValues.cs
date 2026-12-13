using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using SignalGraph;
using V = SignalGraph.ValueData;
using SovereignTrust.Foundation.Classes.Adapters.Condenser;

namespace SovereignTrust.Adapters.Intelligence;
internal static class Iv
{
    internal static readonly string[] ReasoningEfforts = { "none", "minimal", "low", "medium", "high", "xhigh", "max" };

    internal static object U(object x) => x is JValue scalar ? scalar.Value : x;

    internal static object G(object x, string key)
    {
        x = U(x);
        if (x == null)
        {
            return null;
        }

        if (x is IDictionary dictionary)
        {
            return U(dictionary[key]);
        }

        if (x is JObject json)
        {
            return U(json.GetValue(key, StringComparison.OrdinalIgnoreCase));
        }

        return Paths.TryMember(x, key, out var value) ? U(value) : null;
    }

    internal static bool H(object x, string key)
    {
        x = U(x);
        if (x is IDictionary dictionary)
        {
            return dictionary.Contains(key);
        }

        if (x is JObject json)
        {
            return json.Properties().Any(property => property.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
        }

        return Paths.TryMember(x, key, out _);
    }

    internal static string[] Keys(object x)
    {
        x = U(x);
        if (x is IDictionary dictionary)
        {
            return dictionary.Keys.Cast<object>().Select(key => key as string ?? throw new ArgumentException("field")).ToArray();
        }

        if (x is JObject json)
        {
            return json.Properties().Select(property => property.Name).ToArray();
        }

        return V.Members(x).Select(member => member.Key).ToArray();
    }

    internal static bool Object(object x) => U(x) is IDictionary or JObject;

    internal static object[] A(object x)
    {
        x = U(x);
        if (x == null)
        {
            return new object[] { null };
        }

        if (x is string || x is IDictionary || x is JObject)
        {
            return new[] { x };
        }

        if (x is IEnumerable sequence)
        {
            return sequence.Cast<object>().Select(U).ToArray();
        }

        return new[] { x };
    }

    internal static string T(object x) => V.Text(U(x));
    internal static string S(object x, string key) => T(G(x, key));

    internal static bool Truth(object x)
    {
        x = U(x);
        return x switch
        {
            null => false,
            bool boolean => boolean,
            string text => text.Length > 0,
            Array array => array.Length > 1 || array.Length == 1 && Truth(array.GetValue(0)),
            int number => number != 0,
            long number => number != 0,
            decimal number => number != 0,
            double number => number != 0,
            _ => true
        };
    }

    internal static Dictionary<string, object> D(params object[] p)
    {
        var dictionary = new Dictionary<string, object>(StringComparer.Ordinal);
        for (int index = 0; index < p.Length; index += 2)
        {
            dictionary.Add((string)p[index], p[index + 1]);
        }

        return dictionary;
    }

    internal static bool Int(object x) => U(x) is int or long;
    internal static bool Nonempty(object x) => U(x) is string text && !string.IsNullOrWhiteSpace(text);

    internal static string Required(object x)
    {
        if (!Nonempty(x))
        {
            throw new ArgumentException("string");
        }

        return (string)U(x);
    }

    internal static void Fields(object x, string[] allowed, string[] required)
    {
        if (!Object(x))
        {
            throw new ArgumentException("object");
        }

        var keys = Keys(x);
        if (keys.Any(key => !allowed.Contains(key, StringComparer.Ordinal)) ||
            required.Any(key => !keys.Contains(key, StringComparer.Ordinal)))
        {
            throw new ArgumentException("field");
        }
    }

    internal static Signal Path(object x, string path, string level = "Critical")
    {
        var signal = SignalGraph.Signal.Start("Resolve-PathFromDictionary", x);
        try
        {
            if (Paths.TryRead(x, path, out var value) && value != null)
            {
                signal.SetResult(value);
            }
            else
            {
                signal.LogMessage(level, "No supplied path resolved: " + path);
            }
        }
        catch (Exception error)
        {
            signal.LogMessage("Critical", error.Message, null, error);
        }

        return signal;
    }

    internal static object Read(object x, string path) => Paths.Read(x, path);

    internal static void Attach(Signal s, object x)
    {
        var jacket = SignalGraph.Signal.Start(s.Name + ".Jacket");
        jacket.SetResult(x);
        s.SetJacket(jacket);
    }

    internal static object Clone(object p) => MemoryCondenser.ClonePlan(p);

    internal static bool Put(Signal op, object host, string path, object value)
    {
        var mutation = Mutations.AddPathToDictionary(host, path, value);
        op.MergeSignal(mutation);
        return !mutation.Failure();
    }

    internal static string Json(object x, bool pretty = false, int depth = 100)
    {
        Depth(x, 0, depth);
        return V.Json(x, pretty);
    }

    static void Depth(object x, int at, int max)
    {
        x = U(x);
        if (x == null || x is string || x.GetType().IsPrimitive || x is decimal)
        {
            return;
        }

        if (at > max)
        {
            throw new ArgumentException("JSON depth exceeds source limit");
        }

        if (x is IEnumerable sequence && x is not IDictionary && x is not JObject)
        {
            foreach (var element in sequence)
            {
                Depth(element, at + 1, max);
            }
        }
        else
        {
            foreach (var key in Keys(x))
            {
                Depth(G(x, key), at + 1, max);
            }
        }
    }

    internal static object Parse(string text) => JToken.Parse(text);

    internal static string Normalized(string text, object usage = null)
    {
        var normalized = D("choices", new[] { D("message", D("role", "assistant", "content", text)) });
        if (usage != null)
        {
            normalized["usage"] = usage;
        }

        return Json(normalized);
    }

    internal static Signal Handle(Signal op, object plan, Signal item, Signal conduction,
        SovereignTrust.Adapters.Transport.CondenserTransportInvocation format, bool codex = false, bool openai = false)
    {
        var messagePath = G(plan, "Path");
        if (codex && !Nonempty(messagePath))
        {
            throw new ArgumentException("HandleMessage requires Plan.Path.");
        }

        var message = Path(item, T(messagePath));
        op.MergeSignal(message);
        if (message.Failure() || codex && !message.HasResult())
        {
            return op;
        }

        var formatPath = Path(plan, "Format", "Information");
        var formatValue = formatPath.HasResult() ? formatPath.GetResult() : null;
        bool apply = codex ? formatValue != null && !string.IsNullOrWhiteSpace(T(formatValue)) : Truth(formatValue);
        if (apply)
        {
            var formatSignal = SignalGraph.Signal.Start("Intelligence.Format", item);
            formatSignal.SetJacket(message);
            if (item.GetPointer() != null)
            {
                formatSignal.SetPointer((Graph)item.GetPointer());
            }

            var result = format?.Invoke("Format", T(formatValue), conduction, plan, formatSignal)
                ?? throw new InvalidOperationException("Formatter unavailable.");
            op.MergeSignal(result);
            if (result.Failure() || !result.HasResult())
            {
                return op;
            }

            if (!codex)
            {
                message.SetResult(result.GetResult());
            }
            else
            {
                op.SetResult(result.GetResult());
                return op;
            }
        }

        if (message.HasResult())
        {
            op.SetResult(message.GetResult());
        }

        return op;
    }
}
