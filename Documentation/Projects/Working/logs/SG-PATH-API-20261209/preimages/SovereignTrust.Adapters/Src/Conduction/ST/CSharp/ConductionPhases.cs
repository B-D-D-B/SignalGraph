using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SignalGraph;
using static SovereignTrust.Adapters.Lifecycle.LifecycleValues;
using V = SignalGraph.ValueData;
namespace SovereignTrust.Adapters.Lifecycle;

public sealed partial class ConductionSTAdapter
{
    public Signal RunPhaseSet(Signal conduction, Signal item, object plan)
    {
        var operation = SignalGraph.Signal.Start("Invoke-ConductionPhaseSet " + S(plan, "Name"), conduction);
        var excludeFromTelemetry = V.Truth(Get(plan, "ExcludeFromTelemetry", false));
        Signal previous = null;
        foreach (var phaseSignal in Items(item.GetJacketResult()).Cast<Signal>())
        {
            var repeatCount = Convert.ToInt32(Paths.Read(phaseSignal, "%.@.RepeatCount", 0));
            var repeatDelayMilliseconds = Convert.ToInt32(Paths.Read(phaseSignal, "%.@.RepeatDelayMS", 0));
            int iteration = 0;
            while (true)
            {
                iteration++;
                var phase = ((Signal)phaseSignal.GetJacket()).GetResult();
                var signal = SignalGraph.Signal.Start("Invoke-ConductionPhase: '" + S(phase, "Name") + "' for plan: '" + S(plan, "Name") + "'. Run: " + iteration, conduction);
                signal.SetJacket(conduction);
                signal.SetControl(conduction.GetControl(true));
                if (!excludeFromTelemetry)
                {
                    signal.AddTag("ConductionPhase");
                    foreach (var pair in D("SignalType", "ConductionPhase", "ConductionId", conduction.Id, "OperationId", conduction.Id, "SuboperationId", signal.Id, "ConductionPhaseId", signal.Id, "PlanId", conduction.GetProperty("PlanId"), "PlanName", conduction.GetProperty("PlanName"), "PhaseId", Get(phase, "Id"), "PhaseName", Get(phase, "Name"), "State", "Started", "StartedAt", DateTime.UtcNow))
                    {
                        signal.AddProperty(pair.Key, pair.Value);
                    }
                    signal.MergeSignal(previous);
                    Telemetry(conduction, signal);
                }
                phaseSignal.SetResult(item);
                previous = RunPhase(signal, phaseSignal, plan);
                if (!excludeFromTelemetry)
                {
                    signal.MergeSignal(previous);
                    signal.ModifiedDate = DateTime.UtcNow;
                    signal.AddProperty("State", "Completed");
                    signal.AddProperty("EndedAt", DateTime.UtcNow);
                    Telemetry(conduction, signal);
                }
                if (operation.MergeSignalAndVerifyFailure(previous))
                {
                    return operation;
                }
                if (iteration > repeatCount && repeatCount != -1)
                {
                    break;
                }
                Thread.Sleep(repeatDelayMilliseconds);
            }
        }
        return operation;
    }
    public Signal RunPhase(Signal conduction, Signal item, object plan)
    {
        var operation = SignalGraph.Signal.Start("Invoke-ConductionPhase  " + S(plan, "Name"), conduction);
        var errors = new List<string>();
        object phase = null;
        bool success = true;
        try
        {
            var description = Read(plan, "Description", "Information");
            if (description.HasResult())
            {
                operation.LogMessage("Information", Text(description.GetResult()), new[] { "Verbose" });
            }
            if (conduction == null)
            {
                return operation.LogMessage("Critical", "Signal is null.");
            }
            if (item == null)
            {
                return operation.LogMessage("Critical", "ItemSignal is null.");
            }
            var resolved = Read(item, "%.@");
            if (operation.MergeSignalAndVerifyFailure(resolved))
            {
                return operation.LogMessage("Critical", "Failed to resolve Phase dictionary from ItemSignal.");
            }
            phase = resolved.GetResult();
            var target = SignalGraph.Signal.Start("Resolve-ConductionPlanRoute.Target", operation);
            if (item.HasResult())
            {
                target = (Signal)item.GetResult();
                if (target.HasResult())
                {
                    target = (Signal)target.GetResult();
                }
            }
            var generated = Condense("Memory", "Generate", (Signal)conduction.GetControl(true), phase, target);
            if (operation.MergeSignalAndVerifyFailure(generated))
            {
                Condense("Memory", "Generate", (Signal)conduction.GetControl(true), phase, target);
                return operation.LogMessage("Critical", "Memory.Generate failed while resolving ConductionPlan.");
            }
            var mappings = Read(phase, "Mappings", "Information");
            if (mappings.HasResult())
            {
                foreach (var step in Items(mappings.GetResult()).OrderBy(v => int.TryParse(Text(Get(v, "Order")), out int n) ? n : 999999).ThenBy(v => S(v, "Name").Trim(), StringComparer.CurrentCultureIgnoreCase))
                {
                    var child = SignalGraph.Signal.Start("Invoke-ConductionPhase:Step", conduction);
                    var name = S(step, "Name").Trim();
                    if (name == "")
                    {
                        name = "UnnamedStep";
                    }
                    var activity = S(step, "Activity").Trim();
                    if (activity == "")
                    {
                        child.LogMessage("Information", "Step '" + name + "' missing Activity.");
                    }
                    else
                    {
                        try
                        {
                            var action = S(step, "Action").Trim();
                            if (action != "" && !action.Equals("Invoke-MappedAdapter", StringComparison.OrdinalIgnoreCase))
                            {
                                throw new ArgumentException("A parameter cannot be found that matches parameter name 'FunctionName'.");
                            }
                            var result = mapped?.Invoke(S(step, "Adapter").Trim(), activity, conduction, step, item) ?? throw new InvalidOperationException("Mapped invocation unavailable.");
                            child.MergeSignal(result);
                            Mutations.AddPathToDictionary(step, "Status", result.Success() ? "Success" : "Failed");
                        }
                        catch (Exception error) { child.LogMessage("Critical", "Exception executing step '" + name + "': " + error.Message, null, error); Mutations.AddPathToDictionary(step, "Status", "Failed"); }
                    }
                    operation.MergeSignal(child);
                    if (!child.Success())
                    {
                        success = false;
                        errors.Add("Step failed: " + S(step, "Name"));
                    }
                }
            }
            var post = Read(phase, "PostMappings", "Information");
            if (operation.MergeSignalAndVerifyFailure(post))
            {
                return operation.LogMessage("Critical", "Memory.Generate failed while resolving PostMappings.");
            }
            if (post.HasResult())
            {
                var result = Condense("Memory", "Generate", (Signal)conduction.GetControl(true), D("Mappings", post.GetResult(), "ReturnItemSignal", true), target);
                if (operation.MergeSignalAndVerifyFailure(result))
                {
                    return operation.LogMessage("Critical", "Memory.Generate failed while resolving PostMappings.");
                }
            }
            Mutations.AddPathToDictionary(phase, "Status", success ? "Success" : "Failed");
            if (errors.Count > 0)
            {
                Mutations.AddPathToDictionary(phase, "ErrorLog", errors.ToArray());
            }
            item.SetResult(phase);
        }
        catch (Exception error) { errors.Add("Failed during phase execution: " + error.Message); try { var found = Read(item, "@.", "Warning"); if (found.HasResult()) { Mutations.AddPathToDictionary(found.GetResult(), "Status", "Failed"); Mutations.AddPathToDictionary(found.GetResult(), "ErrorLog", errors.ToArray()); item.SetResult(found.GetResult()); } } catch { } operation.LogMessage("Critical", "🔥 Exception during Invoke-ConductionPhase: " + error.Message, null, error); }
        operation.SetResult(item);
        return operation;
    }
}
