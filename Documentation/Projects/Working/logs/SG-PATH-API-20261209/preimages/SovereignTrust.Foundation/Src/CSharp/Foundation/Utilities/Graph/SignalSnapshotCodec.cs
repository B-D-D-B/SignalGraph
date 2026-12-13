using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using SignalGraph;
using V = SignalGraph.ValueData;
using SGGraph = SignalGraph.Graph;

namespace SovereignTrust.Foundation.Utilities.Graph;

// Launch data protocol only. SG3 owns its separate graph-envelope serializer.
public static class SignalSnapshotCodec
{
    static readonly string[] FailureProperties = { "IterationFailureContext", "FailureHandling", "CleanupComplete", "IterationFatal", "ExecutionSummary" };

    static object Project(object value, HashSet<object> path, int depth)
    {
        if (value == null || value is string || value is ValueType)
        {
            return value;
        }
        if (value is Signal || value is SGGraph)
        {
            throw new ArgumentException("A live Signal/Graph is not launch data.");
        }
        if (depth > 100 || !path.Add(value))
        {
            throw new ArgumentException("Cyclic or excessive-depth launch data.");
        }
        try
        {
            if (value is IDictionary)
            {
                if (value is IDictionary dictionary && dictionary.Keys.Cast<object>().Any(key => key is not string))
                {
                    throw new ArgumentException("Launch object keys must be strings.");
                }
                return V.Dictionary(V.Members(value).SelectMany(pair => new[] { (object)pair.Key, Project(pair.Value, path, depth + 1) }).ToArray());
            }
            if (value is IEnumerable list)
            {
                return list.Cast<object>().Select(item => Project(item, path, depth + 1)).ToArray();
            }
            throw new ArgumentException("Unsupported launch data type: " + value.GetType().FullName);
        }
        finally
        {
            path.Remove(value);
        }
    }

    public static Signal Export(Signal item, Signal parent = null)
    {
        var operation = Signal.Start("Export-STSignalGraphSnapshot", parent);
        try
        {
            if (item?.Pointer is not SGGraph graph)
            {
                throw new ArgumentException("ItemSignal does not have a Graph pointer.");
            }
            var records = new List<object>();
            foreach (string key in graph.Grid.Keys)
            {
                var source = graph.Grid[key];
                records.Add(V.Dictionary("Key", key, "Name", source.Name, "Meta", source.Meta, "HasResult", source.HasResult(), "Result", source.HasResult() ? source.Result : null));
            }
            var snapshot = V.Dictionary("ItemName", item.Name, "ItemMeta", item.Meta, "ItemHasResult", item.HasResult(), "ItemResult", item.HasResult() ? item.Result : null, "Signals", records);
            string json = JsonConvert.SerializeObject(Project(snapshot, new HashSet<object>(ReferenceEqualityComparer.Instance), 0));
            V.Parse(json);
            operation.SetResult(json);
        }
        catch (Exception error)
        {
            operation.LogMessage("Critical", "Failed to export signal graph snapshot: " + error.Message, null, error);
        }
        return operation;
    }

    public static Signal Import(string json, Signal conduction, string name = "BackgroundPhaseItem")
    {
        var operation = Signal.Start("Import-STSignalGraphSnapshot", conduction);
        try
        {
            var snapshot = V.Parse(json);
            if (conduction?.Pointer is not SGGraph graph)
            {
                throw new ArgumentException("Worker ConductionSignal does not have a Graph pointer.");
            }
            var signals = Paths.Read(snapshot, "Signals");
            foreach (var record in signals == null ? new object[] { null } : V.Items(signals))
            {
                string key = V.String(record, "Key");
                if (graph.Grid.Contains(key))
                {
                    continue;
                }
                var imported = Signal.Start(V.String(record, "Name"), conduction);
                var meta = Paths.Read(record, "Meta");
                if (meta != null)
                {
                    imported.SetMeta(meta);
                }
                if (V.Truth(Paths.Read(record, "HasResult")))
                {
                    imported.SetResult(Paths.Read(record, "Result"));
                }
                operation.MergeSignal(graph.RegisterSignal(key, imported));
                if (operation.Failure())
                {
                    return operation;
                }
            }
            var item = Signal.Start(name, conduction);
            item.SetPointer(graph);
            var itemMeta = Paths.Read(snapshot, "ItemMeta");
            if (itemMeta != null)
            {
                item.SetMeta(itemMeta);
            }
            if (V.Truth(Paths.Read(snapshot, "ItemHasResult")))
            {
                item.SetResult(Paths.Read(snapshot, "ItemResult"));
            }
            operation.SetResult(item);
        }
        catch (Exception error)
        {
            operation.LogMessage("Critical", "Failed to import signal graph snapshot: " + error.Message, null, error);
        }
        return operation;
    }

    public static object ToSignalRecord(Signal signal, bool includeResult, Func<object, string> readContext = null)
    {
        if (signal == null)
        {
            return null;
        }
        var entries = signal.Entries.Select(entry =>
        {
            string context = readContext?.Invoke(entry);
            return V.Dictionary("Level", entry.Level.ToString(), "Message", entry.Message, "Tags", entry.Tags.ToArray(), "Exception", entry.Exception, "ContextJson", string.IsNullOrEmpty(context) ? null : context);
        }).ToArray();
        var record = V.Dictionary("Name", signal.Name, "Meta", signal.Meta, "Entries", entries, "HasResult", includeResult && signal.Result != null, "Result", includeResult ? signal.Result : null);
        foreach (string property in FailureProperties)
        {
            Paths.WriteMember(record, property, signal.GetProperty(property));
        }
        return record;
    }

    public static Signal FromSignalRecord(object record, Action<object, string> restoreContext = null)
    {
        if (record == null)
        {
            return null;
        }
        var signal = Signal.Start(V.String(record, "Name"));
        var meta = Paths.Read(record, "Meta");
        if (meta != null)
        {
            signal.SetMeta(meta);
        }
        var entries = Paths.Read(record, "Entries");
        foreach (var entry in entries == null ? new object[] { null } : V.Items(entries))
        {
            int entryCountBefore = signal.Entries.Count;
            var exception = Paths.Read(entry, "Exception");
            if (exception != null && exception is not Exception)
            {
                throw new ArgumentException("Signal-record Exception must retain its source Exception type.");
            }
            signal.LogMessage(V.String(entry, "Level"), V.String(entry, "Message"), V.Items(Paths.Read(entry, "Tags")).Select(V.Text).ToArray(), (Exception)exception);
            if (signal.Entries.Count > entryCountBefore && Paths.TryMember(entry, "ContextJson", out var context))
            {
                if (restoreContext == null && !string.IsNullOrEmpty(V.Text(context)))
                {
                    throw new InvalidOperationException("Verified failure-context restore primitive is required.");
                }
                restoreContext?.Invoke(signal.Entries.Last(), context == null ? null : V.Text(context));
            }
        }
        if (V.Truth(Paths.Read(record, "HasResult")))
        {
            signal.SetResult(Paths.Read(record, "Result"));
        }
        foreach (string property in FailureProperties)
        {
            if (Paths.TryMember(record, property, out var value) && value != null)
            {
                signal.AddProperty(property, value);
            }
        }
        return signal;
    }
}
