using System;
using System.Diagnostics;
using System.Threading;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Wrappers.Adapters;
using ValueData = SignalGraph.ValueData;

namespace SovereignTrust.Foundation.Classes.Adapters.Condenser;
public sealed class ConductionCondenser : IAdapterInvoker
{
    public Conductor Conductor { get; }
    public Signal Signal { get; } = SignalGraph.Signal.Start("ConductionCondenser.Control");
    public ConductionCondenser(Conductor conductor)
    {
        Conductor = conductor;
    }
    public Signal Invoke(object context) => Invoke(context, null);
    public Signal Invoke(object context, object plan) => throw new NotSupportedException("KnownUnsupportedSource: the original context overload forwards unknown ConductionSignal to Invoke-ConductionCondenser (observed NamedParameterNotFound).");
    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operationSignal = SignalGraph.Signal.Start("ConductionCondenser.Invoke", item);
        if (string.Equals(activity, "Sleep", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var duration = Paths.Read(plan, "Config.Duration");
                if (duration == null)
                {
                    return operationSignal.LogMessage("Critical", "Plan.Config.Duration is required for Sleep.");
                }
                var durationType = Type.GetTypeCode(duration.GetType());
                if (durationType is not (TypeCode.SByte or TypeCode.Byte or TypeCode.Int16 or TypeCode.UInt16 or
                    TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or
                    TypeCode.Single or TypeCode.Double or TypeCode.Decimal))
                {
                    return operationSignal.LogMessage("Critical", "Plan.Config.Duration must be a finite, nonnegative number of seconds.");
                }
                var seconds = Convert.ToDouble(duration);
                if (!double.IsFinite(seconds) || seconds < 0)
                {
                    return operationSignal.LogMessage("Critical", "Plan.Config.Duration must be a finite, nonnegative number of seconds.");
                }
                var stopwatch = Stopwatch.StartNew();
                Thread.Sleep(TimeSpan.FromSeconds(seconds));
                stopwatch.Stop();
                var actualSeconds = stopwatch.Elapsed.TotalSeconds;
                operationSignal.SetResult(ValueData.Dictionary("ActualDuration", actualSeconds, "Matched", Math.Abs(actualSeconds - seconds) <= 0.1));
            }
            catch (Exception error)
            {
                operationSignal.LogMessage("Critical", "Sleep failed: " + error.Message, null, error);
            }
            return operationSignal;
        }
        var result = Conductor.InvokeFamily("Conduction", activity, activity, conduction, plan, item);
        // Preserve the source's second attempt on failed forwarding.
        if (operationSignal.MergeSignalAndVerifyFailure(result))
        {
            Conductor.InvokeFamily("Conduction", activity, activity, conduction, plan, item);
            return operationSignal.LogMessage("Critical", "MappedStorageAdapter failed to invoke against slot '" + slot + "'.");
        }
        if (result.HasResult())
        {
            operationSignal.SetResult(result.Result);
        }
        return operationSignal;
    }
}
