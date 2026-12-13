using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SignalGraph;
using V = SignalGraph.ValueData;

namespace SovereignTrust.Adapters.Transport;

public delegate Signal MappedTransportInvocation(string adapter, string activity, Signal conduction, object plan, Signal item);
public delegate Signal CondenserTransportInvocation(string slot, string activity, Signal conduction, object plan, Signal item);

internal static class TransportValues
{
    internal static object Get(object value, string name, object fallback = null)
    {
        var member = V.Members(value).FirstOrDefault(candidate => string.Equals(candidate.Key, name, StringComparison.OrdinalIgnoreCase));
        return member.Key != null ? member.Value : fallback;
    }

    internal static bool Has(object value, string name) =>
        V.Members(value).Any(member => member.Key.Equals(name, StringComparison.OrdinalIgnoreCase));

    internal static string Text(object value)
    {
        if (value is bool boolean)
        {
            return boolean ? "True" : "False";
        }

        return V.Text(value);
    }

    internal static string S(object value, string name, string fallback = "") => Text(Get(value, name, fallback));

    internal static Dictionary<string, object> D(params object[] pairs)
    {
        var result = new Dictionary<string, object>(StringComparer.Ordinal);
        for (int index = 0; index < pairs.Length; index += 2)
        {
            result.Add((string)pairs[index], pairs[index + 1]);
        }

        return result;
    }

    internal static Signal Fail(Signal op, string message) => op.LogMessage("Critical", message);
    internal static Signal Warn(Signal op, string message) => op.LogMessage("Warning", message);

    internal static Signal Send(MappedTransportInvocation callback, string adapter, string activity, Signal conduction, object plan, Signal item)
        => callback?.Invoke(adapter, activity, conduction, plan, item) ?? throw new InvalidOperationException("Mapped invocation is unavailable.");

    internal static bool Merge(Signal op, Signal result)
    {
        if (result == null)
        {
            throw new InvalidOperationException("Callback returned no Signal.");
        }

        op.MergeSignal(result);
        return result.Failure();
    }

    internal static object Read(object value, string path, object fallback = null) => Paths.Read(value, path, fallback);
    internal static object[] Items(object value) => V.Items(value);

    internal static void Append(List<object> values, object value)
    {
        if (value is Array array)
        {
            foreach (var item in array)
            {
                values.Add(item);
            }
        }
        else
        {
            values.Add(value);
        }
    }

    internal static object Clone(object value) => V.Clone(value);
    internal static object Plan(object config) => D("Config", config);
    internal static string Json(object value) => V.Json(value, true);
    internal static int Int(object value) => Convert.ToInt32(value, CultureInfo.InvariantCulture);

    internal static void Attach(Signal signal, object jacket)
    {
        var child = SignalGraph.Signal.Start(signal.Name + ".Jacket");
        child.SetResult(jacket);
        signal.SetJacket(child);
    }
}
