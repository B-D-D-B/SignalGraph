using System;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Wrappers.Adapters;
using ValueData = SignalGraph.ValueData;

namespace SovereignTrust.Foundation.Classes.Adapters.Condenser;
public sealed class HydrationCondenser : IAdapterInvoker
{
    public Conductor Conductor { get; }
    public Signal Signal { get; } = SignalGraph.Signal.Start("HydrationCondenser.Control");

    public HydrationCondenser(Conductor conductor)
    {
        Conductor = conductor;
    }

    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item) => Apply(activity, conduction, plan, item, 0);
    Signal Apply(string activity, Signal conduction, object plan, Signal item, int depth)
    {
        var operationSignal = SignalGraph.Signal.Start("HydrationCondenser.Invoke", item);
        try
        {
            if (!activity.Equals("Invoke", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Unsupported Hydration activity.");
            }
            if (depth >= 32)
            {
                throw new InvalidOperationException("Unresolved recursive hydration exhausted depth32; source unchanged '^' has no terminating base.");
            }
            operationSignal.SetResult(false);
            foreach (char step in ValueData.String(plan, "HydrationPlan", "^"))
            {
                Signal hydrationResult;
                if (step == '^')
                {
                    hydrationResult = Apply(activity, conduction, plan, item, depth + 1);
                }
                else
                {
                    var hydrationOwner = step switch
                    {
                        '*' => "Conduction",
                        '@' => "Map",
                        '+' => "Content",
                        '-' => "String",
                        '~' => "Navigator",
                        '#' => "Map",
                        '$' => "Merge",
                        _ => null
                    };
                    if (hydrationOwner == null)
                    {
                        operationSignal.LogMessage("Warning", "Unknown hydration step: " + step);
                        continue;
                    }

                    hydrationResult = Conductor.InvokeFamily("Condenser", hydrationOwner, "Invoke", conduction, plan, item);
                }

                if (operationSignal.MergeSignalAndVerifyFailure(hydrationResult))
                {
                    operationSignal.Result = null;
                    return operationSignal;
                }

                operationSignal.SetResult(hydrationResult.Result);
            }
        }
        catch (Exception error)
        {
            operationSignal.Result = null;
            operationSignal.LogMessage("Critical", error.Message, null, error);
        }

        return operationSignal;
    }
}
