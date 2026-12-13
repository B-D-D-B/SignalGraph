using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace SignalGraph
{
    public enum DuplicatePolicy
    {
        Overwrite,
        Skip,
        Error,
        Append,
    }

    public enum ForkCollisionAction
    {
        PreserveTarget,
        OverwriteTarget,
        Error,
    }

    public sealed class InjectionContext
    {
        public object SourceItem { get; set; }
        public object TargetSignal { get; set; }
        public string FullTargetPath { get; set; }
        public Graph GraphPointer { get; set; }
    }

    public static class GraphUtilities
    {
        public static Dictionary<string, object> ConvertToDictionary(
            IEnumerable inputObject,
            string keyProperty = "Name",
            string valueProperty = null,
            Func<object, object> valueSelector = null,
            bool caseSensitive = false,
            DuplicatePolicy onDuplicate = DuplicatePolicy.Overwrite
        )
        {
            if (inputObject == null)
                throw new ArgumentNullException(nameof(inputObject));
            if (!Enum.IsDefined(typeof(DuplicatePolicy), onDuplicate))
                throw new ArgumentOutOfRangeException(nameof(onDuplicate));
            var dictionary = new Dictionary<string, object>(
                caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase
            );
            foreach (var row in inputObject)
            {
                if (!PathMembers.TryGet(source: row, key: keyProperty, value: out var rawKey))
                    throw new ArgumentException("Missing key property: " + keyProperty);
                string key = Convert.ToString(rawKey);
                if (string.IsNullOrWhiteSpace(key))
                    continue;
                var value =
                    valueSelector != null ? valueSelector(row)
                    : valueProperty != null
                        ? (PathMembers.TryGet(source: row, key: valueProperty, value: out var property) ? property : null)
                    : row;
                if (!dictionary.ContainsKey(key))
                    dictionary.Add(key, value);
                else
                    switch (onDuplicate)
                    {
                        case DuplicatePolicy.Overwrite:
                            dictionary[key] = value;
                            break;
                        case DuplicatePolicy.Skip:
                            break;
                        case DuplicatePolicy.Error:
                            throw new ArgumentException("Duplicate key: " + key);
                        case DuplicatePolicy.Append:
                            if (
                                !(dictionary[key] is IList list)
                                || list.IsReadOnly
                                || list.IsFixedSize
                            )
                            {
                                var previous = dictionary[key];
                                list = previous is IList prior
                                    ? prior.Cast<object>().ToList()
                                    : new List<object> { previous };
                                dictionary[key] = list;
                            }
                            list.Add(value);
                            break;
                    }
            }
            return dictionary;
        }

        static object Property(object host, string key) =>
            PathMembers.TryGet(source: host, key: key, value: out var value) ? value : null;

        static string Text(object host, string key) => Convert.ToString(Property(host, key));

        static string Template(object host, string key, object value)
        {
            string template = Text(host, key);
            if (string.IsNullOrWhiteSpace(template))
                template = "{0}";
            if (!template.Contains("{0}"))
                throw new FormatException(key + " must contain {0}.");
            return string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                template,
                value
            );
        }

        static IEnumerable<object> Items(object value) =>
            value is IEnumerable sequence && !(value is string) && !(value is IDictionary)
                ? sequence.Cast<object>()
            : value == null ? Enumerable.Empty<object>()
            : new[] { value };

        static Signal Required(object root, string path)
        {
            return SignalPath.Resolve(source: root, path: path, missingSeverity: SignalLevel.Critical);
        }

        static Signal BuildArray(
            object source,
            string idPath,
            string graphName,
            object reversePointer
        )
        {
            var op = Signal.Start("BuildArray", reversePointer);
            var graph = (Graph)Graph.Start("Graph:" + graphName, op).Result;
            foreach (var item in Items(source))
            {
                var resolved = Required(item, string.IsNullOrWhiteSpace(idPath) ? "Name" : idPath);
                op.MergeSignal(resolved);
                if (resolved.Failure()) return op;
                var id = Convert.ToString(resolved.Result);
                if (string.IsNullOrWhiteSpace(id))
                    return op.LogCritical("Missing identifier.");
                var jacket = Signal.Start("Node:" + id + ":Jacket", item);
                jacket.Result = item;
                var node = Signal.Start("Node:" + id, item);
                node.Jacket = jacket;
                op.MergeSignal(graph.RegisterSignal(id, node));
                if (op.Failure()) return op;
            }
            graph.Complete();
            op.Result = graph;
            return op;
        }

        static Signal Operation(string name, Func<object> action)
        {
            var op = Signal.Start(name);
            try
            {
                op.Result = action();
            }
            catch (Exception ex)
            {
                op.LogCritical(ex.Message, null, ex);
            }
            return op;
        }

        public static Signal ResolveGraphForJsonArray(
            Signal conductionSignal,
            object plan,
            Signal itemSignal,
            string sourcePath = "%.@",
            string graphName = null
        )
        {
            var op = Signal.Start("ResolveGraphForJsonArray", conductionSignal);
            try
            {
                var source = Required(itemSignal, sourcePath);
                op.MergeSignal(source);
                if (source.Failure()) return op;
                var resolvedName = SignalPath.Resolve(source: plan, path: "NamePath",
                    defaultValue: "Name", missingSeverity: SignalLevel.Information);
                op.MergeSignal(resolvedName);
                if (resolvedName.Failure()) return op;
                string namePath = Convert.ToString(resolvedName.Result);
                var built = BuildArray(
                    source.Result,
                    string.IsNullOrWhiteSpace(namePath) ? "Name" : namePath,
                    graphName,
                    op
                );
                op.MergeSignal(built);
                if (built.Failure()) return op;
                op.Result = built.Result;
            }
            catch (Exception ex)
            {
                op.LogCritical(ex.Message, null, ex);
            }
            return op;
        }

        public static Signal ResolvePathGraphForJsonArray(Signal conductionSignal)
        {
            var op = Signal.Start("ResolvePathGraphForJsonArray", conductionSignal);
            try
            {
                var plan = Required(conductionSignal, "%.%.%.@.Plan,%.@.Plan,%.%.@.Plan");
                op.MergeSignal(plan);
                if (plan.Failure()) return op;
                var sourceKey = Text(plan.Result, "SourcesWirePath");
                var source = Required(
                    conductionSignal,
                    Template(plan.Result, "SourcesWirePathTemplate", sourceKey)
                );
                op.MergeSignal(source);
                if (source.Failure()) return op;
                var built = BuildArray(
                    source.Result,
                    Text(plan.Result, "SourcesIdentifierWirePath"),
                    sourceKey,
                    op
                );
                op.MergeSignal(built);
                if (built.Failure()) return op;
                op.Result = built.Result;
            }
            catch (Exception ex)
            {
                op.LogCritical(ex.Message, null, ex);
            }
            return op;
        }

        public static Signal ResolveGraphPlanInjectionContext(
            object parentPlan,
            object plan,
            object[] allPlans,
            Signal signal,
            object parentItem,
            object dynamic
        )
        {
            var op = Signal.Start("ResolveGraphPlanInjectionContext", signal);
            try
            {
                var context = new InjectionContext();
                string sourcePath = Text(plan, "SourceWirePath");
                context.SourceItem = dynamic;
                if (!string.IsNullOrWhiteSpace(sourcePath))
                {
                    var source = Required(dynamic, Template(plan, "SourceWirePathTemplate", sourcePath));
                    op.MergeSignal(source);
                    if (source.Failure()) return op;
                    context.SourceItem = source.Result;
                }
                var targetPath = Text(plan, "TargetWirePath");
                var identifierPath = Text(plan, "TargetIdentifierWirePath");
                if (
                    !string.IsNullOrWhiteSpace(targetPath)
                    && !string.IsNullOrWhiteSpace(identifierPath)
                )
                {
                    var identifier = Required(dynamic, identifierPath);
                    op.MergeSignal(identifier);
                    if (identifier.Failure()) return op;
                    string id = Convert.ToString(identifier.Result);
                    if (string.IsNullOrWhiteSpace(id))
                        return op.LogCritical("Missing identifier.");
                    string parentPath = Text(parentPlan, "TargetWirePath");
                    string basePath =
                        (string.IsNullOrWhiteSpace(parentPath) ? "" : parentPath + ".")
                        + "*.#."
                        + PathSyntax.Quote(id);
                    var target = SignalPath.Resolve(source: parentItem, path: basePath + ",%." + basePath,
                        missingSeverity: SignalLevel.Critical);
                    op.MergeSignal(target);
                    if (target.Failure()) return op;
                    context.TargetSignal = target.Result;
                    context.FullTargetPath = basePath + "." + targetPath;
                    context.GraphPointer = (target.Result as Signal)?.Pointer as Graph;
                }
                op.Result = context;
            }
            catch (Exception ex) { op.LogCritical(ex.Message, null, ex); }
            return op;
        }

        public static Signal NewSignalPointerFork(
            Signal sourceSignal,
            string name,
            object reversePointer = null,
            Graph targetGraph = null,
            ForkCollisionAction collisionAction = ForkCollisionAction.PreserveTarget,
            string[] excludeKeys = null,
            bool copyJacket = false,
            bool copyResult = false
        )
        {
            return Operation("NewSignalPointerFork:" + name, () =>
            {
                if (sourceSignal == null || !(sourceSignal.Pointer is Graph source))
                    throw new ArgumentException("Source requires a Graph pointer.");
                if (string.IsNullOrWhiteSpace(name))
                    throw new ArgumentException("Name is required.");
                if (!Enum.IsDefined(typeof(ForkCollisionAction), collisionAction))
                    throw new ArgumentOutOfRangeException(nameof(collisionAction));
                var graph = targetGraph
                    ?? (Graph)Graph.Start("Graph:" + name, reversePointer).Result;
                var excluded = new HashSet<string>(
                    excludeKeys ?? new string[0],
                    StringComparer.OrdinalIgnoreCase
                );
                var keys = source
                    .GetKeys()
                    .Cast<string>()
                    .Where(k => !excluded.Contains(k))
                    .ToArray();
                if (collisionAction == ForkCollisionAction.Error && keys.Any(graph.Grid.Contains))
                    throw new InvalidOperationException("Target collision.");
                foreach (var key in keys)
                    if (
                        !graph.Grid.Contains(key)
                        || collisionAction == ForkCollisionAction.OverwriteTarget
                    )
                        graph.RegisterSignal(key, source.Grid[key]);
                var fork = Signal.Start(name, reversePointer);
                fork.Pointer = graph;
                if (copyJacket)
                    fork.Jacket = sourceSignal.Jacket;
                if (copyResult)
                    fork.Result = sourceSignal.Result;
                return fork;
            });
        }

        public static Signal ConvertJsonToSignalGraph(Signal signal)
        {
            return Operation("ConvertJsonToSignalGraph", () =>
            {
                if (signal == null)
                    throw new ArgumentNullException(nameof(signal));
                var payload = signal.Result ?? (signal.Jacket as Signal)?.Result;
                var active = new HashSet<object>(ReferenceComparer.Instance);
                Func<object, string, int, Signal> build = null;
                build = (value, name, depth) =>
                {
                    if (depth > 64)
                        throw new InvalidOperationException("Maximum payload depth exceeded.");
                    var node = Signal.Start(name, signal);
                    node.Result = value;
                    if (value == null || value is string || value.GetType().IsValueType)
                        return node;
                    if (!active.Add(value))
                        throw new InvalidOperationException("Cyclic payload.");
                    var graph = (Graph)Graph.Start(name, node).Result;
                    node.Pointer = graph;
                    if (value is IDictionary dictionary)
                        foreach (DictionaryEntry pair in dictionary)
                            graph.RegisterSignal(
                                Convert.ToString(pair.Key),
                                build(pair.Value, Convert.ToString(pair.Key), depth + 1)
                            );
                    else if (value is IEnumerable sequence)
                    {
                        int index = 0;
                        foreach (var item in sequence)
                        {
                            string key = "[" + index++ + "]";
                            graph.RegisterSignal(key, build(item, key, depth + 1));
                        }
                    }
                    else
                        foreach (
                            var property in value
                                .GetType()
                                .GetProperties()
                                .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
                        )
                            graph.RegisterSignal(
                                property.Name,
                                build(property.GetValue(value), property.Name, depth + 1)
                            );
                    active.Remove(value);
                    return node;
                };
                return build(payload, "Root", 0);
            });
        }
    }
}
