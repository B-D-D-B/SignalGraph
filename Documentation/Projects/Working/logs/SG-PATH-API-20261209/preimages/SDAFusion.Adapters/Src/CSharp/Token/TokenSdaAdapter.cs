using System;
using SignalGraph;
using SDAFusion.Adapters.Domain;
using SovereignTrust.Foundation.Classes.Adapters;
using SovereignTrust.Foundation.Classes.Adapters.Condenser;

namespace SDAFusion.Adapters.Token;
public sealed partial class TokenSdaAdapter
{
    public MappedTokenAdapter MappedAdapter { get; set; }
    public Signal Signal { get; set; }

    readonly SdaCondenserInvocation condenser;
    readonly SdaMappedInvocation mapped;
    public TokenSdaAdapter() : this(null, null, null)
    {
    }

    public TokenSdaAdapter(MappedTokenAdapter adapter) : this(adapter, null, null)
    {
    }

    public TokenSdaAdapter(MappedTokenAdapter adapter, SdaCondenserInvocation condenser, SdaMappedInvocation mapped)
    {
        MappedAdapter = adapter;
        this.condenser = condenser;
        this.mapped = mapped;
    }

    public Signal Construct(object dictionary)
    {
        var operationSignal = SignalGraph.Signal.Start("Token_SDA");
        try
        {
            if (dictionary == null)
                return operationSignal.LogCritical("Cannot construct Token_SDA — provided dictionary is null.");
            Signal = SignalGraph.Signal.Start("Token_SDA");
            var jacket = SignalGraph.Signal.Start("Token_SDA");
            Signal.SetJacket(jacket);
            jacket.SetResult(dictionary);
            operationSignal.LogInformation("Token_SDA constructed successfully with provided jacket.");
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", "Error constructing Token_SDA: " + error.Message, null, error);
        }

        return operationSignal;
    }

    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operationSignal = SignalGraph.Signal.Start("Token_Formatter.Invoke");
        var path = D.Str(plan, "Path");
        try
        {
            var clonedPlan = MemoryCondenser.ClonePlan(plan);
            var configurationSignal = Paths.ResolvePathFromDictionary(Signal, "%.@.Config");
            Mutations.AddPathToDictionary(clonedPlan, "Config", configurationSignal.GetResult(), "Append");
            var child = Dispatch(conduction, item, path, clonedPlan);
            operationSignal.MergeSignal(child);
            if (child.Success() && child.HasResult())
            {
                operationSignal.SetResult(child.GetResult());
                operationSignal.LogInformation("✅ Token formatter path '" + path + "' resolved successfully.");
            }
            else
                operationSignal.LogWarning("Token formatter path '" + path + "' failed to resolve.");
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", "🔥 Exception in Token_Formatter.Invoke: " + error.Message, null, error);
        }

        return operationSignal;
    }

    Signal Condense(string slot, string activity, Signal conduction, object plan, Signal item) => condenser?.Invoke(slot, activity, conduction, plan, item) ?? throw new InvalidOperationException("Condenser invocation unavailable.");
    Signal MapCall(string adapter, string activity, Signal conduction, object plan, Signal item) => mapped?.Invoke(adapter, activity, conduction, plan, item) ?? throw new InvalidOperationException("Mapped invocation unavailable.");
    static object Read(object root, string path, object fallback = null) => D.Get(root, path, fallback);
    static Signal Result(string name, object value)
    {
        var operationSignal = SignalGraph.Signal.Start(name);
        operationSignal.SetResult(value);
        return operationSignal;
    }
}
