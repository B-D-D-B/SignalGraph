using System;
using System.Text.RegularExpressions;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Wrappers.Adapters;
using SovereignTrust.Foundation.Utilities.Adapters.Condenser.Token;
using ValueData = SignalGraph.ValueData;

namespace SovereignTrust.Foundation.Classes.Adapters.Condenser;
public sealed class MapCondenser : IAdapterInvoker
{
    public Conductor Conductor { get; }
    public Signal Signal { get; } = SignalGraph.Signal.Start("MapCondenser.Control");

    public MapCondenser(Conductor conductor)
    {
        Conductor = conductor;
    }

    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operationSignal = SignalGraph.Signal.Start("MapCondenser.Invoke", item);
        try
        {
            if (string.IsNullOrEmpty(activity))
            {
                if (ValueData.Truth(Paths.Read(plan, "ReturnItemSignal", false)))
                {
                    operationSignal.SetResult(item);
                }
                return operationSignal;
            }
            if (activity.Equals("Invoke", StringComparison.OrdinalIgnoreCase))
            {
                var expansionResult = TokenExpansion.Invoke(Conductor, conduction, plan, item);
                if (operationSignal.MergeSignalAndVerifyFailure(expansionResult))
                {
                    return operationSignal;
                }
                operationSignal.SetResult(expansionResult.Result);
                return operationSignal;
            }

            if (!activity.Equals("Map", StringComparison.OrdinalIgnoreCase))
            {
                operationSignal.LogMessage("Warning", "Unsupported Activity: " + activity);
                return operationSignal;
            }

            object data = item.Result;
            Signal proposalSignal = plan as Signal;
            if (proposalSignal == null)
            {
                var path = ValueData.String(plan, "Config.ProposalPath");
                if (string.IsNullOrWhiteSpace(path))
                {
                    throw new ArgumentException("Map requires a nonempty Config.ProposalPath.");
                }
                proposalSignal = Paths.Required(item, path) as Signal;
                if (Paths.TryRead(plan, "Config.DataPath", out var dataPath) && dataPath != null)
                {
                    data = Paths.Required(item, ValueData.Text(dataPath));
                }
            }

            if (proposalSignal == null || !proposalSignal.HasResult())
            {
                throw new ArgumentException("Map proposal must be a Signal with a Result.");
            }
            var content = Paths.Required(proposalSignal, "@.Content") ?? throw new ArgumentException("Map proposal Content is missing or null.");
            var mode = ValueData.String(proposalSignal, "@.CondenserMode", "Direct");
            if (mode.Equals("Template", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Source Template map expects direct Proposal.Content, unavailable on supplied Signal.");
            }
            if (!mode.Equals("Direct", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Map proposal CondenserMode is unsupported.");
            }
            var replacementType = ValueData.String(proposalSignal, "@.ReplacementType", "AtAt");
            var pattern = replacementType.ToLowerInvariant() switch
            {
                "atat" or "atatx" => @"@@\[[A-Za-z0-9._/-]+\]",
                "atatold" => @"@@[A-Za-z0-9-]+",
                "hashhash" => @"##[A-Za-z0-9_.-]+",
                _ => "(?!)"
            };
            var text = ValueData.Text(content);
            // Source discovers tags once, then replaces each tag sequentially.
            // Non-AtAt modes omit the prefix from the replacement target.
            foreach (Match match in Regex.Matches(text, pattern))
            {
                var tag = replacementType.Equals("AtAt", StringComparison.OrdinalIgnoreCase) ? match.Value : match.Value[2..];
                var key = tag.TrimStart('@', '#', '[').TrimEnd('/', ']');
                if (!Paths.TryRead(data, key, out var value))
                {
                    continue;
                }
                var rendered = value is string literal ? literal : ValueData.Json(value, true);
                text = Regex.Replace(text, Regex.Escape(tag), _ => rendered);
            }
            operationSignal.SetResult(text);
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", error.Message, null, error);
        }

        return operationSignal;
    }
}
