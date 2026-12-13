using System;
using System.Collections;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Wrappers.Adapters;

namespace SovereignTrust.Foundation.Classes.Adapters.Condenser;

public sealed class FabCondenser : IAdapterInvoker
{
    public Conductor Conductor { get; }
    public Signal Signal { get; }
    public FabCondenser(Conductor conductor)
    {
        Conductor = conductor;
        Signal = SignalGraph.Signal.Start("FabCondenser.Control");
    }
    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operationSignal = SignalGraph.Signal.Start("FabCondenser.Invoke", item);
        try
        {
            var planMetadata = plan == null ? Paths.NewDictionary() : Conductor.MetadataConverter(plan);
            var config = planMetadata["Config"] as IDictionary;
            if (string.Equals(activity, "ObserveMappedAdapter", StringComparison.OrdinalIgnoreCase))
            {
                return Conductor.Fab.Observe(Convert.ToString(config?["Kind"]), Convert.ToString(config?["Slot"]), Convert.ToString(config?["AbsentSlot"]), item);
            }
            if (!string.Equals(activity, "Invoke", StringComparison.OrdinalIgnoreCase))
            {
                return operationSignal.LogMessage("Critical", "Unsupported FabCondenser activity: '" + activity + "'.");
            }
            var sourceMetadata = Conductor.MetadataConverter(item?.Jacket);
            var loadingPolicy = config?["AdapterLoading"] as IDictionary;
            bool lazy = !string.Equals(Convert.ToString(loadingPolicy?["Mode"]), "Eager", StringComparison.OrdinalIgnoreCase);
            bool retryFailedResolution = loadingPolicy?["RetryFailedResolution"] is bool value && value;
            return Conductor.Fab.Register(sourceMetadata, conduction, lazy, retryFailedResolution);
        }
        catch (Exception error)
        {
            return operationSignal.LogMessage("Critical", error.Message, null, error);
        }
    }
}
