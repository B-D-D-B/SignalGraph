using System;
using System.Collections.Specialized;
using System.Linq;

namespace SignalGraph
{
    public sealed class SignalGrid : OrderedDictionary
    {
        public SignalGrid()
            : base(StringComparer.OrdinalIgnoreCase) { }

        public Signal this[string key]
        {
            get => (Signal)base[key];
            set
            {
                if (value == null)
                    throw new ArgumentNullException(nameof(value));
                var actual = Keys.Cast<object>()
                    .FirstOrDefault(k =>
                        string.Equals(Convert.ToString(k), key, StringComparison.OrdinalIgnoreCase)
                    );
                base[actual ?? key] = value;
            }
        }
    }

    public class Graph
    {
        public object ReversePointer { get; set; }
        public Signal Signal { get; set; } = Signal.Start("Graph");
        public SignalGrid Grid { get; } = new SignalGrid();

        public static Signal Start(
            string name = "Graph",
            object reversePointer = null,
            bool setPointer = false
        )
        {
            var graph = new Graph
            {
                ReversePointer = reversePointer,
                Signal = Signal.Start(name, reversePointer),
            };
            if (setPointer)
                graph.Signal.Pointer = graph;
            return Signal.Wrap(graph);
        }

        public Signal Complete()
        {
            var op = Signal.Start("Graph.Finalize", Signal);
            op.LogInformation("Graph completed: " + Grid.Count);
            Signal.MergeSignal(op);
            return op;
        }

        public Signal RegisterSignal(string key, Signal signal)
        {
            var op = Signal.Start("RegisterSignal:" + key, Signal);
            if (string.IsNullOrWhiteSpace(key) || signal == null)
            {
                op.LogCritical("A key and Signal are required.");
                return op;
            }
            if (Grid.Contains(key))
                op.LogWarning("Overwriting existing signal: " + key);
            Grid[key] = signal;
            Signal.MergeSignal(op);
            return op;
        }

        public Signal UnRegisterSignal(string key)
        {
            var op = Signal.Start("UnRegisterSignal:" + key, Signal);
            if (Grid.Contains(key))
                Grid.Remove(key);
            else
                op.LogWarning("Missing signal: " + key);
            Signal.MergeSignal(op);
            return op;
        }

        public Signal RegisterResultAsSignal(string key, object result)
        {
            var signal = Signal.Start(key, Signal);
            signal.Result = result;
            return RegisterSignal(key, signal);
        }

        public object[] GetKeys() => Grid.Keys.Cast<object>().ToArray();

        public Signal Resolve(string key)
        {
            var op = Signal.Start("Graph.Resolve:" + key, Signal);
            if (Grid.Contains(key))
                op.Result = Grid[key].Result;
            else
                op.LogWarning("Missing signal: " + key);
            return op;
        }

        public Graph CreateGraphForSignal(Signal signal) => ResolveGraph(signal);

        public static Graph ResolveGraph(Signal signal)
        {
            var graph = (Graph)Start(signal.Name, signal, true).Result;
            signal.Pointer = graph;
            return graph;
        }

        public string ToJson(bool ignoreInternalObjects = false) => GraphJson.Write(this);

        public static Signal FromJson(string json, bool ignoreInternalObjects = false)
        {
            var op = Signal.Start("Graph.FromJson");
            try
            {
                var value = GraphJson.Read(json);
                if (!(value is Graph))
                    throw new Newtonsoft.Json.JsonSerializationException("Root must be a Graph.");
                op.Result = value;
            }
            catch (Exception ex)
            {
                op.LogCritical("Invalid graph JSON.", null, ex);
            }
            return op;
        }
    }
}
