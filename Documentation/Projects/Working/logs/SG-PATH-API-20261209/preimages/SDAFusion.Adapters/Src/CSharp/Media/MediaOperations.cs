using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using SignalGraph;
using SovereignTrust.Foundation.Wrappers.Adapters;
using V = SignalGraph.ValueData;
using static SDAFusion.Adapters.Media.MediaValues;

namespace SDAFusion.Adapters.Media;
public sealed partial class MediaOperations
{
    readonly IAdapterInvoker process;
    readonly string executable;
    public MediaOperations(IAdapterInvoker process, string executable) : this(process, executable, null)
    {
    }

    public MediaOperations(IAdapterInvoker process, string executable, MediaOwnershipContext ownership)
    {
        this.ownership = ownership;
        this.process = process ?? throw new ArgumentNullException(nameof(process));
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable))
            throw new ArgumentException("Trusted executable missing");
        this.executable = executable;
    }

    internal object Run(Signal conduction, Signal item, string[] arguments, int timeout = 30000, int maximumOutput = 1048576, byte[] input = null)
    {
        var configuration = D("Executable", executable, "Arguments", arguments, "TimeoutMilliseconds", timeout, "MaximumOutputBytes", maximumOutput, "MaximumErrorBytes", 65536);
        if (input != null)
            configuration.Add("InputBytes", input);
        var result = process.Invoke("Condenser.Process", "Run", conduction, D("Config", configuration), item);
        if (result == null || result.Failure() || !result.HasResult())
            throw new InvalidOperationException("Media process failed: " + (result == null ? "No process Signal returned." : string.Join(" | ", result.Entries.Where(e => e.Level == "Critical").Select(e => e.Message))));
        return result.GetResult();
    }

    internal static byte[] Bytes(object result, string name) => (byte[])Get(result, name);
    internal static void Diagnostics(Signal signal, object result)
    {
        foreach (var key in new[]
        {
            "StandardOutputBytes",
            "StandardErrorBytes"
        })
            foreach (var line in Regex.Split(Encoding.UTF8.GetString(Bytes(result, key)), "\\r?\\n"))
                if (!string.IsNullOrWhiteSpace(line))
                    signal.LogMessage("Information", line);
    }

    internal static Signal Failed(Signal operationSignal, string context, Exception error, MediaImageStage stage = null)
    {
        operationSignal.LogMessage("Critical", context + ": " + error.Message + (stage != null && Directory.Exists(stage.Directory) ? " Retained state: " + stage.Evidence() : ""), null, error);
        return operationSignal;
    }

    public Signal Resize(Signal conduction, Signal item, string path, object plan)
    {
        var operationSignal = SignalGraph.Signal.Start("ResizeImage", conduction);
        MediaImageStage stage = null;
        try
        {
            var configuration = Get(plan, "Config");
            var source = Text(Get(configuration, "InputFullPath"));
            var output = Text(Get(configuration, "OutputFullPath"));
            int width = Int(Get(configuration, "TargetWidth"));
            int height = Int(Get(configuration, "TargetHeight"));
            int longest = Int(Get(configuration, "TargetLongest"));
            int quality = Int(Get(configuration, "Quality"), 80);
            _ = Int(Get(configuration, "Density"), 72);
            bool overwrite = Bool(Get(configuration, "Overwrite"));
            if (!Leaf(source, true))
                throw new FileNotFoundException("The specified source file does not exist.");
            var parent = Path.GetDirectoryName(output);
            if (!Directory.Exists(parent))
                Directory.CreateDirectory(parent);
            if (Leaf(output, true) && !overwrite)
            {
                operationSignal.SetResult(false);
                return operationSignal;
            }

            if (longest > 0)
            {
                var identified = Run(conduction, item, new[] { "identify", "-format", "%w %h", source });
                Diagnostics(operationSignal, identified);
                var text = Encoding.UTF8.GetString(Bytes(identified, "StandardOutputBytes"));
                var match = Regex.Match(text.Trim(), @"^([1-9][0-9]*)\s+([1-9][0-9]*)$");
                if (Int(Get(identified, "ExitCode")) != 0 || !match.Success || !int.TryParse(match.Groups[1].Value, out var sourceWidth) || !int.TryParse(match.Groups[2].Value, out var sourceHeight))
                    throw new ArgumentException("ImageMagick returned invalid dimensions: " + text);
                width = sourceWidth >= sourceHeight ? longest : 0;
                height = sourceWidth >= sourceHeight ? 0 : longest;
            }

            string resize;
            if (width > 0 && height > 0)
                resize = $"{width}x{height}";
            else if (width > 0)
                resize = $"{width}x";
            else if (height > 0)
                resize = $"x{height}";
            else
                throw new ArgumentException("No valid resize target was specified.");
            stage = new MediaImageStage(output);
            object result;
            try
            {
                result = Run(conduction, item, new[] { source, "-resize", resize, "-quality", quality.ToString(CultureInfo.InvariantCulture), stage.Stage });
                Diagnostics(operationSignal, result);
            }
            catch (Exception e)
            {
                if (!e.Message.Contains("cleanup uncertain", StringComparison.OrdinalIgnoreCase))
                    stage.Complete(false);
                throw;
            }

            if (!File.Exists(stage.Stage))
            {
                stage.Complete(false);
                throw new IOException("Resize failed. Output file was not created.");
            }

            stage.Complete(true);
            operationSignal.SetResult(true);
            return operationSignal;
        }
        catch (Exception error)
        {
            return Failed(operationSignal, "Exception during ResizeImage", error, stage);
        }
    }

    public Signal Overlay(Signal conduction, Signal item, string path, object plan)
    {
        var operationSignal = SignalGraph.Signal.Start("OverlayImage", conduction);
        MediaImageStage stage = null;
        try
        {
            var configuration = Get(plan, "Config");
            string source = Text(Get(configuration, "InputFullPath"));
            string output = Text(Get(configuration, "OutputFullPath"));
            if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(output))
                throw new ArgumentException("InputFullPath/OutputFullPath was not provided.");
            if (!File.Exists(source))
                throw new FileNotFoundException("Input image missing");
            var overlays = Items(Get(configuration, "Overlays")).Where(o => o != null).ToArray();
            if (overlays.Length == 0)
                overlays = new[]
                {
                    configuration
                };
            var arguments = new List<string>
            {
                source
            };
            foreach (var overlay in overlays)
            {
                string image = Text(Get(overlay, "OverlayFullPath"));
                if (string.IsNullOrWhiteSpace(image) || !File.Exists(image))
                    throw new ArgumentException("Overlay image missing");
                double opacity = Double(Get(overlay, "Opacity"), 100);
                if (opacity < 0 || opacity > 100)
                    throw new ArgumentException("Opacity must be between 0 and 100.");
                string location = Text(Get(overlay, "Location") ?? "Center");
                if (!new[]
                {
                    "NorthWest",
                    "North",
                    "NorthEast",
                    "West",
                    "Center",
                    "East",
                    "SouthWest",
                    "South",
                    "SouthEast"
                }.Contains(location, StringComparer.OrdinalIgnoreCase))
                    throw new ArgumentException("Unsupported location");
                int x = Int(Get(overlay, "ResizeX"));
                int y = Int(Get(overlay, "ResizeY"));
                arguments.Add("(");
                arguments.Add(image);
                if (x > 0 && y > 0)
                {
                    arguments.Add("-resize");
                    arguments.Add($"{x}x{y}");
                }

                arguments.AddRange(new[] { "-alpha", "set", "-channel", "A", "-evaluate", "multiply", (opacity / 100).ToString("0.####", CultureInfo.InvariantCulture), "+channel", ")", "-gravity", location, "-composite" });
            }

            var parent = Path.GetDirectoryName(output);
            if (!string.IsNullOrWhiteSpace(parent) && !Directory.Exists(parent))
                Directory.CreateDirectory(parent);
            if (File.Exists(output) && !Bool(Get(configuration, "Overwrite")))
            {
                operationSignal.SetResult(false);
                return operationSignal;
            }

            stage = new MediaImageStage(output);
            arguments.Add(stage.Stage);
            object result;
            try
            {
                result = Run(conduction, item, arguments.ToArray());
                Diagnostics(operationSignal, result);
            }
            catch (Exception e)
            {
                if (!e.Message.Contains("cleanup uncertain", StringComparison.OrdinalIgnoreCase))
                    stage.Complete(false);
                throw;
            }

            if (Int(Get(result, "ExitCode")) != 0)
            {
                stage.Complete(false);
                throw new IOException("ImageMagick failed with exit code " + Get(result, "ExitCode"));
            }

            if (!File.Exists(stage.Stage))
            {
                stage.Complete(false);
                throw new IOException("Overlay output file was not created.");
            }

            stage.Complete(true);
            operationSignal.SetResult(true);
            return operationSignal;
        }
        catch (Exception error)
        {
            return Failed(operationSignal, "Exception during OverlayImage", error, stage);
        }
    }
}
