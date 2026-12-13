using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Wrappers.Adapters;
using SovereignTrust.Foundation.Utilities.Adapters.Token;
using ValueData = SignalGraph.ValueData;

namespace SovereignTrust.Foundation.Classes.Adapters.Condenser;
public sealed partial class PlanCondenser : IAdapterInvoker
{
    public Conductor Conductor { get; }
    public Signal Signal { get; } = SignalGraph.Signal.Start("PlanCondenser.Control");
    public PlanCondenser(Conductor conductor)
    {
        Conductor = conductor;
    }

    object Hook(string action, Signal operationSignal, Signal conduction, object plan, Signal item, object state = null, object value = null)
        => Conductor.Lifecycle(action, ValueData.Dictionary("Op", operationSignal, "Conduction", conduction, "Plan", plan, "Item", item, "State", state, "Value", value));
    static bool Identifier(object value) => value is string identifier && Regex.IsMatch(identifier.Trim(), @"^[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*$");
    public static bool IsIterationFilterScalar(object value) => value is string or bool or char or sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal;
    public static object ResolveIterationEquals(object definition)
    {
        var members = ValueData.Members(definition).ToArray();
        if (members.Length != 3
            || !Paths.TryMember(definition, "Path", out var path)
            || !Paths.TryMember(definition, "Operator", out var operatorValue)
            || !Paths.TryMember(definition, "Value", out var value)
            || !Identifier(path)
            || operatorValue is not string operation
            || !operation.Trim().Equals("Equals", StringComparison.OrdinalIgnoreCase)
            || !IsIterationFilterScalar(value))
        {
            throw new ArgumentException("Equals filter requires exactly Path, Operator=Equals and nonnull scalar Value.");
        }
        return ValueData.Dictionary("Path", ValueData.Text(path).Trim(), "Operator", "Equals", "Value", value);
    }
    Signal ResolveIterationFilterPath(Signal parent, object item, string path, object fallback)
    {
        var operationSignal = SignalGraph.Signal.Start("PlanCondenser.ResolveIterationFilterPath", parent);
        if (item != null)
        {
            foreach (var candidate in Paths.Split(path, ','))
            {
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }
                var pathAndTail = Paths.Split(candidate, '^');
                if (pathAndTail.Count > 2)
                {
                    var invalidPath = Paths.ResolvePathFromDictionary(item, candidate, "Information", Array.Empty<string>());
                    operationSignal.MergeSignal(invalidPath);
                    operationSignal.LogMessage("Critical", "Iteration filter path resolution failed.");
                    continue;
                }
                object scope = item;
                var found = true;
                foreach (var segment in Paths.Split(pathAndTail[0], '.'))
                {
                    bool quoted = segment.Length >= 2 &&
                        (segment[0] == (char)39 || segment[0] == (char)34) && segment[^1] == segment[0];
                    if (!quoted && segment.Contains('['))
                    {
                        var parsedFilter = Paths.InvokeParseFilterSegment(segment);
                        if (parsedFilter.IsFilter && scope != null && !Paths.TryMember(scope, parsedFilter.ArrayKey, out _))
                        {
                            operationSignal.LogMessage("Critical", "Iteration filter array key was not found: " + parsedFilter.ArrayKey);
                            found = false;
                            break;
                        }
                    }
                    var resolvedSegment = Paths.ResolvePathFromDictionary(scope, segment, "Information", Array.Empty<string>());
                    operationSignal.MergeSignal(resolvedSegment);
                    if (resolvedSegment.Failure() || resolvedSegment.Entries.Any(entry => entry.Exception != null))
                    {
                        operationSignal.LogMessage("Critical", "Iteration filter path resolution failed.");
                        found = false;
                        break;
                    }
                    object next;
                    if (resolvedSegment.HasResult() && resolvedSegment.Result != null)
                    {
                        scope = resolvedSegment.Result;
                    }
                    else if (Paths.TryRead(scope, segment, out next) && next != null)
                    {
                        scope = next;
                    }
                    else
                    {
                        found = false;
                        break;
                    }
                }
                if (!found)
                {
                    continue;
                }
                if (pathAndTail.Count > 1)
                {
                    var resolvedTail = Paths.ResolvePathFromDictionary(item, candidate, "Information", Array.Empty<string>());
                    operationSignal.MergeSignal(resolvedTail);
                    if (resolvedTail.Failure() || resolvedTail.Entries.Any(entry => entry.Exception != null))
                    {
                        operationSignal.LogMessage("Critical", "Iteration filter path resolution failed.");
                        continue;
                    }
                    if (!resolvedTail.HasResult() || resolvedTail.Result == null)
                    {
                        continue;
                    }
                    scope = resolvedTail.Result;
                }
                operationSignal.SetResult(scope);
                return operationSignal;
            }
        }
        operationSignal.SetResult(fallback);
        return operationSignal;
    }

    public Signal TestIterationFilter(Signal parent, object item, object[] criteria, string mode)
    {
        var operationSignal = SignalGraph.Signal.Start("PlanCondenser.TestIterationFilter", parent);
        bool matched = mode.Equals("And", StringComparison.OrdinalIgnoreCase);
        foreach (var criterion in criteria)
        {
            var resolved = ResolveIterationFilterPath(operationSignal, item, ValueData.String(criterion, "Path"), Paths.Read(criterion, "Default"));
            if (operationSignal.MergeSignalAndVerifyFailure(resolved))
            {
                return operationSignal;
            }
            var value = resolved.Result;
            bool truth;
            if (ValueData.String(criterion, "Operator") == "Equals")
            {
                if (value != null && !IsIterationFilterScalar(value))
                {
                    throw new ArgumentException("Equals filter candidate must be a native scalar.");
                }
                truth = value != null && ValueData.Truth(TokenFunctions.Equal(value, Paths.Read(criterion, "Value")));
            }
            else
            {
                truth = ValueData.Text(value ?? Paths.Read(criterion, "Default")).Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
            }
            matched = mode.Equals("And", StringComparison.OrdinalIgnoreCase) ? matched && truth : matched || truth;
        }
        operationSignal.SetResult(matched);
        return operationSignal;
    }

    public object[] SelectIterations(object plan, Signal parent)
    {
        var input = Paths.Required(plan, "Config.IterationArray");
        var values = input == null ? new object[] { null } : ValueData.Items(input);
        var filterOperator = Paths.Read(plan, "Config.FilterOperator", "And") ?? "And";
        if (filterOperator is not string filterMode
            || !(filterMode.Trim().Equals("And", StringComparison.OrdinalIgnoreCase) || filterMode.Trim().Equals("Or", StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("Plan.Config.FilterOperator must be And or Or.");
        }
        if (Paths.Read(plan, "Config.Filter") is object filter)
        {
            var criteria = ValueData.Items(filter).Select(ResolveIterationCriterion).ToArray();
            if (criteria.Length == 0)
            {
                throw new ArgumentException("Filter must be nonempty.");
            }
            values = values.Where(value =>
            {
                var filtered = TestIterationFilter(parent, value, criteria, filterMode.Trim());
                if (parent.MergeSignalAndVerifyFailure(filtered))
                {
                    throw new InvalidOperationException("Iteration filter path resolution failed.");
                }
                return ValueData.Truth(filtered.Result);
            }).ToArray();
        }
        var order = Paths.Read(plan, "Config.OrderBy");
        var direction = Paths.Read(plan, "Config.OrderDirection", "Desc") ?? "Desc";
        var limit = Paths.Read(plan, "Config.Limit");
        if (order != null && !Identifier(order))
        {
            throw new ArgumentException("OrderBy must be a dotted item-relative identifier path.");
        }
        if (direction != null && (direction is not string sortDirection
            || !(sortDirection.Trim().Equals("Asc", StringComparison.OrdinalIgnoreCase) || sortDirection.Trim().Equals("Desc", StringComparison.OrdinalIgnoreCase))))
        {
            throw new ArgumentException("OrderDirection must be ASC or DESC.");
        }
        if (limit != null && (limit is not int && limit is not long || Convert.ToInt64(limit) < 0))
        {
            throw new ArgumentException("Limit must be a nonnegative native Int32 or Int64.");
        }
        if (order != null)
        {
            values = OrderIterations(values, order, direction);
        }
        if (limit != null && Convert.ToInt64(limit) < values.Length)
        {
            values = values.Take((int)Convert.ToInt64(limit)).ToArray();
        }
        return values;
    }

    static object ResolveIterationCriterion(object definition)
    {
        if (definition is not string text)
        {
            return ResolveIterationEquals(definition);
        }
        var pathAndDefault = text.Split('|');
        if (pathAndDefault.Length != 2 || string.IsNullOrWhiteSpace(pathAndDefault[0]) || !bool.TryParse(pathAndDefault[1].Trim(), out var fallback))
        {
            throw new ArgumentException("Filter requires Path|boolean default.");
        }
        return ValueData.Dictionary("Path", pathAndDefault[0].Trim(), "Default", fallback);
    }

    static object[] OrderIterations(object[] values, object order, object direction)
    {
        string sharedCategory = null;
        var rows = values.Select((value, index) =>
        {
            var key = Paths.Read(value, ValueData.Text(order).Trim());
            string category = null;
            if (key != null)
            {
                category = key switch
                {
                    string => "String",
                    bool => "Boolean",
                    sbyte or byte or short or ushort or int or uint or long or ulong or double or decimal => "Numeric",
                    _ => throw new ArgumentException("Ordering key must be String, Boolean or an integral/Decimal number.")
                };
                if (sharedCategory != null && category != sharedCategory)
                {
                    throw new ArgumentException("Ordering keys must share one category.");
                }
                sharedCategory = category;
            }
            return (Value: value, Key: key, Category: category, Position: index);
        }).ToArray();
        bool descending = ValueData.Text(direction).Trim().Equals("Desc", StringComparison.OrdinalIgnoreCase);
        Array.Sort(rows, (left, right) =>
        {
            // Nulls stay last in both directions; original positions break every tie.
            if (left.Key == null && right.Key == null)
            {
                return left.Position.CompareTo(right.Position);
            }
            if (left.Key == null)
            {
                return 1;
            }
            if (right.Key == null)
            {
                return -1;
            }
            int comparison = left.Category switch
            {
                "String" => StringComparer.OrdinalIgnoreCase.Compare(left.Key, right.Key),
                "Boolean" => ((bool)left.Key).CompareTo((bool)right.Key),
                _ => Convert.ToDouble(left.Key).CompareTo(Convert.ToDouble(right.Key))
            };
            if (descending)
            {
                comparison = -comparison;
            }
            return comparison == 0 ? left.Position.CompareTo(right.Position) : comparison;
        });
        return rows.Select(row => row.Value).ToArray();
    }

    public Signal ResolveInsertPhaseSteps(Signal parent, Signal conduction, object plan, Signal item)
    {
        var operationSignal = SignalGraph.Signal.Start("PlanCondenser.ResolveInsertPhaseSteps", parent);
        try
        {
            if (ValueData.Truth(Paths.Read(plan, "Config.PreventReclone")) && Convert.ToInt64(Paths.Read(plan, "Config.Iteration", 0)) > 1)
            {
                return operationSignal;
            }
            var sourceSteps = Paths.Required(item, ValueData.String(plan, "Path"));
            var selectedSteps = ValueData.Clone(sourceSteps);
            var request = SignalGraph.Signal.Start("PlanCondenser.ResolveInsertPhaseSteps", item);
            request.SetJacketResult(selectedSteps);
            request.SetPointer(item.Pointer);
            var hydrationPlan = ValueData.Dictionary("Path", "%.@", "HydrationPlan", "@", "HydrationStyle", "Standard", "Config", Paths.Read(plan, "Config"));
            var selectionState = Hook("SelectedPrepare", operationSignal, conduction, plan, item, value: selectedSteps);
            var hydrated = Conductor.InvokeFamily("Condenser", "Hydration", "Invoke", conduction, hydrationPlan, request);
            if (operationSignal.MergeSignalAndVerifyFailure(hydrated))
            {
                return operationSignal;
            }
            selectedSteps = hydrated.Result;
            Hook("SelectedComplete", operationSignal, conduction, plan, item, state: selectionState, value: ValueData.Dictionary("Steps", selectedSteps, "Source", sourceSteps));
            if (!ValueData.Truth(Paths.Read(plan, "Config.SkipRename")))
            {
                foreach (var step in ValueData.Items(selectedSteps))
                {
                    Paths.Write(step, "Name", ValueData.String(plan, "Name") + "_" + ValueData.String(step, "Name"));
                }
            }
            operationSignal.SetResult(selectedSteps);
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", error.Message, null, error);
        }
        return operationSignal;
    }

    public Signal InvokePhase(Signal conduction, object phase, Signal item, string[] returnKeys = null)
    {
        var operationSignal = SignalGraph.Signal.Start("Invoke-PlanPhase", item);
        object phaseState = null;
        try
        {
            int RepeatSetting(string name, int minimum)
            {
                var value = Paths.Read(phase, name, 0);
                if (value is not int && value is not long || Convert.ToInt64(value) < minimum || Convert.ToInt64(value) > int.MaxValue)
                    throw new ArgumentException(name + " requires a bounded native integer.");
                return Convert.ToInt32(value);
            }
            var repeatCount = RepeatSetting("RepeatCount", -1);
            var repeatDelay = RepeatSetting("RepeatDelayMS", 0);
            phaseState = Hook("PhaseBegin", operationSignal, conduction, phase, item);
            for (long iteration = 1; ; iteration++)
            {
                Conductor.ExecutionCancellation.ThrowIfCancellationRequested();
                Hook("PhaseIterationBegin", operationSignal, conduction, phase, item, state: phaseState, value: iteration);
                var phaseResult = Conductor.InvokeFamily("Condenser", "Memory", "Generate", conduction, phase, item);
                CopyProperties(phaseResult, operationSignal);
                if (operationSignal.MergeSignalAndVerifyFailure(phaseResult)) return operationSignal;
                Conductor.ExecutionCancellation.ThrowIfCancellationRequested();
                Hook("PhaseIterationEnd", operationSignal, conduction, phase, item, state: phaseState, value: iteration);
                if (repeatCount != -1 && iteration > repeatCount) break;
                if (repeatDelay > 0 && Conductor.ExecutionCancellation.WaitHandle.WaitOne(repeatDelay))
                    Conductor.ExecutionCancellation.ThrowIfCancellationRequested();
            }
            if (item.Pointer is not Graph graph)
            {
                throw new ArgumentException("Phase ItemSignal does not have a Graph pointer.");
            }
            var exports = (returnKeys ?? Array.Empty<string>()).Select(key =>
            {
                if (!graph.Grid.Contains(key))
                {
                    throw new ArgumentException("Requested phase return key '" + key + "' was not registered.");
                }
                var signal = graph.Grid[key];
                return ValueData.Dictionary("Key", key, "Name", signal.Name, "Meta", signal.Meta, "HasResult", signal.HasResult(), "Result", signal.Result);
            }).ToArray();
            operationSignal.SetResult(ValueData.Dictionary("Completed", true, "ExportedResults", exports));
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", "Phase execution failed: " + error.Message, null, error);
        }
        finally
        {
            Hook("PhaseEnd", operationSignal, conduction, phase, item, state: phaseState);
        }
        return operationSignal;
    }

    public static void CopyProperties(Signal from, Signal to)
    {
        foreach (var name in new[] { "IterationSummary", "IterationFailureContext", "FailureHandling", "CleanupComplete", "IterationFatal", "__STFailureContextJson", "ExecutionSummary" })
        {
            if (from.GetProperty(name) is object value)
            {
                // A later success must not erase an earlier typed execution failure.
                if (name == "ExecutionSummary"
                    && to.GetProperty(name) is SovereignTrust.Foundation.Utilities.Adapters.Condenser.Execution.ExecutionSummary previous
                    && previous.FinalDisposition is not ("Succeeded" or "Accepted")
                    && value is SovereignTrust.Foundation.Utilities.Adapters.Condenser.Execution.ExecutionSummary next
                    && next.FinalDisposition is "Succeeded" or "Accepted")
                {
                    continue;
                }
                to.AddProperty(name, value);
            }
        }
    }

    public Signal InvokeIteration(Signal conduction, Signal sourceItem, object plan, object value, int index, string name, object[] values)
    {
        var operationSignal = SignalGraph.Signal.Start("Invoke-PlanIteration:" + index, sourceItem);
        var iterationData = ValueData.Dictionary(
            "Index", index,
            "Name", name,
            "Values", values,
            "Iteration", value,
            "Attempted", false,
            "FailureKind", "Fatal",
            "CleanupComplete", true);
        object iterationState = null;
        Signal iterationResult = null;
        Signal iterationItem = sourceItem;
        try
        {
            iterationState = Hook("IterationBegin", operationSignal, conduction, plan, iterationItem, value: iterationData);
            iterationItem = Paths.Read(iterationState, "Item", iterationItem) as Signal ?? iterationItem;
            var iterationPlan = ClonePlan(plan);
            Hook("CloneOwnership", operationSignal, conduction, plan, iterationItem, value: iterationPlan);
            Hook("IterationContext", operationSignal, conduction, iterationPlan, iterationItem, state: iterationState);
            Paths.Write(iterationPlan, "Activity", Paths.Read(plan, "Config.Activity"));
            var iteration = SignalGraph.Signal.Start(name, iterationItem);
            iteration.SetResult(value);
            iteration.AddProperty("IterationIndex", index);
            iteration.AddProperty("IterationArray", values);
            if (iterationItem.Pointer is not Graph graph)
            {
                throw new ArgumentException("Iteration ItemSignal does not have a Graph pointer.");
            }
            if (operationSignal.MergeSignalAndVerifyFailure(graph.RegisterSignal(name, iteration)))
            {
                return operationSignal;
            }
            var adapterAddressParts = ValueData.String(plan, "Adapter").Split('.');
            if (adapterAddressParts.Length < 2 || string.IsNullOrWhiteSpace(adapterAddressParts[1]))
            {
                throw new ArgumentException("Iteration plan Adapter does not contain a condenser slot.");
            }
            Paths.Write(iterationData, "Attempted", true);
            Paths.Write(iterationData, "FailureKind", "Item");
            iterationResult = Conductor.InvokeFamily("Condenser", adapterAddressParts[1], ValueData.String(plan, "Config.Activity"), conduction, iterationPlan, iterationItem);
            if (iterationResult == null)
            {
                throw new ArgumentException("Iteration phase returned no canonical Signal.");
            }
            operationSignal.MergeSignal(iterationResult);
            CopyProperties(iterationResult, operationSignal);
            if (Equals(iterationResult.GetProperty("CleanupComplete"), false) || Equals(iterationResult.GetProperty("IterationFatal"), true))
            {
                Paths.Write(iterationData, "FailureKind", "Fatal");
            }
            Paths.Write(iterationData, "CleanupComplete", !Equals(iterationResult.GetProperty("CleanupComplete"), false));
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", "Iteration " + index + " failed: " + error.Message, null, error);
            Paths.Write(iterationData, "Error", error);
        }
        finally
        {
            Paths.Write(iterationData, "ResultSignal", iterationResult);
            if (!operationSignal.Failure())
            {
                Paths.Write(iterationData, "FailureKind", "None");
            }
            var outcome = Hook("IterationEnd", operationSignal, conduction, plan, iterationItem, state: iterationState, value: iterationData)
                ?? ValueData.Dictionary(
                    "Index", index,
                    "Attempted", Paths.Read(iterationData, "Attempted"),
                    "AttemptKnown", true,
                    "Completed", !operationSignal.Failure(),
                    "FailureKind", Paths.Read(iterationData, "FailureKind"),
                    "CleanupComplete", Paths.Read(iterationData, "CleanupComplete"),
                    "FailureContext", null);
            operationSignal.AddProperty("IterationOutcome", outcome);
            operationSignal.SetResult(outcome);
        }
        return operationSignal;
    }

    static object ClonePlan(object plan)
    {
        return MemoryCondenser.ClonePlan(plan);
    }

    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        if (activity is null)
        {
            activity = "";
        }
        if (new[] { "InvokePhaseAsync", "AwaitPhase", "AwaitAllPhases", "GetPhaseStatus", "StopPhase" }.Contains(activity, StringComparer.OrdinalIgnoreCase))
        {
            return InvokeAsync(activity, conduction, plan, item);
        }
        var operationSignal = SignalGraph.Signal.Start("PlanCondenser.Invoke", item);
        var iterationOutcomes = new List<object>();
        int selectedCount = 0;
        object planState = null;
        try
        {
            planState = Hook("PlanBegin", operationSignal, conduction, plan, item, value: activity);
            if (activity.Equals("IteratePhase", StringComparison.OrdinalIgnoreCase))
            {
                var selectedValues = SelectIterations(plan, operationSignal);
                selectedCount = selectedValues.Length;
                Hook("IterationSelected", operationSignal, conduction, plan, item, state: planState, value: selectedCount);
                if (selectedCount == 0)
                {
                    return operationSignal;
                }
                if ((Paths.Read(plan, "Config.Threading.Enabled", false) ?? false) is not bool)
                {
                    throw new ArgumentException("Plan.Config.Threading.Enabled must be a boolean.");
                }
                if (Paths.Read(plan, "Config.Threading.Enabled", false) is true)
                {
                    ParallelIterations(operationSignal, conduction, plan, item, planState, selectedValues, iterationOutcomes);
                    return operationSignal;
                }
                var failurePolicy = ValueData.String(planState, "Execution.Action", ValueData.String(plan, "Config.OnIterationFailure", "Stop"));
                for (int index = 0; index < selectedValues.Length; index++)
                {
                    var result = InvokeIteration(conduction, item, plan, selectedValues[index], index, ValueData.String(plan, "Config.IterationName", "Iteration"), selectedValues);
                    operationSignal.MergeSignal(result);
                    CopyProperties(result, operationSignal);
                    var outcome = result.GetProperty("IterationOutcome");
                    iterationOutcomes.Add(outcome);
                    if (ValueData.String(outcome, "FailureKind") == "Fatal"
                        || failurePolicy.Equals("Stop", StringComparison.OrdinalIgnoreCase) && !ValueData.Truth(Paths.Read(outcome, "Completed")))
                    {
                        return operationSignal;
                    }
                }
            }
            else if (activity.Equals("InvokePhase", StringComparison.OrdinalIgnoreCase)
                || activity.Equals("InsertPhaseSteps", StringComparison.OrdinalIgnoreCase)
                || activity.Equals("AddPhaseSteps", StringComparison.OrdinalIgnoreCase))
            {
                var resolved = ResolveInsertPhaseSteps(operationSignal, conduction, plan, item);
                if (operationSignal.MergeSignalAndVerifyFailure(resolved) || !resolved.HasResult())
                {
                    return operationSignal;
                }
                if (activity.Equals("InvokePhase", StringComparison.OrdinalIgnoreCase))
                {
                    var phase = ValueData.Dictionary("Name", ValueData.String(plan, "Name"), "Config", Paths.Read(plan, "Config"), "Steps", ValueData.Items(resolved.Result));
                    var sourcePath = ValueData.String(plan, "Path");
                    var sourcePhase = sourcePath.EndsWith(".Steps", StringComparison.Ordinal) && Paths.Split(sourcePath, ',').Count == 1
                        ? Paths.Read(item, sourcePath[..^6]) : null;
                    foreach (var name in new[] { "RepeatCount", "RepeatDelayMS" })
                    {
                        if (Paths.TryMember(plan, name, out var explicitValue)) Paths.Write(phase, name, explicitValue);
                        else if (sourcePhase != null && Paths.TryMember(sourcePhase, name, out var sourceValue)) Paths.Write(phase, name, sourceValue);
                    }
                    Hook("PhaseContext", resolved, conduction, phase, item);
                    var result = InvokePhase(conduction, phase, item);
                    CopyProperties(result, operationSignal);
                    operationSignal.MergeSignal(result);
                }
                else if (activity.Equals("AddPhaseSteps", StringComparison.OrdinalIgnoreCase))
                {
                    Paths.Write(plan, "Phase.Steps", resolved.Result);
                }
                else
                {
                    var steps = ValueData.Items(Paths.Read(plan, "Phase.Steps"));
                    int position = Array.FindIndex(steps, candidate => ValueData.String(candidate, "Name").Equals(ValueData.String(plan, "Name"), StringComparison.OrdinalIgnoreCase));
                    if (position < 0)
                    {
                        throw new ArgumentException("Could not find the current plan step inside Phase.Steps.");
                    }
                    Paths.Write(plan, "Phase.Steps", steps.Take(position + 1).Concat(ValueData.Items(resolved.Result)).Concat(steps.Skip(position + 1)).ToArray());
                }
            }
            else if (activity != "" && !activity.Equals("InvokePlan", StringComparison.OrdinalIgnoreCase))
            {
                operationSignal.LogMessage("Critical", "Unsupported Activity: " + activity);
            }
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", error.Message, null, error);
        }
        finally
        {
            if (activity.Equals("IteratePhase", StringComparison.OrdinalIgnoreCase))
            {
                if (iterationOutcomes.Any(outcome => ValueData.String(outcome, "FailureKind") == "Fatal"))
                {
                    operationSignal.AddProperty("IterationFatal", true);
                }
                var attempted = iterationOutcomes.Count(outcome => ValueData.Truth(Paths.Read(outcome, "Attempted")));
                var succeeded = iterationOutcomes.Count(outcome => ValueData.Truth(Paths.Read(outcome, "Completed")));
                var unknown = iterationOutcomes.Count(outcome => !ValueData.Truth(Paths.Read(outcome, "AttemptKnown")));
                operationSignal.AddProperty("IterationSummary", ValueData.Dictionary(
                    "Selected", selectedCount,
                    "Attempted", attempted,
                    "Succeeded", succeeded,
                    "Failed", attempted - succeeded,
                    "Unstarted", selectedCount - attempted - unknown,
                    "Unknown", unknown,
                    "Outcomes", iterationOutcomes.ToArray(),
                    "OverallFailed", operationSignal.Failure(),
                    "InfrastructureFailed", Equals(operationSignal.GetProperty("IterationFatal"), true)));
            }
            Hook("PlanEnd", operationSignal, conduction, plan, item, state: planState);
        }
        return operationSignal;
    }
}
