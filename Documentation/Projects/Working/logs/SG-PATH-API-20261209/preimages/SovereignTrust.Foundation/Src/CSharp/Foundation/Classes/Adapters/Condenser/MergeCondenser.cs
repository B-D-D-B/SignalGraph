using System;
using Newtonsoft.Json.Linq;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Wrappers.Adapters;
using ValueData = SignalGraph.ValueData;

namespace SovereignTrust.Foundation.Classes.Adapters.Condenser;
public sealed class MergeCondenser : IAdapterInvoker
{
    public Conductor Conductor { get; }
    public Signal Signal { get; } = SignalGraph.Signal.Start("MergeCondenser.Control");

    public MergeCondenser(Conductor conductor)
    {
        Conductor = conductor;
    }

    public static object Merge(object basis, object overlay, string arrays = "Merge", string nulls = "Ignore")
    {
        var basisToken = JToken.Parse(basis is string basisJson ? basisJson : ValueData.Json(basis));
        var overlayToken = JToken.Parse(overlay is string overlayJson ? overlayJson : ValueData.Json(overlay));
        if (basisToken is not JContainer container)
        {
            throw new ArgumentException("Merge base must be a JSON object or array.");
        }
        var clone = (JContainer)container.DeepClone();
        clone.Merge(overlayToken, new JsonMergeSettings
        {
            MergeArrayHandling = Enum.Parse<MergeArrayHandling>(arrays, true),
            MergeNullValueHandling = Enum.Parse<MergeNullValueHandling>(nulls, true)
        });
        return ValueData.FromToken(clone);
    }

    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operationSignal = SignalGraph.Signal.Start("MergeCondenser.Invoke", item);
        try
        {
            if (!activity.Equals("Merge", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Unsupported Merge activity.");
            }
            operationSignal.SetResult(Merge(Paths.Required(item, "%.@.Base"), Paths.Required(item, "%.@.Overlay"), ValueData.String(plan, "MergeArrayHandling", "Merge"), ValueData.String(plan, "MergeNullValueHandling", "Ignore")));
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", error.Message, null, error);
        }

        return operationSignal;
    }
}
