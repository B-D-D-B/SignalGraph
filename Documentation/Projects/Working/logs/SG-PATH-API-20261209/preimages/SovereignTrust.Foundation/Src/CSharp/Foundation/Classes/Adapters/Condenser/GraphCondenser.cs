using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using ValueData = SignalGraph.ValueData;

namespace SovereignTrust.Foundation.Classes.Adapters.Condenser;

// This source-only owner intentionally does not expose IAdapterInvoker activities.
public sealed class GraphCondenser
{
    public Conductor Conductor { get; }
    public Signal Signal { get; } = SignalGraph.Signal.Start("GraphCondenser");
    public GraphCondenser(Conductor conductor)
    {
        Conductor = conductor;
    }
    public Signal Invoke(string path, object plan)
    {
        var operationSignal = SignalGraph.Signal.Start("GraphLauncher.Invoke", Signal);
        // Native Conductor's canonical Signal carries its source Jacket.
        // The original resolves this path before attempting the unavailable Feed overload.
        var source = Paths.ResolvePathFromDictionary(Conductor.Signal, "%.FlatFormulaSource");
        // Source metadata permits a present final null and live PS properties.
        // Preserve that source status locally when canonical SG's typed read rejects it.
        if (source.Failure() && Paths.TryRead(Conductor.Signal, "%.FlatFormulaSource", out var rawSource))
        {
            source = SignalGraph.Signal.Start("Resolve-PathFromDictionary", Conductor.Signal);
            source.SetResult(rawSource);
        }
        operationSignal.MergeSignal(source);
        if (operationSignal.MergeSignalAndVerifyFailure(source))
        {
            return operationSignal.LogMessage("Critical", "Failed to resolve FlatFormulaSource.");
        }
        operationSignal.AddProperty("SourceBoundary", "Frozen GraphCondenser.ps1:77 GraphCondenser.Feed Signal.Start argument count4");
        return operationSignal.LogMessage("Critical", "KnownUnsupportedSource: the reached frozen GraphCondenser.Invoke Feed calls Signal.Start with four arguments, unavailable in its selected original SignalGraph. No working native Invoke parity is claimed.");
    }
    public Signal InvokeFromPlanPath(string path, object jacket) => FromPath(path, jacket);
    public Signal InvokeFromPlanPathOld(string path, object jacket)
        => SignalGraph.Signal.Start("GraphCondenser.InvokeFromPlanPath").LogMessage("Critical", "KnownUnsupportedSource: InvokeFromPlanPathOld also calls the unavailable frozen Signal.Start four-argument overload before path resolution; no working Old invocation parity is claimed.");
    Signal FromPath(string path, object jacket)
    {
        var operationSignal = SignalGraph.Signal.Start("GraphCondenser.InvokeFromPlanPath");
        try
        {
            var condenser = SignalGraph.Signal.Start("GridCondenser", jacket);
            condenser.SetJacket(jacket);
            var plans = Paths.ResolvePathFromDictionary(condenser, path);
            if (operationSignal.MergeSignalAndVerifyFailure(plans))
            {
                return operationSignal.LogMessage("Critical", "Failed to resolve GraphPlans from path: " + path);
            }
            // The source ignores this operation's receipt and then resolves the
            // actual graph-plan location; do not invent an earlier failure gate.
            Mutations.AddPathToDictionary(condenser, "%.%.%.@.GraphPlans", plans.Result);
            var result = RunPlans(condenser);
            if (result.HasResult())
            {
                operationSignal.SetResult(result.GetResult());
            }
            operationSignal.MergeSignal(result);
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", error.Message, null, error);
        }
        return operationSignal;
    }
    Signal Grid(Signal root, object plan, object item, string prefix, string kind)
    {
        var operationSignal = SignalGraph.Signal.Start("Invoke-" + kind + "Condenser:" + ValueData.String(plan, "Name"), root);
        var childSignal = SignalGraph.Signal.Start("GraphPlan:" + ValueData.String(plan, "Name"), root);
        childSignal.SetJacket(item);
        if (operationSignal.MergeSignalAndVerifyFailure(Mutations.AddPathToDictionary(childSignal, prefix + ".Plan", plan)))
        {
            return operationSignal;
        }
        var built = GraphUtilities.ResolvePathGraphForJsonArray(childSignal);
        if (operationSignal.MergeSignalAndVerifyFailure(built))
        {
            return operationSignal.LogMessage("Warning", "Failed to resolve graph for plan: " + ValueData.String(plan, "Name"));
        }
        var wrapped = SignalGraph.Signal.Start("Graph:" + ValueData.String(plan, "Name"), root);
        wrapped.SetPointer(built.Result);
        var target = ValueData.String(plan, "TargetWirePath");
        if (!string.IsNullOrEmpty(target) && operationSignal.MergeSignalAndVerifyFailure(Mutations.AddPathToDictionary(item, target, wrapped)))
        {
            return operationSignal;
        }
        operationSignal.SetResult(wrapped);
        return operationSignal;
    }
    Signal Dispatch(Signal root, object plan, object item, string prefix = "%.%.%.@", string overrideType = null, Action<string> unsupported = null)
    {
        var type = overrideType ?? ValueData.String(plan, "CondenserType");
        if (type.Equals("Grid", StringComparison.OrdinalIgnoreCase) || type.Equals("Token", StringComparison.OrdinalIgnoreCase))
        {
            return Grid(root, plan, item, prefix, type);
        }
        var operationSignal = SignalGraph.Signal.Start("Invoke-Graph" + type + "Condenser:" + ValueData.String(plan, "Name"), root);
        if (type.Equals("Hydration", StringComparison.OrdinalIgnoreCase))
        {
            if (ValueData.String(plan, "HydrationPlan", "^").Contains('^'))
            {
                const string message = "KnownUnsupportedSource: recursive ^ graph hydration has no proven terminating source contract and is not launched.";
                unsupported?.Invoke(message);
                return operationSignal.LogMessage("Critical", message);
            }
            // The active source helper deliberately does not merge or return its
            // delegated hydration result. Preserve that boundary, including failure.
            Conductor.InvokeFamily("Condenser", "Hydration", "Invoke", root, plan, item as Signal);
            return operationSignal;
        }
        if (type.Equals("Fab", StringComparison.OrdinalIgnoreCase))
        {
            var selected = Paths.ResolvePathFromDictionary(item, "%");
            var jacket = Conductor.MetadataConverter?.Invoke(selected.Result) ?? selected.Result as IDictionary;
            if (jacket == null)
            {
                return operationSignal.LogMessage("Critical", "Graph Fab requires a selected adapter jacket.");
            }
            var lazy = !ValueData.String(plan, "Config.AdapterLoading.Mode", "Lazy").Equals("Eager", StringComparison.OrdinalIgnoreCase);
            var registered = Conductor.Fab.Register(jacket, root, lazy, ValueData.Truth(Paths.Read(plan, "Config.AdapterLoading.RetryFailedResolution", false)));
            if (operationSignal.MergeSignalAndVerifyFailure(registered))
            {
                return operationSignal.LogMessage("Critical", "Failed to add adapter to appropriate Mapped Adapter.");
            }
            var target = ValueData.String(plan, "TargetWirePath");
            if (!string.IsNullOrEmpty(target))
            {
                operationSignal.MergeSignal(Mutations.AddPathToDictionary(item, target, registered.Result));
            }
            // Active source Fab helper has no public result assignment.
            return operationSignal;
        }
        if (type.Equals("Conduction", StringComparison.OrdinalIgnoreCase))
        {
            if (ValueData.String(plan, "HydrationPlan", "^").Contains('^'))
            {
                const string message = "KnownUnsupportedSource: recursive ^ graph conduction hydration is not launched.";
                unsupported?.Invoke(message);
                return operationSignal.LogMessage("Critical", message);
            }
            var jacket = Paths.ResolvePathFromDictionary(item, "%");
            Conductor.InvokeFamily("Condenser", "Hydration", "Invoke", root, plan, jacket.Result as Signal);
            var template = ValueData.String(plan, "SourcesWirePathTemplate", "{0}");
            if (string.IsNullOrWhiteSpace(template))
            {
                template = "{0}";
            }
            if (!template.Contains("{0}"))
            {
                return operationSignal.LogMessage("Critical", "SourcesWirePathTemplate must contain '{0}'.");
            }
            Paths.ResolvePathFromDictionary(item, string.Format(template, Paths.Read(plan, "SourcesWirePath")));
            var gridPlan = ValueData.Dictionary("SourcesWirePath", "ConductionPlan", "SourcesWirePathTemplate", "%.%.@.{0}", "SourcesIdentifierWirePath", "Name");
            Grid(root, gridPlan, item, "%.%.@", "Grid");
            // The frozen helper's eventual call is a three-argument invocation of
            // MappedConductionAdapter, whose source surface only declares five.
            const string unavailable = "KnownUnsupportedSource: Graph Conduction reaches an unavailable three-argument mapped Conduction invocation; no successful conduction dispatch is claimed.";
            unsupported?.Invoke(unavailable);
            return operationSignal.LogMessage("Critical", unavailable);
        }
        return operationSignal.LogMessage("Warning", "Unsupported CondenserType '" + ValueData.String(plan, "CondenserType") + "' for plan: " + ValueData.String(plan, "Name"));
    }
    static int CompareOrder(object a, object b)
    {
        var leftOrder = Paths.Read(a, "Order");
        var rightOrder = Paths.Read(b, "Order");
        if (leftOrder == null || rightOrder == null)
        {
            return leftOrder == rightOrder ? 0 : leftOrder == null ? -1 : 1;
        }
        if (leftOrder is IConvertible && rightOrder is IConvertible && leftOrder is not string && rightOrder is not string)
        {
            return Convert.ToDouble(leftOrder).CompareTo(Convert.ToDouble(rightOrder));
        }
        return StringComparer.CurrentCultureIgnoreCase.Compare(ValueData.Text(leftOrder), ValueData.Text(rightOrder));
    }
    static bool SameName(object a, object b) => a == null || b == null ? a == null && b == null : ValueData.Text(a).Equals(ValueData.Text(b), StringComparison.OrdinalIgnoreCase);
    Signal RunPlans(Signal root)
    {
        var operationSignal = SignalGraph.Signal.Start("Invoke-GraphCondenser", root);
        try
        {
            var selected = Paths.ResolvePathFromDictionary(root, "%.%.%.@.GraphPlans");
            if (operationSignal.MergeSignalAndVerifyFailure(selected))
            {
                return operationSignal.LogMessage("Critical", "No GraphPlans defined in Signal jacket.");
            }
            var plans = ValueData.Items(selected.Result);
            var visiting = new HashSet<object>(ReferenceEqualityComparer.Instance);
            var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
            bool HasCycle(object plan)
            {
                if (visited.Contains(plan))
                {
                    return false;
                }
                if (!visiting.Add(plan))
                {
                    return true;
                }
                foreach (var dependent in plans.Where(candidate => SameName(Paths.Read(candidate, "DependsOn"), Paths.Read(plan, "Name"))))
                {
                    if (HasCycle(dependent))
                    {
                        return true;
                    }
                }
                visiting.Remove(plan);
                visited.Add(plan);
                return false;
            }
            if (plans.Any(HasCycle))
            {
                return operationSignal.LogMessage("Critical", "KnownUnsupportedSource: cyclic GraphPlans recursion is not launched.");
            }
            void Unsupported(string message) => operationSignal.LogMessage("Critical", message);
            var active = new HashSet<object>(ReferenceEqualityComparer.Instance);
            Signal RunPlan(object plan, object item, object parent)
            {
                var result = SignalGraph.Signal.Start("GraphPlan:" + ValueData.String(plan, "Name"), root);
                if (!active.Add(plan))
                {
                    return result.LogMessage("Critical", "Unsupported cyclic GraphPlans dependency; source recursion is not launched.");
                }
                try
                {
                    var dependents = plans.Where(candidate => SameName(Paths.Read(candidate, "DependsOn"), Paths.Read(plan, "Name")))
                        .OrderBy(candidate => candidate, Comparer<object>.Create(CompareOrder)).ToArray();
                    if (ValueData.Truth(Paths.Read(plan, "ForEachIn")))
                    {
                        var template = ValueData.String(plan, "ForEachInTemplate", "{0}");
                        if (string.IsNullOrWhiteSpace(template))
                        {
                            template = "{0}";
                        }
                        if (!template.Contains("{0}"))
                        {
                            return result.LogMessage("Critical", "ForEachInTemplate must contain '{0}'. Template: '" + template + "'");
                        }
                        var selectedItemsSignal = Paths.ResolvePathFromDictionary(item, string.Format(template, Paths.Read(plan, "ForEachIn")));
                        if (result.MergeSignalAndVerifyFailure(selectedItemsSignal))
                        {
                            return result;
                        }
                        var iterationValues = selectedItemsSignal.Result is OrderedDictionary dictionary ? dictionary.Values.Cast<object>().ToArray() : ValueData.Items(selectedItemsSignal.Result);
                        foreach (var value in iterationValues)
                        {
                            if (operationSignal.Failure())
                            {
                                break;
                            }
                            var context = GraphUtilities.ResolveGraphPlanInjectionContext(parent, plan, plans, root, item, value);
                            if (result.MergeSignalAndVerifyFailure(context))
                            {
                                continue;
                            }
                            var childSignal = value as Signal ?? SignalGraph.Signal.Start("Item:" + ValueData.String(value, "Name") + ":Wrapper", item);
                            if (value is not SignalGraph.Signal)
                            {
                                childSignal.SetResult(value);
                            }
                            if (ValueData.Truth(Paths.Read(plan, "HydrationPlan")) && result.MergeSignalAndVerifyFailure(Dispatch(root, plan, childSignal, "%.@", "Hydration", Unsupported)))
                            {
                                continue;
                            }
                            var dispatchResult = Dispatch(root, plan, childSignal, "%.@", unsupported: Unsupported);
                            if (result.MergeSignalAndVerifyFailure(dispatchResult))
                            {
                                continue;
                            }
                            if (dispatchResult.HasResult() && context.Result is InjectionContext injection && !string.IsNullOrEmpty(injection.FullTargetPath))
                            {
                                if (result.MergeSignalAndVerifyFailure(Mutations.AddPathToDictionary(item, injection.FullTargetPath, dispatchResult.Result)))
                                {
                                    continue;
                                }
                            }
                            foreach (var dependent in dependents)
                            {
                                if (Paths.Read(dependent, "Condenser") != null)
                                {
                                    continue;
                                }
                                result.MergeSignal(RunPlan(dependent, childSignal, plan));
                            }
                        }
                    }
                    else
                    {
                        if (ValueData.Truth(Paths.Read(plan, "HydrationPlan")) && result.MergeSignalAndVerifyFailure(Dispatch(root, plan, item, overrideType: "Hydration", unsupported: Unsupported)))
                        {
                            return result;
                        }
                        var dispatchResult = Dispatch(root, plan, item, unsupported: Unsupported);
                        if (operationSignal.Failure())
                        {
                            return result;
                        }
                        foreach (var dependent in dependents)
                        {
                            RunPlan(dependent, item, plan);
                        }
                        result.SetResult(dispatchResult.Pointer);
                    }
                }
                finally
                {
                    active.Remove(plan);
                }
                return result;
            }
            // Root order is source enumeration order. Only dependent sets sort.
            foreach (var plan in plans)
            {
                if (!ValueData.Truth(Paths.Read(plan, "DependsOn")))
                {
                    RunPlan(plan, root.Jacket, null);
                    if (operationSignal.Failure())
                    {
                        break;
                    }
                }
            }
            var final = Paths.ResolvePathFromDictionary(root, "%");
            operationSignal.SetResult(final.Result);
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", error.Message, null, error);
        }
        return operationSignal;
    }
}
