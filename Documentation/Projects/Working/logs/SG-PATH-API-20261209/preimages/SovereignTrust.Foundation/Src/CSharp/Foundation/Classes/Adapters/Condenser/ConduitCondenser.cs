using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Wrappers.Adapters;
using ValueData = SignalGraph.ValueData;

namespace SovereignTrust.Foundation.Classes.Adapters.Condenser;

public sealed class ConduitCondenser : IAdapterInvoker
{
    public Conductor Conductor { get; }
    public Signal Signal { get; } = SignalGraph.Signal.Start("ConduitCondenser");
    public ConduitCondenser(Conductor conductor)
    {
        Conductor = conductor;
    }
    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operationSignal = SignalGraph.Signal.Start("TransformCondenser.Invoke", item);
        try
        {
            if (activity.Equals("Graph", StringComparison.OrdinalIgnoreCase))
            {
                operationSignal = SignalGraph.Signal.Start("Invoke-ConduitCondenser", conduction);
                var path = ValueData.String(plan, "Path");
                var selectedSource = Paths.ResolvePathFromDictionary(item, path);
                var graphRequest = SignalGraph.Signal.Start("GraphPlan:" + ValueData.String(plan, "Name"), conduction);
                graphRequest.SetJacket(selectedSource);
                var graphResult = GraphUtilities.ResolveGraphForJsonArray(conduction, plan, graphRequest, "%.@", path.Split('.').LastOrDefault());
                if (operationSignal.MergeSignalAndVerifyFailure(graphResult))
                {
                    return operationSignal.LogMessage("Warning", "Failed to resolve graph for plan: " + ValueData.String(plan, "Name"));
                }
                operationSignal.SetResult(graphResult);
                return operationSignal;
            }
            if (!activity.Equals("Process", StringComparison.OrdinalIgnoreCase))
            {
                return operationSignal.LogMessage("Critical", "Unsupported ConduitCondenser activity: '" + activity + "'.");
            }
            operationSignal = SignalGraph.Signal.Start("GraphLauncher.Invoke", item);
            var detail = Paths.Read(plan, "Config.ResultDetail", false);
            if (detail is not bool)
            {
                return operationSignal.LogMessage("Critical", "Config.ResultDetail must be a native Boolean.");
            }
            var parallelValue = Paths.Read(plan, "SupportParallelism", false);
            if ((bool)detail && parallelValue is not bool)
            {
                return operationSignal.LogMessage("Critical", "SupportParallelism must be a native Boolean with ResultDetail.");
            }
            var parallel = ValueData.Truth(parallelValue);
            if ((bool)detail && parallel)
            {
                return operationSignal.LogMessage("Critical", "ResultDetail is available for serial Conduit.Process only.");
            }
            var sourcePath = Paths.Required(plan, "ForEachPath");
            var source = Paths.ResolvePathFromDictionary(item, ValueData.Text(sourcePath));
            if (operationSignal.MergeSignalAndVerifyFailure(source))
            {
                return operationSignal.LogMessage("Critical", "Failed to resolve FlatFormulaSource.");
            }
            var clonedPlan = ValueData.Clone(plan);
            Paths.Write(clonedPlan, "Adapter", Paths.Read(clonedPlan, "ForEachAdapter"));
            Paths.Write(clonedPlan, "Activity", Paths.Read(clonedPlan, "ForEachActivity"));
            if (source.GetResult(true) is not Graph grid)
            {
                return operationSignal.LogMessage("Critical", "Conduit.Process requires a source Graph.");
            }
            Conductor.Lifecycle("ConduitTraceAssert", ValueData.Dictionary("Value", parallel && grid.Grid.Count != 1));
            if (parallel && grid.Grid.Count != 1)
            {
                return operationSignal.LogMessage("Critical", "CS-WAVE6-REMAINING-01 P10 is blocked: native parallel Conduit.Process is not implemented.");
            }
            var attemptedCount = 0;
            var completedCount = 0;
            var completedItems = new List<object>();
            foreach (var childKey in grid.Grid.Keys.Cast<string>().ToArray())
            {
                var child = grid.Grid[childKey] ?? throw new InvalidOperationException("Conduit source entry is not a Signal.");
                var childPlan = child.HasResult() ? child.GetResult() : clonedPlan;
                attemptedCount++;
                Signal childResult;
                try
                {
                    var address = ValueData.String(clonedPlan, "Adapter");
                    var adapterAddressParts = address.Split('.');
                    childResult = AdapterDispatcher.Invoke(Conductor, adapterAddressParts[0], string.Join(".", adapterAddressParts.Skip(1)), ValueData.String(clonedPlan, "Activity", "Read"), conduction, childPlan, child);
                }
                catch (Exception error)
                {
                    return operationSignal.LogMessage("Critical", "Conduit.Process child '" + childKey + "' threw: " + error.Message, null, error);
                }
                if (childResult == null || operationSignal.MergeSignalAndVerifyFailure(childResult))
                {
                    return operationSignal.LogMessage("Critical", "Conduit.Process child '" + childKey + "' failed.");
                }
                completedCount++;
                completedItems.Add(ValueData.Dictionary("Key", childKey, "Completed", true));
            }
            operationSignal.SetResult((bool)detail ? ValueData.Dictionary("AttemptedCount", attemptedCount, "CompletedCount", completedCount, "Items", completedItems.ToArray()) : source);
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", error.Message, null, error);
        }
        return operationSignal;
    }
}
