using System;
using System.Linq;
using System.Xml;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Wrappers.Adapters;
using ValueData = SignalGraph.ValueData;

namespace SovereignTrust.Foundation.Classes.Adapters.Condenser;
public sealed class FormatCondenser : IAdapterInvoker
{
    public Conductor Conductor { get; }
    public Signal Signal { get; } = SignalGraph.Signal.Start("FormatCondenser.Control");

    public FormatCondenser(Conductor conductor)
    {
        Conductor = conductor;
    }

    public static object Format(object content, string format)
    {
        switch (format.ToLowerInvariant())
        {
            case "json":
                return ValueData.Parse(ValueData.Text(content));
            case "jsonarray":
                var formattedValues = new System.Collections.Generic.List<object>();
                foreach (var inputValue in ValueData.Items(content))
                {
                    var parsedValue = ValueData.Parse(ValueData.Text(inputValue));
                    // PowerShell's += enumerates each parsedValue array one level.
                    if (parsedValue is Array array)
                    {
                        // ConvertFrom-Json pipeline assignment unwraps a singleton outer array.
                        var emittedValues = array.Length == 1 && array.GetValue(0) is Array nested ? nested : array;
                        formattedValues.AddRange(emittedValues.Cast<object>());
                    }
                    else
                    {
                        formattedValues.Add(parsedValue);
                    }
                }
                return formattedValues.ToArray();
            case "xml":
                if (content is XmlDocument existing)
                {
                    return existing;
                }
                var xml = new XmlDocument();
                xml.LoadXml(ValueData.Text(content).TrimStart('\uFEFF'));
                return xml;
            case "text":
                return content is XmlDocument document ? document.OuterXml : content is System.Collections.IDictionary ? ValueData.Json(content) : content;
            default:
                throw new ArgumentException("Unsupported format: " + format);
        }
    }

    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operationSignal = SignalGraph.Signal.Start("FormatCondenser.Invoke", item);
        try
        {
            var content = Paths.Required(item, "%.@") ?? throw new ArgumentException("Format source path resolved to null.");
            switch (activity.ToLowerInvariant())
            {
                case "json":
                case "jsonarray":
                    operationSignal.SetResult(Format(content, ValueData.String(plan, "Format", "Json")));
                    break;
                case "xml":
                    operationSignal.SetResult(Format(content, "Xml"));
                    break;
                case "text":
                    operationSignal.SetResult(Format(content, "Text"));
                    break;
                default:
                    throw new ArgumentException("Unsupported Format activity.");
            }
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", error.Message, null, error);
        }

        return operationSignal;
    }
}
