using System;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Wrappers.Adapters;
using SovereignTrust.Foundation.Utilities.Adapters.Token;
using ValueData = SignalGraph.ValueData;

namespace SovereignTrust.Foundation.Classes.Adapters.Condenser;
public sealed class TokenCondenser : IAdapterInvoker
{
    public Conductor Conductor { get; }
    public Signal Signal { get; } = SignalGraph.Signal.Start("TokenCondenser.Control");

    public TokenCondenser(Conductor conductor)
    {
        Conductor = conductor;
    }

    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operationSignal = SignalGraph.Signal.Start("TokenCondenser.Invoke", item);
        try
        {
            if (!activity.Equals("Parse", StringComparison.OrdinalIgnoreCase) && !activity.Equals("Read", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Unsupported TokenCondenser activity.");
            }
            var tokenContent = item.HasResult() ? item.Result : item.GetJacketResult(true);
            var path = ValueData.Text(tokenContent);
            var separator = path.IndexOf('.');
            var slotName = separator < 0 ? path : path[..separator];
            var request = ValueData.Dictionary("Path", path);
            var tokenResult = Conductor.InvokeFamily("Token", slotName, "Get", conduction, request, item);
            // The original public Parse/Read wrapper copies a result without merging severity.
            if (tokenResult.HasResult())
            {
                operationSignal.SetResult(tokenResult.GetResult());
            }
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", error.Message, null, error);
        }

        return operationSignal;
    }
}
