using System;
using System.Collections.Generic;
using SignalGraph;
using V = SignalGraph.ValueData;

public static class TransportCaseData
{
    public static Dictionary<string, object> D(params object[] values) { var d = new Dictionary<string, object>(StringComparer.Ordinal); for (int i = 0; i < values.Length; i += 2) d.Add((string)values[i], values[i + 1]); return d; }
    public static object Get(object value, string name) => Paths.Read(value, name);
    public static object[] Items(object value) => V.Items(value);
    public static object Plan(object config) => D("Config", config, "Visibilitytimeout", 10, "Path", "Body");
    public static object Discord => D("Addresses", "https://offline.invalid/discord", "Resource", "synthetic-public-token");
    public static object Queue => D("Addresses", "https://offline.invalid/queue", "Resource", "owned/messages");
    public static object Satellite => D("Addresses", "https://offline.invalid/telemetry", "PlanTokens", D("EmitEntries", "Entries", "EmitSignal", "Signal"));
    public static Signal Item(object value) { var item = Signal.Start("Owned.Item"); item.CreateGraph(); item.SetResult(value); item.SetJacketResult(value); return item; }
    public static void Good(Signal value) => Program.Need(value != null && !value.Failure(), "Native Signal must not fail");
    public static void Bad(Signal value) => Program.Need(value != null && value.Failure(), "Native Signal must fail");
}
