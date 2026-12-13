using System;
using System.IO;
using SignalGraph;
using SovereignTrust.Foundation.Wrappers.Adapters;
using SovereignTrust.Foundation.Classes.Adapters.Condenser;
using static SDAFusion.Adapters.Media.MediaValues;

namespace SDAFusion.Adapters.Media;
public sealed class MediaAdapter : IAdapterInvoker
{
    readonly MediaOperations operations;
    public Signal Signal { get; private set; }
    public MediaOperations Operations => operations;

    // Fab supplies the canonical mapped route; executable ownership remains with this adapter.
    public MediaAdapter(MediaProcessInvocation process) : this(new MediaProcessInvoker(process), FindMagick()) { }

    static string FindMagick()
    {
        var name = OperatingSystem.IsWindows() ? "magick.exe" : "magick";
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (!Path.IsPathFullyQualified(directory)) continue;
            var candidate = Path.Combine(directory.Trim('"'), name);
            if (File.Exists(candidate)) return Path.GetFullPath(candidate);
        }
        throw new FileNotFoundException("Media requires the installed magick application on PATH.");
    }

    public MediaAdapter(IAdapterInvoker process, string executable) : this(process, executable, null)
    {
    }

    public MediaAdapter(IAdapterInvoker process, string executable, MediaOwnershipContext ownership)
    {
        operations = new MediaOperations(process, executable, ownership);
    }

    public Signal Construct(object dictionary)
    {
        var operationSignal = SignalGraph.Signal.Start("Utility_Media");
        try
        {
            if (dictionary == null)
            {
                operationSignal.LogMessage("Critical", "Cannot construct Utility_Media — provided dictionary is null.");
                return operationSignal;
            }

            Signal = SignalGraph.Signal.Start("Utility_Media");
            var jacket = SignalGraph.Signal.Start("Utility_Media");
            Signal.SetJacket(jacket);
            jacket.SetResult(dictionary);
            operationSignal.LogMessage("Information", "Utility_Media constructed successfully with provided jacket.");
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", "Error constructing Utility_Media: " + error.Message, null, error);
        }

        return operationSignal;
    }

    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operationSignal = SignalGraph.Signal.Start("Utility_Formatter.Invoke");
        try
        {
            var path = Text(Get(plan, "Path"));
            var clone = MemoryCondenser.ClonePlan(plan);
            var config = MediaPath(Signal, "%.@.Config");
            if (config.HasResult())
            {
                var added = Mutations.AddPathToDictionary(clone, "Config", config.GetResult(), "Append");
                if (added.Failure())
                {
                    operationSignal.MergeSignal(added);
                    return operationSignal;
                }
            }

            Signal result = null;
            switch (activity.ToLowerInvariant())
            {
                case "resize":
                    result = operations.Resize(conduction, item, path, clone);
                    break;
                case "overlay":
                    result = operations.Overlay(conduction, item, path, clone);
                    break;
                case "inspect":
                    result = operations.Inspect(conduction, item, plan, config.HasResult() ? config.GetResult() : null);
                    break;
                case "validatevisionselection":
                    result = operations.ValidateVisionSelection(conduction, item, plan);
                    break;
                case "materializegeneratedimage":
                    result = operations.MaterializeGeneratedImage(conduction, item, plan, config.HasResult() ? config.GetResult() : null);
                    break;
                case "finalizegeneratedimage":
                    result = operations.FinalizeGeneratedImage(conduction, item, plan);
                    break;
            }

            if (result == null)
                throw new InvalidOperationException("You cannot call a method on a null-valued expression.");
            operationSignal.MergeSignal(result);
            if (result.Success() && result.HasResult())
            {
                operationSignal.SetResult(result.GetResult());
                operationSignal.LogMessage("Information", "Utility formatter path '" + path + "' resolved successfully.");
            }
            else
                operationSignal.LogMessage("Warning", "Utility formatter path '" + path + "' failed to resolve.");
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", "Exception in Utility_Media.Invoke: " + error.Message, null, error);
        }

        return operationSignal;
    }
}
