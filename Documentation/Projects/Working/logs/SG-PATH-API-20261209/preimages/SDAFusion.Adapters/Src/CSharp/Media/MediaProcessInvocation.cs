using SignalGraph;
using SovereignTrust.Foundation.Wrappers.Adapters;

namespace SDAFusion.Adapters.Media;
public delegate Signal MediaProcessInvocation(string adapter, string activity, Signal conduction, object plan, Signal item);
public sealed class MediaProcessInvoker : IAdapterInvoker
{
    readonly MediaProcessInvocation call;
    public MediaProcessInvoker(MediaProcessInvocation call)
    {
        this.call = call ?? throw new System.ArgumentNullException(nameof(call));
    }

    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item) => call(slot, activity, conduction, plan, item);
}
