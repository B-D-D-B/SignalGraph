using System;
using System.Linq;
using System.Text.Json;
using SignalGraph;
using static SDAFusion.Adapters.Media.MediaValues;

namespace SDAFusion.Adapters.Media;
public sealed partial class MediaOperations
{
    public Signal ValidateVisionSelection(Signal conduction, Signal item, object plan)
    {
        var operationSignal = SignalGraph.Signal.Start("Invoke-ValidateVisionSelection", conduction);
        try
        {
            var configuration = Get(plan, "Config");
            var producer = Text(Get(configuration, "Producer"));
            var key = Text(Get(configuration, "ResultKey"));
            if ((producer != "OpenAI" && producer != "FoundryOpenAI") || key != "VisionResponse_" + producer || PropertyCount(configuration) != 2)
                throw new ArgumentException("Invalid Vision validation Config.");
            var raw = MediaPath(item, "*.#." + key + ".@.choices.0.message.content");
            if (raw == null || raw.Failure() || !raw.HasResult() || raw.GetResult()is not string content)
                throw new ArgumentException("Raw Vision REST content is absent or not a string.");
            string selected = null;
            bool valid = false;
            try
            {
                using var document = JsonDocument.Parse(content);
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    var members = root.EnumerateObject().ToArray();
                    if (members.Length == 1 && members[0].Name == "Selected" && members[0].Value.ValueKind == JsonValueKind.String)
                    {
                        selected = members[0].Value.GetString();
                        valid = selected == "SQUIRREL";
                    }
                }
            }
            catch (JsonException)
            {
                selected = null;
                valid = false;
            }

            operationSignal.SetResult(D("TestResult", valid, "Selected", selected));
        }
        catch (Exception error)
        {
            Failed(operationSignal, "Vision validation failed", error);
        }

        return operationSignal;
    }
}
