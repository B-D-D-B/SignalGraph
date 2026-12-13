using System;
using System.IO;
using SignalGraph;
using SDAFusion.Adapters.Domain;
using SovereignTrust.Foundation.Classes.Adapters.Condenser;
using SovereignTrust.Foundation.Wrappers.Adapters;

namespace SDAFusion.Adapters.Axiom;
public sealed partial class AxiomArtistsAdapter
{
    public object Roots { get; set; }
    public object MappedAdapter { get; set; }

    readonly IAdapterInvoker process;
    public AxiomArtistsAdapter() : this(new ProcessCondenser())
    {
    }

    public AxiomArtistsAdapter(IAdapterInvoker process)
    {
        this.process = process ?? throw new ArgumentNullException(nameof(process));
    }

    public Signal Construct(object jacket)
    {
        var operationSignal = Signal.Start("Condenser_AxiomArtists.Construct");
        try
        {
            var roots = D.Get(jacket, "Config.Roots");
            foreach (var key in new[]
            {
                "Media",
                "Staging"
            })
                D.Need(Path.IsPathFullyQualified(D.Str(roots, key)), "Physical roots must be registered.");
            Roots = roots;
        }
        catch
        {
            operationSignal.LogCritical("Axiom Utility registration invalid.");
        }

        return operationSignal;
    }

    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operationSignal = Signal.Start("Condenser_AxiomArtists." + activity, item);
        try
        {
            operationSignal.SetResult(InvokeValue(activity, D.Get(plan, "Config"), Roots));
        }
        catch (Exception error)
        {
            operationSignal.LogCritical("Axiom " + activity + " failed: " + error.Message);
        }

        return operationSignal;
    }

    public object InvokeValue(string activity, object input, object roots)
    {
        return activity switch
        {
            "PrepareContext" => PrepareContext(input),
            "PrepareHierarchyNode" => PrepareHierarchyNode(input),
            "PrepareArtifactState" => PrepareArtifactState(input, roots),
            "SelectFrame" => SelectFrame(input),
            "BuildCreationRequest" => BuildCreationRequest(input),
            "ParseCreationResponse" => ParseCreationResponse(input),
            "ApplyCreation" => ApplyCreation(input),
            "BuildImageRequest" => BuildImageRequest(input),
            "DecodeJpeg" => DecodeJpeg(input, roots),
            "InspectSavedImage" => InspectSavedImage(input, roots),
            _ => throw new InvalidOperationException("Unsupported Axiom utility activity.")};
    }
}
