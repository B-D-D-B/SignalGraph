using System;
using SignalGraph;
using SDAFusion.Adapters.Domain;

namespace SDAFusion.Adapters.Token;
public sealed partial class TokenSdaAdapter
{
    Signal Dispatch(Signal conduction, Signal item, string path, object plan)
    {
        var operationSignal = SignalGraph.Signal.Start("Invoke-TokenSDA");
        try
        {
            if (string.IsNullOrWhiteSpace(path))
                return operationSignal.LogWarning("Formatter path is empty.");
            var parts = path.Split('.');
            if (parts.Length < 3)
                return operationSignal.LogCritical("Invalid SDA path: '" + path + "'");
            var handlerType = parts[1];
            Signal childSignal;
            switch (handlerType.ToLowerInvariant())
            {
                case "aicontext":
                    childSignal = AIContext(conduction, item, path, plan);
                    break;
                case "imagedimensions":
                    childSignal = ImageDimensions(item, path);
                    break;
                case "weathervaults":
                    childSignal = parts[2].Equals("SelectWeather", StringComparison.OrdinalIgnoreCase) ? Weather(item, plan) : null;
                    break;
                case "enrollment":
                    childSignal = Enrollment(path, plan);
                    break;
                case "entitylevel":
                    childSignal = EntityLevel(path);
                    break;
                case "id":
                    childSignal = Identifier(conduction, item, path, plan);
                    break;
                case "reftag":
                    childSignal = RefTag(conduction, item, path, plan);
                    break;
                case "lineage":
                    childSignal = Lineage(item, path, plan);
                    break;
                case "ociid":
                    childSignal = Ociid(conduction, item, path, plan);
                    break;
                default:
                    return operationSignal.LogCritical("Formatter handler 'Invoke-SDA" + handlerType + "' not found.");
            }

            operationSignal.MergeSignal(childSignal);
            if (childSignal.Success() && childSignal.HasResult())
            {
                operationSignal.SetResult(childSignal.GetResult());
                operationSignal.LogInformation("✅ Formatter '' resolved successfully.");
            }
            else
                operationSignal.LogWarning("Formatter '' failed to resolve.");
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", "🔥 Exception in Invoke-TokenFormatter: " + error.Message, null, error);
        }

        return operationSignal;
    }
}
