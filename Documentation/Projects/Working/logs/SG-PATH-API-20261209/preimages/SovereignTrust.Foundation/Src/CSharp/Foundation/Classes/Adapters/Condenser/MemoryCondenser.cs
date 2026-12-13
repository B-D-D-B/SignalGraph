using System;
using System.Linq;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Wrappers.Adapters;
using ValueData = SignalGraph.ValueData;

namespace SovereignTrust.Foundation.Classes.Adapters.Condenser;
public sealed class MemoryCondenser : IAdapterInvoker
{
    public Conductor Conductor { get; }
    public Signal Signal { get; } = SignalGraph.Signal.Start("MemoryCondenser.Control");
    public MemoryCondenser(Conductor conductor)
    {
        Conductor = conductor;
    }

    object Hook(string action, Signal operationSignal, Signal conduction, object plan, Signal item, object state = null, object value = null)
        => Conductor.Lifecycle(action, ValueData.Dictionary("Op", operationSignal, "Conduction", conduction, "Plan", plan, "Item", item, "State", state, "Value", value));

    public static bool TestAllTrue(object value, string mode)
    {
        var values = ValueData.Items(value);
        if (values.Length == 0)
        {
            return false;
        }
        if (string.IsNullOrWhiteSpace(mode) || !(mode.Trim().Equals("And", StringComparison.OrdinalIgnoreCase) || mode.Trim().Equals("Or", StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("Unsupported enabled operator: " + mode);
        }
        bool IsTextualTrue(object candidate) => ValueData.Text(candidate).Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
        return mode.Trim().Equals("And", StringComparison.OrdinalIgnoreCase) ? values.All(IsTextualTrue) : values.Any(IsTextualTrue);
    }
    public object GetNextStep(object current, object phase, Signal item, Signal conduction)
    {
        var steps = ValueData.Items(Paths.Read(phase, "Steps"));
        object next = current == null ? steps.FirstOrDefault() : null;
        if (next == null && current != null && Paths.Read(current, "Adapter") == null && ValueData.String(current, "Activity").Equals("Goto", StringComparison.OrdinalIgnoreCase)
            && TestAllTrue(Paths.Read(current, "IsEnabled", true), "And"))
        {
            var target = ValueData.String(current, "Path");
            int index = Array.FindIndex(steps, candidate => ValueData.String(candidate, "Name").Equals(target, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                index = Array.FindIndex(steps, candidate => ValueData.String(candidate, "Name").EndsWith(target, StringComparison.OrdinalIgnoreCase));
            }
            if (index >= 0)
            {
                index += Convert.ToInt32(Paths.Read(current, "Config.SkipSteps", 0));
                if (index >= 0 && index < steps.Length)
                {
                    next = steps[index];
                }
            }
        }
        if (next == null && current != null)
        {
            int index = Array.FindIndex(steps, candidate => ValueData.String(candidate, "Name").Equals(ValueData.String(current, "Name"), StringComparison.OrdinalIgnoreCase));
            if (index >= 0 && index + 1 < steps.Length)
            {
                next = steps[index + 1];
            }
        }
        if (next == null)
        {
            return null;
        }
        if (ValueData.Truth(Paths.Read(next, "Config.PreventReclone")))
        {
            Paths.Write(next, "Config.Iteration", Convert.ToInt64(Paths.Read(next, "Config.Iteration", 0)) + 1);
        }
        var clone = ClonePlan(next);
        Hook("CloneOwnership", null, conduction, next, item, value: clone);
        return clone;
    }
    public Signal RegisterSignal(Signal item, string key, Signal result)
    {
        if (!string.IsNullOrEmpty(key))
        {
            ((Graph)item.Pointer).RegisterSignal(key, result);
        }
        return item;
    }
    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operationSignal = SignalGraph.Signal.Start("MemoryCondenser.Invoke", item);
        if (!string.Equals(activity, "Generate", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(activity, "Persist", StringComparison.OrdinalIgnoreCase))
            {
                operationSignal.LogMessage("Critical", "Unsupported MemoryCondenser activity: '" + activity + "'.");
            }
            else if (ValueData.Truth(Paths.Read(plan, "ReturnItemSignal")))
            {
                operationSignal.SetResult(item);
            }
            return operationSignal;
        }
        object state = null;
        object step = null;
        try
        {
            if (!item.HasPointer())
            {
                item.CreateGraph();
            }
            state = Hook("MemoryBegin", operationSignal, conduction, plan, item);
            step = GetNextStep(null, plan, item, conduction);
            while (step != null)
            {
                var executedStep = step;
                Signal observedResult = null;
                var stepState = Hook("StepBegin", operationSignal, conduction, step, item);
                try
                {
                    var policyFailure = ExecutionCondenser.ValidateStepPolicy(step, item);
                    if (policyFailure != null)
                    {
                        observedResult = policyFailure;
                        operationSignal.AddProperty("ExecutionSummary", policyFailure.GetProperty("ExecutionSummary"));
                        operationSignal.MergeSignal(policyFailure);
                        return operationSignal;
                    }
                    var hydrationConfig = Hook("StepPrepare", operationSignal, conduction, step, item, state: stepState) ?? Paths.Read(step, "Config");
                    if (Paths.Read(step, "DeferredHydrationPlan") is object deferredHydrationPlan)
                    {
                        var hydrationResult = InvokeDeferredHydration(operationSignal, conduction, step, item, deferredHydrationPlan, hydrationConfig);
                        if (operationSignal.MergeSignalAndVerifyFailure(hydrationResult))
                        {
                            return operationSignal;
                        }
                        Hook("CloneContext", operationSignal, conduction, step, item, value: hydrationResult.Result);
                        step = hydrationResult.Result;
                    }
                    Hook("StepPrepared", operationSignal, conduction, step, item, state: stepState, value: hydrationConfig);
                    bool enabled = TestAllTrue(Paths.Read(step, "IsEnabled", true), ValueData.String(step, "IsEnabledOperator", "And"));
                    Hook("Enabled", operationSignal, conduction, step, item, state: stepState, value: enabled);
                    if (!enabled)
                    {
                        step = GetNextStep(step, plan, item, conduction);
                        continue;
                    }
                    Paths.Write(step, "Phase", plan);
                    var key = ValueData.String(step, "Key");
                    var adapterAddress = ValueData.String(step, "Adapter");
                    Signal resultSignal;
                    if (!string.IsNullOrEmpty(adapterAddress))
                    {
                        resultSignal = InvokeStepAdapter(adapterAddress, conduction, step, item);
                        if (resultSignal.GetProperty("ExecutionSummary") is object executionSummary)
                        {
                            operationSignal.AddProperty("ExecutionSummary", executionSummary);
                            if (Equals(resultSignal.GetProperty("CleanupComplete"), false))
                            {
                                operationSignal.AddProperty("CleanupComplete", false);
                            }
                            if (Equals(resultSignal.GetProperty("IterationFatal"), true))
                            {
                                operationSignal.AddProperty("IterationFatal", true);
                            }
                        }
                        observedResult = resultSignal;
                        if (operationSignal.MergeSignalAndVerifyFailure(resultSignal))
                        {
                            return operationSignal;
                        }
                        RegisterSignal(item, key, resultSignal);
                    }
                    else
                    {
                        resultSignal = SignalGraph.Signal.Start("MemoryCondenser.EmptyStepResult");
                    }
                    if (!resultSignal.HasResult() && ValueData.Truth(Paths.Read(step, "ExitAfterAdapterNoResult")))
                    {
                        return operationSignal;
                    }
                    if (resultSignal.HasResult() && !ValueData.Truth(Paths.Read(step, "ExitAfterAdapter")))
                    {
                        foreach (var stage in new[] { "Format", "Path", "HydrationPlan", "ContentFormat" })
                        {
                            var setting = Paths.Read(step, stage);
                            if (setting == null || stage != "HydrationPlan" && !ValueData.Truth(setting))
                            {
                                continue;
                            }
                            resultSignal = InvokePostprocessStage(stage, setting, resultSignal, operationSignal, conduction, step, item);
                            if (operationSignal.MergeSignalAndVerifyFailure(resultSignal))
                            {
                                return operationSignal;
                            }
                            RegisterSignal(item, key, resultSignal);
                        }
                    }
                    var harvest = Hook("Harvest", operationSignal, conduction, step, item) as Signal;
                    if (harvest != null && operationSignal.MergeSignalAndVerifyFailure(harvest))
                    {
                        return operationSignal;
                    }
                    step = GetNextStep(step, plan, item, conduction);
                }
                catch (Exception error)
                {
                    operationSignal.LogMessage("Critical", "Phase '" + ValueData.String(plan, "Name") + "' step failed: " + error.Message, null, error);
                    Hook("Failure", operationSignal, conduction, step, item, value: error);
                    return operationSignal;
                }
                finally
                {
                    // Observation uses the executed clone; StepEnd uses the current (possibly advanced) step.
                    ExecutionCondenser.ObserveStep(item, executedStep, observedResult, operationSignal);
                    Hook("StepEnd", operationSignal, conduction, step, item, state: stepState);
                }
            }
            if (ValueData.Truth(Paths.Read(plan, "ReturnItemSignal")))
            {
                operationSignal.SetResult(item);
            }
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", error.Message, null, error);
        }
        finally
        {
            Hook("MemoryEnd", operationSignal, conduction, plan, item, state: state, value: step);
        }
        return operationSignal;
    }

    Signal InvokeDeferredHydration(Signal operationSignal, Signal conduction, object step, Signal item, object deferredHydrationPlan, object hydrationConfig)
    {
        var request = SignalGraph.Signal.Start("MemoryCondenser.Invoke.DeferredHydrate", step);
        request.SetJacketResult(step);
        request.SetPointer(item.Pointer);
        var hydrationPlan = ValueData.Dictionary("Path", "%.@", "HydrationStyle", "Deferred", "HydrationPlan", deferredHydrationPlan, "Config", hydrationConfig);
        var suspension = Hook("HydrationSuspend", operationSignal, conduction, step, item, value: hydrationPlan);
        try
        {
            return Conductor.InvokeFamily("Condenser", "Hydration", "Invoke", conduction, hydrationPlan, request);
        }
        finally
        {
            Hook("HydrationRestore", operationSignal, conduction, step, item, state: suspension);
        }
    }

    Signal InvokeStepAdapter(string adapterAddress, Signal conduction, object step, Signal item)
    {
        var addressParts = adapterAddress.Split('.', 2);
        if (addressParts.Length < 2)
        {
            throw new ArgumentException("Invalid adapter address: " + adapterAddress);
        }
        var adapterFamily = addressParts[0];
        var adapterSlot = addressParts[1];
        bool explicitExecution = adapterFamily.Equals("Condenser", StringComparison.OrdinalIgnoreCase)
            && adapterSlot.Equals("Execution", StringComparison.OrdinalIgnoreCase);
        if (!explicitExecution && ExecutionCondenser.TryExactMember(Paths.Read(step, "Config"), "Execution", out var executionPolicy))
        {
            return new ExecutionCondenser(Conductor).ExecutePrepared(step, executionPolicy, conduction, item);
        }
        return Conductor.InvokeFamily(adapterFamily, adapterSlot, ValueData.String(step, "Activity", "Invoke"), conduction, step, item);
    }

    Signal InvokePostprocessStage(string stage, object setting, Signal resultSignal, Signal operationSignal, Signal conduction, object step, Signal item)
    {
        var request = SignalGraph.Signal.Start("MemoryCondenser.Invoke." + stage, item);
        request.SetJacket(resultSignal);
        request.SetPointer(item.Pointer);
        var formatActivity = ValueData.Text(setting);
        string adapterSlot;
        string activity;
        object stagePlan;
        switch (stage)
        {
            case "Path":
                adapterSlot = ValueData.String(step, "Type", "Transform");
                activity = ValueData.String(step, "Mode", "Select");
                stagePlan = step;
                break;
            case "HydrationPlan":
                adapterSlot = "Hydration";
                activity = "Invoke";
                // Clone data while retaining the live Plan/Phase parents.
                stagePlan = ClonePlan(step);
                Hook("CloneOwnership", operationSignal, conduction, step, item, value: stagePlan);
                Paths.Write(stagePlan, "Path", "%.@");
                break;
            case "ContentFormat":
                adapterSlot = "Format";
                activity = formatActivity;
                stagePlan = ValueData.Dictionary("Format", setting);
                break;
            default: // Format
                adapterSlot = "Format";
                activity = formatActivity;
                stagePlan = step;
                break;
        }
        Hook("Postprocess", operationSignal, conduction, step, item, value: stage);
        var stageResult = Conductor.InvokeFamily("Condenser", adapterSlot, activity, conduction, stagePlan, request);
        if (stage == "Path" && !stageResult.HasResult())
        {
            stageResult.LogMessage("Critical", "Path Not Found: " + ValueData.Text(setting) + " in " + ValueData.String(step, "Container") + "/" + ValueData.String(step, "Resource"));
        }
        return stageResult;
    }

    public static object ClonePlan(object step)
    {
        // Exclude live parent links from the data passed to the deep clone.
        var dataMembers = Paths.NewDictionary();
        foreach (var member in ValueData.Members(step))
        {
            if (!member.Key.Equals("Phase", StringComparison.OrdinalIgnoreCase) && !member.Key.Equals("Plan", StringComparison.OrdinalIgnoreCase))
            {
                dataMembers[member.Key] = member.Value;
            }
        }
        var clone = ValueData.Clone(dataMembers);

        // Restore the original parent objects, preserving their live identity.
        foreach (var parentName in new[] { "Plan", "Phase" })
        {
            if (Paths.TryMember(step, parentName, out var liveParent) && liveParent != null)
            {
                Paths.Write(clone, parentName, liveParent);
            }
        }
        return clone;
    }
}
