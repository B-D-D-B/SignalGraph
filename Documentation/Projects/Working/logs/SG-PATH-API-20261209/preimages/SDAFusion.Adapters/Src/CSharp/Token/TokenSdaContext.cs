using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using SignalGraph;
using SDAFusion.Adapters.Domain;

namespace SDAFusion.Adapters.Token;
public sealed partial class TokenSdaAdapter
{
    Signal AIContext(Signal conduction, Signal item, string path, object plan)
    {
        var operationSignal = SignalGraph.Signal.Start("Add-SDAAIContext", item);
        var part = path.Split('.')[2];
        if (part == "")
        {
            operationSignal.SetResult("");
            return operationSignal;
        }

        var pattern = Read(item, "*.#.Project.@.OCI.AIContext.Artifact");
        if (part.Equals("Exists", StringComparison.OrdinalIgnoreCase))
        {
            operationSignal.SetResult(pattern != null);
            return operationSignal;
        }

        if (pattern == null)
            return operationSignal;
        var held = SignalGraph.Signal.Start("Pattern");
        held.SetResult(pattern);
        var hydration = SignalGraph.Signal.Start("Add-SDAAIContext.Invoke.DeferredHydrate", held);
        hydration.SetJacket(held);
        hydration.SetPointer(item.GetPointer());
        var hydrated = Condense("Hydration", null, conduction, D.Map("Path", "%.@", "HydrationPlan", "@"), hydration);
        if (operationSignal.MergeSignalAndVerifyFailure(hydrated))
            return operationSignal;
        var value = hydrated.GetResult();
        var separator = Read(value, "Separator") ?? "\n\n";
        var sourceTexts = D.Items(Read(value, "Sources")).Where(contextSource => contextSource != null && !string.IsNullOrWhiteSpace(D.Str(contextSource, "Path"))).Select(contextSource => string.IsNullOrWhiteSpace(D.Str(contextSource, "Label")) ? D.Str(contextSource, "Path") : D.Str(contextSource, "Label") + ":\n" + D.Str(contextSource, "Path"));
        operationSignal.SetResult(string.Join(D.Text(separator), sourceTexts));
        return operationSignal;
    }

    static Signal ImageDimensions(Signal item, string path)
    {
        var file = Regex.Replace(path, "SDA.ImageDimensions.", "", RegexOptions.IgnoreCase);
        if (!File.Exists(file))
            throw new FileNotFoundException("Image file does not exist: " + file);
        using var image = Image.FromFile(file);
        int imageWidth = image.Width, imageHeight = image.Height;
        if (imageHeight == 0)
            throw new InvalidOperationException("Image height is 0 and aspect ratio cannot be calculated.");
        int divisor = Math.Abs(imageWidth), remainder = Math.Abs(imageHeight);
        while (remainder != 0)
        {
            int previousRemainder = remainder;
            remainder = divisor % remainder;
            divisor = previousRemainder;
        }

        return Result("Invoke-SDAImageDimensions", D.Map("Width", imageWidth, "Height", imageHeight, "AspectRatio", (imageWidth / divisor) + ":" + (imageHeight / divisor), "AspectRatioDecimal", Math.Round((double)imageWidth / imageHeight, 6)));
    }

    static Signal Weather(Signal item, object plan)
    {
        var rows = D.Items(Read(plan, "Config.Hours", ""));
        var target = TimeSpan.Parse(D.Str(plan, "Config.SpecifiedTime"));
        var chosen = rows.Where(row => !string.IsNullOrEmpty(D.Str(row, "datetime"))).OrderBy(row => Math.Abs((TimeSpan.Parse(D.Str(row, "datetime")) - target).TotalSeconds)).FirstOrDefault();
        Mutations.AddPathToDictionary(chosen, "stations", Read(plan, "Config.Stations", ""));
        return Result("Add-WeatherVaultsWeather", chosen);
    }
}
