using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using SignalGraph;
using SovereignTrust.Foundation.Wrappers.Adapters;
using V = SignalGraph.ValueData;
using static SovereignTrust.Adapters.Transport.TransportValues;

namespace SovereignTrust.Adapters.Transport;

public sealed class StorageQueueAdapter : IAdapterInvoker
{
    readonly MappedTransportInvocation mapped;
    object jacket;
    public Signal Signal { get; } = SignalGraph.Signal.Start("Queue_AzureStorageQueue");
    public StorageQueueAdapter(MappedTransportInvocation mapped)
    {
        this.mapped = mapped;
    }
    public Signal Construct(object configuration)
    {
        var operation = SignalGraph.Signal.Start("Queue_AzureStorageQueue.Construct");
        try
        {
            jacket = TransportResourceRoutes.Normalize(configuration, "AzureStorageQueue");
            Attach(Signal, jacket);
            operation.LogMessage("Information", "Queue_AzureStorageQueue constructed successfully with provided jacket.");
        }
        catch (Exception error) { Fail(operation, "Queue jacket is invalid. " + error.Message); }
        return operation;
    }
    public object ConvertKvpBlockToObject(string block)
    {
        block ??= "";
        var values = new OrderedDictionary(StringComparer.OrdinalIgnoreCase);
        int position = 0;
        while (position < block.Length)
        {
            while (position < block.Length && (char.IsWhiteSpace(block[position]) || block[position] == ','))
            {
                position++;
            }
            if (position >= block.Length)
            {
                break;
            }
            bool hasLeadingDash = block[position] == '-';
            if (hasLeadingDash)
            {
                position++;
            }
            int start = position;
            while (position < block.Length && Regex.IsMatch(block[position].ToString(), "[A-Za-z0-9_.-]"))
            {
                position++;
            }
            if (position == start)
            {
                throw new ArgumentException("Invalid filter parameter near '" + block[position..] + "'.");
            }
            string key = block[start..position];
            bool hasSeparatorWhitespace = false;
            while (position < block.Length && char.IsWhiteSpace(block[position]))
            {
                hasSeparatorWhitespace = true;
                position++;
            }
            if (position < block.Length && block[position] == '=')
            {
                position++;
            }
            else if (!hasLeadingDash || !hasSeparatorWhitespace)
            {
                throw new ArgumentException("Filter parameter '" + key + "' must use '" + key + "=value' or '-" + key + " value' syntax.");
            }
            while (position < block.Length && char.IsWhiteSpace(block[position]))
            {
                position++;
            }
            if (position >= block.Length)
            {
                throw new ArgumentException("Filter parameter '" + key + "' does not have a value.");
            }
            string value;
            if (block[position] is '\'' or '"')
            {
                char quote = block[position++];
                var builder = new StringBuilder();
                bool closed = false;
                while (position < block.Length)
                {
                    char character = block[position];
                    if (character == quote)
                    {
                        if (position + 1 < block.Length && block[position + 1] == quote)
                        {
                            builder.Append(quote);
                            position += 2;
                            continue;
                        }
                        closed = true;
                        position++;
                        break;
                    }
                    builder.Append(character);
                    position++;
                }
                if (!closed)
                {
                    throw new ArgumentException("Filter parameter '" + key + "' has an unterminated quoted value.");
                }
                value = builder.ToString();
            }
            else
            {
                start = position;
                while (position < block.Length)
                {
                    if (block[position] == ',')
                    {
                        break;
                    }
                    if (char.IsWhiteSpace(block[position]))
                    {
                        int next = position;
                        while (next < block.Length && char.IsWhiteSpace(block[next]))
                        {
                            next++;
                        }
                        if (next < block.Length && block[next] == '-')
                        {
                            break;
                        }
                    }
                    position++;
                }
                value = block[start..position].Trim();
            }
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("Filter parameter '" + key + "' does not have a value.");
            }
            values[key] = value;
        }
        var result = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in values)
        {
            result.Add((string)entry.Key, entry.Value);
        }
        return result;
    }
    public object ParsePathWithOptionalFilter(string path)
    {
        path = (path ?? "").Trim();
        var match = Regex.Match(path, @"^(?<name>[^\[\]]+)\[(?<kvp>[^\]]*)\]$", RegexOptions.IgnoreCase);
        if (!match.Success)
        {
            match = Regex.Match(path, @"^(?<name>[^()]+)\((?<kvp>[^)]*)\)$", RegexOptions.IgnoreCase);
        }
        if (!match.Success)
        {
            match = Regex.Match(path, @"^(?<name>\S+)\s+(?<kvp>(?:-[A-Za-z0-9_.-]+(?:\s+|=)|[A-Za-z0-9_.-]+\s*=).+)$", RegexOptions.IgnoreCase);
        }
        return match.Success ? D("Path", match.Groups["name"].Value.Trim(), "Filters", new[] { ConvertKvpBlockToObject(match.Groups["kvp"].Value) }) : D("Path", path, "Filters", Array.Empty<object>());
    }
    static XmlDocument Xml(object response)
    {
        if (response is XmlDocument document)
        {
            return document;
        }
        if (response is XmlElement element)
        {
            return element.OwnerDocument;
        }
        if (response is string text)
        {
            if (text.Length > 0 && text[0] == '\uFEFF')
            {
                text = text[1..];
            }
            var result = new XmlDocument();
            result.LoadXml(text);
            return result;
        }
        throw new ArgumentException("Unsupported Queue XML response type: " + response?.GetType().FullName);
    }
    object RestPlan(object plan, string method = null, string suffix = "", string query = null)
    {
        var clone = Clone(plan);
        var addresses = V.Items(Get(jacket, "Addresses"));
        if (addresses.Length != 1 || addresses[0] is not string address || string.IsNullOrWhiteSpace(address))
            throw new ArgumentException("Queue requires one configured address.");
        Paths.Write(clone, "Config.Uri", address + "/" + S(jacket, "Resource") + suffix);
        Paths.Write(clone, "Config.Host", "https://storage.azure.com/");
        Paths.Write(clone, "Config.CacheAccessToken", true);
        if (method != null)
        {
            Paths.Write(clone, "Config.Method", method);
        }
        if (query != null)
        {
            Paths.Write(clone, "Config.QueryString", query);
        }
        return clone;
    }
    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operation = SignalGraph.Signal.Start("Queue_AzureStorageQueue.Invoke:" + slot + "." + activity, item);
        try
        {
            if (conduction == null)
            {
                return Fail(operation, "❌ Null ConductionSignal passed to Queue_AzureStorageQueue.Invoke()");
            }
            operation.SetJacket(conduction);
            if (string.IsNullOrEmpty(activity))
            {
                return Warn(operation, "No Activity provided to Queue_AzureStorageQueue.Invoke()");
            }
            var config = Get(plan, "Config");
            if (!V.Truth(config))
            {
                Warn(operation, "StorageQueue Config not found on Plan.Config (no fallback enabled).");
            }
            switch (activity.ToLowerInvariant())
            {
                case "peekbatch":
                    return Invoke(slot, "ReadBatch", conduction, plan, item);
                case "readbatch":
                    var depth = Int(Get(config, "PeekDepth", 1));
                    var visibility = Int(Get(plan, "Visibilitytimeout", 10));
                    if (depth < 1 || depth > 32 || visibility < 1)
                    {
                        return Fail(operation, "Invalid ReadBatch depth or visibility timeout.");
                    }
                    var read = RestPlan(plan);
                    Paths.Write(read, "Config.Querystring", "?numofmessages=" + depth + "&visibilitytimeout=" + visibility);
                    var response = Send(mapped, "Condenser.Rest", "Get", conduction, read, item);
                    if (Merge(operation, response))
                    {
                        return operation;
                    }
                    if (!response.HasResult())
                    {
                        return Fail(operation, "ReadBatch returned no XML response.");
                    }
                    XmlDocument xml;
                    try
                    {
                        xml = Xml(response.GetResult());
                    }
                    catch (Exception error) { return Fail(operation, "ReadBatch response is not valid XML: " + error.Message); }
                    var root = xml.SelectSingleNode("/QueueMessagesList");
                    if (root == null)
                    {
                        return Fail(operation, "ReadBatch response is not a QueueMessagesList.");
                    }
                    var messages = new List<object>();
                    foreach (XmlNode node in root.SelectNodes("QueueMessage"))
                    {
                        var id = node.SelectSingleNode("MessageId")?.InnerText ?? "";
                        var receipt = node.SelectSingleNode("PopReceipt")?.InnerText ?? "";
                        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(receipt))
                        {
                            return Fail(operation, "ReadBatch message identity is incomplete.");
                        }
                        messages.Add(D("MessageId", id, "PopReceipt", receipt, "MessageText", node.SelectSingleNode("MessageText")?.InnerText ?? ""));
                    }
                    operation.SetResult(messages.ToArray());
                    break;
                case "writeitem":
                    var content = Get(config, "MessageText");
                    string messageText;
                    if (content is Hashtable)
                    {
                        messageText = Json(content);
                    }
                    else
                    {
                        messageText = Text(content);
                        if (string.IsNullOrWhiteSpace(messageText))
                        {
                            return Fail(operation, "WriteItem requires Config.MessageText.");
                        }
                    }
                    var write = RestPlan(plan, "Post");
                    Paths.Write(write, "Config.ContentType", "application/xml; charset=utf-8");
                    Paths.Write(write, "Config.Body", "<QueueMessage><MessageText>" + Convert.ToBase64String(Encoding.UTF8.GetBytes(messageText)) + "</MessageText></QueueMessage>");
                    var written = Send(mapped, "Condenser.Rest", "Post", conduction, write, item);
                    if (Merge(operation, written))
                    {
                        return operation;
                    }
                    if (!written.HasResult())
                    {
                        return Fail(operation, "WriteItem returned no response.");
                    }
                    XmlDocument created;
                    try
                    {
                        created = Xml(written.GetResult());
                    }
                    catch (Exception error) { return Fail(operation, "WriteItem response is not valid XML: " + error.Message); }
                    var message = created.SelectSingleNode("/QueueMessagesList/QueueMessage");
                    if (message?.SelectSingleNode("MessageId") == null || message.SelectSingleNode("PopReceipt") == null)
                    {
                        return Fail(operation, "WriteItem response did not contain message identity.");
                    }
                    var messageId = message.SelectSingleNode("MessageId").InnerText;
                    var pop = message.SelectSingleNode("PopReceipt").InnerText;
                    if (string.IsNullOrWhiteSpace(messageId) || string.IsNullOrWhiteSpace(pop))
                    {
                        return Fail(operation, "WriteItem response message identity is empty.");
                    }
                    operation.SetResult(D("MessageId", messageId, "PopReceipt", pop));
                    break;
                case "ackitem":
                    var idValue = Has(config, "MessageId") ? Get(config, "MessageId") : Read(item, "%.@.MessageId");
                    var receiptValue = Has(config, "PopReceipt") ? Get(config, "PopReceipt") : Read(item, "%.@.PopReceipt");
                    var idText = Text(idValue);
                    var receiptText = Text(receiptValue);
                    if (string.IsNullOrWhiteSpace(idText) || string.IsNullOrWhiteSpace(receiptText))
                    {
                        return Fail(operation, "AckItem requires MessageId and PopReceipt.");
                    }
                    var ack = Send(mapped, "Condenser.Rest", "Delete", conduction, RestPlan(plan, "Delete", "/" + idText, "?popreceipt=" + Uri.EscapeDataString(receiptText)), item);
                    if (Merge(operation, ack))
                    {
                        return operation;
                    }
                    operation.SetResult(true);
                    break;
                case "deferitem":
                    var msg = item?.HasResult() == true ? item.GetResult() : null;
                    if (!V.Truth(msg))
                    {
                        Warn(operation, "DeferItem requires ItemSignal.Result to be the message object.");
                    }
                    else if (!Has(msg, "MessageId") || !Has(msg, "PopReceipt"))
                    {
                        Warn(operation, "DeferItem requires MessageId + PopReceipt on message.");
                    }
                    else
                    {
                        Warn(operation, "DeferItem not implemented yet (wire to Update-StorageQueueVisibilityApi).");
                    }
                    operation.LogMessage("Information", " " + slot + "." + activity + " succeeded.");
                    break;
                case "handlemessage":
                    Handle(operation, slot, conduction, plan, item, config);
                    break;
                default:
                    Warn(operation, "Unsupported Activity: " + activity);
                    operation.LogMessage("Information", " " + slot + "." + activity + " succeeded.");
                    break;
            }
        }
        catch (Exception error) { Fail(operation, "🔥 Exception in Queue_AzureStorageQueue.Invoke: " + error.Message); }
        return operation;
    }
    void Handle(Signal op, string slot, Signal conduction, object plan, Signal item, object config)
    {
        bool detail = false;
        if (Has(config, "ResultDetail"))
        {
            if (Get(config, "ResultDetail") is not bool b)
            {
                Fail(op, "Config.ResultDetail must be a native Boolean for HandleMessage.");
                return;
            }
            detail = b;
        }
        var raw = Read(item, "%.@.MessageText");
        if (string.IsNullOrWhiteSpace(Text(raw)))
        {
            raw = Get(config, "MessageText");
        }
        if (raw == null)
        {
            Fail(op, "HandleMessage requires message text in the item jacket or Config.MessageText.");
            return;
        }
        var text = Text(raw).Trim();
        var decoded = text;
        try
        {
            var bytes = Convert.FromBase64String(text);
            if (Convert.ToBase64String(bytes).TrimEnd('=').Equals(text.TrimEnd('='), StringComparison.OrdinalIgnoreCase))
            {
                decoded = Encoding.UTF8.GetString(bytes);
            }
        }
        catch (FormatException) { }
        var message = V.Parse(WebUtility.HtmlDecode(decoded));
        var route = Text(Read(message, "@.data.options.0.name"));
        var reply = Text(Read(message, "@.data.options.0.value"));
        var channel = Text(Read(message, "@.channel.id"));
        if (detail && (!route.Equals("path", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(channel) || string.IsNullOrWhiteSpace(reply)))
        {
            Fail(op, "ResultDetail requires a path route with channel ID and reply path before session effects.");
            return;
        }
        var parts = reply.Split('.');
        if (detail && (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1])))
        {
            Fail(op, "ResultDetail requires a container and resource in the path reply before session effects.");
            return;
        }
        if (!detail)
        {
            op.SetResult(message);
        }
        if (string.IsNullOrEmpty(route))
        {
            return;
        }
        var sessionPlan = D("Adapter", "Session.System", "Path", "*.#." + channel, "Activity", "RequestOrRegister");
        var sessionItem = SignalGraph.Signal.Start("Queue_AzureStorageQueue.HandleItem." + item.Name, item);
        sessionItem.SetJacketResult(D("Id", channel, "Name", channel, "Title", Read(message, "@.channel.id -SignalLevel Warning"), "User", D("Id", Read(message, "@.member.user.id"), "Title", Read(message, "@.member.user.global_name"), "Name", Read(message, "@.member.user.username"))));
        var session = Send(mapped, "Session.System", "RequestOrRegister", conduction, sessionPlan, sessionItem);
        if (!route.Equals("path", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        if (Merge(op, session) || !session.HasResult())
        {
            Fail(op, "HandleMessage path could not resolve a session.");
            return;
        }
        var nativeSession = session.GetResult(true);
        if (nativeSession == null)
        {
            Fail(op, "HandleMessage path returned an unusable session.");
            return;
        }
        if (!string.Equals(S(nativeSession, "Id"), channel, StringComparison.Ordinal))
        {
            Fail(op, "HandleMessage path session identity did not match the channel.");
            return;
        }
        var mapping = D("Adapter", "Storage.Content", "Format", "Json", "Activity", "Read", "Key", "Plan", "HydrationPlan", "@", "Path", null, "Container", parts[0], "Resource", parts[1] + ".Json");
        object value = null;
        if (parts.Length > 2)
        {
            var parsed = ParsePathWithOptionalFilter(string.Join(".", parts.Skip(2)));
            mapping["Path"] = Get(parsed, "Path");
            var filters = Items(Get(parsed, "Filters"));
            if (filters.Length > 0)
            {
                value = filters[0];
            }
        }
        var sent = SignalGraph.Signal.Start("Queue_AzureStorageQueue.HandleItem." + item.Name, item);
        sent.SetJacketResult(value);
        if (V.Truth(value))
        {
            if (Merge(op, Mutations.AddPathToDictionary(sent, "*.#.Data", value)))
            {
                return;
            }
            if (Merge(op, Mutations.AddPathToDictionary(session, "*.#.Data", value)))
            {
                return;
            }
        }
        if (Merge(op, Mutations.AddPathToDictionary(sent, "*.#.Session", session)))
        {
            return;
        }
        var loaded = Send(mapped, "Condenser.Memory", "Generate", conduction, D("Steps", new object[] { mapping }), sent);
        if (Merge(op, loaded))
        {
            Fail(op, "HandleMessage path plan load failed.");
            return;
        }
        var selected = Read(sent, "*.#.Plan");
        if (selected is Signal selectedSignal)
        {
            selected = selectedSignal.GetResult(true);
        }
        if (selected == null || selected is string)
        {
            Fail(op, "HandleMessage path produced an unusable plan.");
            return;
        }
        if (string.IsNullOrWhiteSpace(S(selected, "Name")) || Get(selected, "Phases") is not IEnumerable || Get(selected, "Phases") is string)
        {
            Fail(op, "HandleMessage path plan lacks usable Name and Phases.");
            return;
        }
        var complete = Send(mapped, "Conduction.System", "Invoke", conduction, selected, session);
        if (Merge(op, complete))
        {
            Fail(op, "HandleMessage path conduction failed.");
            return;
        }
        if (detail)
        {
            op.SetResult(D("Route", "path", "SessionResolved", true, "PlanLoaded", true, "ConductionCompleted", true));
        }
    }
}
