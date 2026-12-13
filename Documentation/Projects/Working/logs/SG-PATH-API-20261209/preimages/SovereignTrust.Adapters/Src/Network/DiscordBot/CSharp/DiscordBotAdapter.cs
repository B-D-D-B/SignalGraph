using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SignalGraph;
using SovereignTrust.Foundation.Wrappers.Adapters;
using V = SignalGraph.ValueData;
using static SovereignTrust.Adapters.Transport.TransportValues;

namespace SovereignTrust.Adapters.Transport;

public sealed class DiscordBotAdapter : IAdapterInvoker
{
    readonly MappedTransportInvocation mapped;
    object jacket;
    public Signal Signal { get; } = SignalGraph.Signal.Start("Network_DiscordBot");
    public DiscordBotAdapter(MappedTransportInvocation mapped)
    {
        this.mapped = mapped;
    }
    public Signal Construct(object configuration)
    {
        var operation = SignalGraph.Signal.Start("Network_DiscordBot.Construct");
        if (configuration == null)
        {
            return Fail(operation, "Cannot construct Network_DiscordBot — provided dictionary is null.");
        }
        jacket = configuration;
        Attach(Signal, jacket);
        operation.LogMessage("Information", "Network_DiscordBot constructed successfully with provided jacket.");
        return operation;
    }
    public string[] SplitContent(string content, int maxLength)
    {
        if (string.IsNullOrEmpty(content))
        {
            return new[] { "" };
        }
        if (maxLength <= 0)
        {
            throw new ArgumentException("MaxLength must be greater than zero.");
        }
        var result = new List<string>();
        for (int offset = 0; offset < content.Length; offset += maxLength)
        {
            result.Add(content.Substring(offset, Math.Min(maxLength, content.Length - offset)));
        }
        return result.ToArray();
    }
    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operation = SignalGraph.Signal.Start("Network_DiscordBot.Invoke:" + slot + "." + activity, conduction);
        try
        {
            if (conduction == null)
            {
                return Fail(operation, "Null ConductionSignal passed to Network_DiscordBot.Invoke()");
            }
            if (string.IsNullOrEmpty(activity))
            {
                return Warn(operation, "No Activity provided to Network_DiscordBot.Invoke()");
            }
            var config = Get(plan, "Config");
            if (!V.Truth(config))
            {
                Warn(operation, "StorageNetwork Config not found on Plan.Config (no fallback enabled).");
            }
            var headers = D("Authorization", "Bot " + S(jacket, "Resource"), "User-Agent", "DiscordBot (https://sda.studio, 1.0) PowerShell/7");
            var messagesUri = Text(Get(jacket, "Addresses")) + "/channels/" + Text(Read(item, "@.Id")) + "/messages";
            switch (activity.ToLowerInvariant())
            {
                case "sendmessage":
                case "sendfile":
                    var responses = new List<object>();
                    foreach (var chunk in activity.Equals("SendFile", StringComparison.OrdinalIgnoreCase) ? new[] { Text(Get(config, "Content")) } : SplitContent(Text(Get(config, "Content")), 2000))
                    {
                        var requestConfig = D("Method", "Post", "Headers", headers, "SkipBearerToken", true, "Uri", messagesUri);
                        if (activity.Equals("SendFile", StringComparison.OrdinalIgnoreCase))
                        {
                            var path = Get(config, "FullPath");
                            requestConfig["AttachmentPath"] = path;
                            requestConfig["Form"] = D("payload_json", Json(D("Content", chunk)), "files[0]", path);
                        }
                        else
                        {
                            requestConfig["Body"] = Json(D("content", chunk));
                        }
                        var response = Send(mapped, "Condenser.Rest", "Post", conduction, Plan(requestConfig), item);
                        if (Merge(operation, response))
                        {
                            return operation;
                        }
                        Append(responses, response.GetResult());
                    }
                    operation.SetResult(responses.ToArray());
                    break;
                case "readbatch":
                    var pollUntilResponse = V.Truth(Get(config, "PollUntilResponse", false));
                    var pollingDelayMilliseconds = Int(Get(config, "PollingDelayMS", 5000));
                    var messageLimit = Get(config, "MessageLimit", 10);
                    var replyPath = Get(plan, "Path");
                    while (true)
                    {
                        var response = Send(mapped, "Condenser.Rest", "Post", conduction, Plan(D("Method", "Get", "Headers", headers, "SkipBearerToken", true, "Uri", messagesUri + "?limit=" + Text(messageLimit))), item);
                        if (Merge(operation, response))
                        {
                            return operation;
                        }
                        if (replyPath != null)
                        {
                            var priorMessageIds = Items(Read(item, Text(replyPath))).Select(v => Get(v, "id")).ToArray();
                            foreach (var message in Items(response.GetResult()))
                            {
                                if (Paths.TryRead(message, "message_reference.message_id", out var referencedMessageId) && priorMessageIds.Any(id => string.Equals(Text(id), Text(referencedMessageId), StringComparison.OrdinalIgnoreCase)))
                                {
                                    operation.SetResult(message);
                                    return operation;
                                }
                            }
                        }
                        if (pollUntilResponse)
                        {
                            Thread.Sleep(pollingDelayMilliseconds);
                        }
                        operation.SetResult(response.GetResult());
                        if (!pollUntilResponse)
                        {
                            break;
                        }
                    }
                    break;
                case "handlemessage":
                    if (Paths.TryRead(item, S(plan, "Path"), out var value) && value != null)
                    {
                        operation.SetResult(value);
                    }
                    break;
                default:
                    Warn(operation, "Unsupported Activity: " + activity);
                    break;
            }
        }
        catch (Exception error) { Fail(operation, "🔥 Exception in Network_DiscordBot.Invoke: " + error.Message); }
        return operation;
    }
}
