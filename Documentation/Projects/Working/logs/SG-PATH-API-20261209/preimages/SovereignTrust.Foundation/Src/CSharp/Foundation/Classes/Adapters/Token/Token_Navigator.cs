using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Wrappers.Adapters;
using SovereignTrust.Foundation.Utilities.Adapters.Token;

namespace SovereignTrust.Foundation.Classes.Adapters.Token;
public sealed class Token_Navigator : IAdapterInvoker
{
    public Conductor Conductor { get; }
    public Signal Signal { get; } = SignalGraph.Signal.Start("Token_Navigator.Control");
    public object Jacket { get; private set; }

    public Token_Navigator(Conductor conductor)
    {
        Conductor = conductor;
    }

    public Signal Construct(object value)
    {
        var op = SignalGraph.Signal.Start("Token_Navigator.Construct");
        if (value == null)
            return op.LogMessage("Critical", "Token configuration is null.");
        Jacket = value;
        return op;
    }

    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item) => TokenFunctions.Invoke("Navigator", Conductor, slot, activity, conduction, plan, item);
}
