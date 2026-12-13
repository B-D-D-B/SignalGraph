using System;
using System.Collections;
using System.Linq;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using SignalGraph;
using SovereignTrust.Foundation.Wrappers.Logging;
using SovereignTrust.Foundation.Wrappers.Adapters;
using V = SignalGraph.ValueData;
using static SovereignTrust.Adapters.Transport.TransportValues;

namespace SovereignTrust.Adapters.Transport;

public sealed class ApplicationInsightsAdapter : IAdapterInvoker, ISignalLogSink, IDisposable
{
    readonly object loggingSync = new object();
    HttpMessageInvoker loggingTransport;
    bool ownsTransport, loggingPrepared, loggingDisposed;
    Uri loggingAddress;
    string instrumentationKey;

    // Caller-supplied transport is non-owning and must be selected before preparation.
    public HttpMessageInvoker LoggingTransport
    {
        get { lock (loggingSync) return loggingTransport; }
        set { lock (loggingSync) { if (loggingPrepared || loggingDisposed) throw new InvalidOperationException(); loggingTransport = value; } }
    }

    public bool PrepareLogging()
    {
        lock (loggingSync)
        {
            if (loggingDisposed) return false;
            if (loggingPrepared) return true;
            var addresses = Items(Get(jacket, "Addresses"));
            var key = Get(jacket, "Resource") as string;
            if (addresses.Length != 1 || addresses[0] is not string address
                || !Uri.TryCreate(address, UriKind.Absolute, out var endpoint) || endpoint.Scheme != Uri.UriSchemeHttps
                || endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0
                || string.IsNullOrWhiteSpace(key) || key.Length > 256 || key.Any(char.IsControl)) return false;
            loggingAddress = endpoint; instrumentationKey = key;
            // Resource validation/preparation performs no transport or filesystem work.
            loggingPrepared = true;
            return true;
        }
    }

    static bool ValidReceiptCounts(object raw, long sent, out long received, out long accepted)
    {
        received = accepted = 0;
        if (raw is not IDictionary || !Has(raw, "itemsReceived") || !Has(raw, "itemsAccepted")
            || !Whole(Get(raw, "itemsReceived")) || !Whole(Get(raw, "itemsAccepted"))) return false;
        try { received = Convert.ToInt64(Get(raw, "itemsReceived")); accepted = Convert.ToInt64(Get(raw, "itemsAccepted")); }
        catch (OverflowException) { return false; }
        return sent > 0 && received >= 0 && accepted >= 0 && accepted <= received && received <= sent
            && (Get(raw, "errors") == null || Get(raw, "errors") is Array);
    }

    public async ValueTask<bool> EmitBatchAsync(IReadOnlyList<SignalLogRecord> records, CancellationToken cancellationToken)
    {
        HttpMessageInvoker transport; Uri address; string key;
        lock (loggingSync)
        {
            if (!loggingPrepared || loggingDisposed || records == null || records.Count is < 1 or > 16) return false;
            if (loggingTransport == null) { loggingTransport = new HttpClient(); ownsTransport = true; }
            transport = loggingTransport; address = loggingAddress; key = instrumentationKey;
        }
        try
        {
            var envelopes = records.Select(record => new
            {
                name = "Microsoft.ApplicationInsights.Message", time = record.Timestamp.ToUniversalTime().ToString("O"), iKey = key,
                data = new { baseType = "MessageData", baseData = new { ver = 2, message = record.Message ?? "[message omitted]",
                    severityLevel = record.LevelNumber >= 5 ? 4 : record.LevelNumber >= 4 ? 3 : record.LevelNumber == 3 ? 2 : record.LevelNumber == 2 ? 1 : 0,
                    properties = new Dictionary<string, string> { ["sessionId"] = record.SessionId, ["signalId"] = record.SignalId ?? "",
                        ["signalName"] = record.SignalName ?? "", ["tags"] = record.Tags == null ? "" : string.Join(",", record.Tags),
                        ["scopeDepth"] = record.ScopeDepth.ToString(System.Globalization.CultureInfo.InvariantCulture), ["exceptionType"] = record.ExceptionType ?? "" } } }
            }).ToArray();
            using var request = new HttpRequestMessage(HttpMethod.Post, address)
            { Content = new StringContent(JsonSerializer.Serialize(envelopes), Encoding.UTF8, "application/json") };
            using var response = transport is HttpClient client
                ? await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false)
                : await transport.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return false;
            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var buffer = new byte[16385]; int length = 0;
            while (length < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
                if (read == 0) break; length += read;
            }
            if (length > 16384) return false;
            var receipt = V.Parse(Encoding.UTF8.GetString(buffer, 0, length));
            return ValidReceiptCounts(receipt, records.Count, out var received, out var accepted)
                && received == records.Count && accepted == records.Count
                && (Get(receipt, "errors") is not Array errors || errors.Length == 0);
        }
        catch { return false; }
    }

    public void Dispose()
    {
        lock (loggingSync) { if (loggingDisposed) return; loggingDisposed = true; if (ownsTransport) loggingTransport?.Dispose(); }
    }
    readonly MappedTransportInvocation mapped;
    readonly CondenserTransportInvocation condenser;
    object jacket;
    public Signal Signal { get; } = SignalGraph.Signal.Start("Satellite_AzureApplicationInsights");
    public ApplicationInsightsAdapter(MappedTransportInvocation mapped, CondenserTransportInvocation condenser)
    {
        this.mapped = mapped;
        this.condenser = condenser;
    }
    public Signal Construct(object configuration)
    {
        var operation = SignalGraph.Signal.Start("Satellite_AzureApplicationInsights.Construct");
        try
        {
            jacket = TransportResourceRoutes.Normalize(configuration, "AzureApplicationInsights");
            Attach(Signal, jacket);
            operation.LogMessage("Information", "Satellite_AzureApplicationInsights constructed successfully with provided jacket.");
        }
        catch (Exception error) { Fail(operation, "Telemetry jacket is invalid. " + error.Message); }
        return operation;
    }
    static bool Whole(object value) => value is byte or sbyte or short or ushort or int or uint or long or ulong;
    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operation = SignalGraph.Signal.Start("Satellite_AzureApplicationInsights.Invoke:" + slot + "." + activity, conduction);
        try
        {
            if (conduction == null)
            {
                return Fail(operation, "Null ConductionSignal passed to Satellite_AzureApplicationInsights.Invoke()");
            }
            if (string.IsNullOrEmpty(activity))
            {
                return Warn(operation, "No Activity provided to Satellite_AzureApplicationInsights.Invoke()");
            }
            var config = Get(plan, "Config");
            if (!V.Truth(config))
            {
                Warn(operation, "StorageNetwork Config not found on Plan.Config (no fallback enabled).");
            }
            switch (activity.ToLowerInvariant())
            {
                case "emitsignalfull":
                    foreach (var entry in item.Entries)
                    {
                        entry.AddTag("Skip");
                    }
                    break;
                case "emitentries":
                case "emitsignal":
                    var key = "TelemetryHandled_" + activity;
                    var graph = item.GetPointer() as Graph;
                    if (graph == null)
                    {
                        return Fail(operation, "Telemetry emission requires an item graph.");
                    }
                    if (graph.Grid.Contains(key) && Merge(operation, graph.UnRegisterSignal(key)))
                    {
                        return operation;
                    }
                    var token = Read(Signal, "%.@.PlanTokens." + activity);
                    var tokenSignal = SignalGraph.Signal.Start("Resolve-PathFromDictionary");
                    tokenSignal.SetResult(token);
                    if (condenser == null)
                    {
                        throw new InvalidOperationException("Condenser invocation is unavailable.");
                    }
                    var cached = condenser("Token", "Parse", conduction, D("Key", token), tokenSignal);
                    if (Merge(operation, cached))
                    {
                        return operation;
                    }
                    var completed = condenser("Conduction", "ST", conduction, Clone(cached.GetResult()), item);
                    var failed = Merge(operation, completed);
                    var handled = Read(item, "*.#." + key + ".@");
                    if (handled != null && Get(handled, "Result") is bool)
                    {
                        operation.SetResult(handled);
                    }
                    if (!operation.HasResult() && !failed)
                    {
                        Fail(operation, "Missing handled telemetry result at " + key + ".");
                    }
                    if (failed)
                    {
                        return operation;
                    }
                    break;
                case "sendmessage":
                    var bodySignal = Send(mapped, "Token.Memory", "Get", conduction, D("Path", Get(plan, "Path")), item);
                    if (Merge(operation, bodySignal) || !bodySignal.HasResult())
                    {
                        if (!operation.Failure())
                        {
                            Fail(operation, "Telemetry body is missing.");
                        }
                        return operation;
                    }
                    if (bodySignal.GetResult() is not string body || string.IsNullOrWhiteSpace(body))
                    {
                        return Fail(operation, "Telemetry body must be nonempty JSON text.");
                    }
                    int count;
                    try
                    {
                        using var document = JsonDocument.Parse(body);
                        var root = document.RootElement;
                        if (root.ValueKind == JsonValueKind.Object)
                        {
                            count = 1;
                        }
                        else if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 && root.EnumerateArray().All(v => v.ValueKind == JsonValueKind.Object))
                        {
                            count = root.GetArrayLength();
                        }
                        else
                        {
                            return Fail(operation, "Telemetry body must contain an object or a nonempty array of objects.");
                        }
                    }
                    catch (JsonException) { return Fail(operation, "Telemetry body is not valid JSON."); }
                    var countKey = S(config, "CountKey");
                    if (string.IsNullOrWhiteSpace(countKey) || item.GetPointer() == null)
                    {
                        return Fail(operation, "Telemetry CountKey and item graph are required.");
                    }
                    if (Merge(operation, ((Graph)item.GetPointer()).RegisterResultAsSignal(countKey, count)))
                    {
                        return operation;
                    }
                    var sent = Send(mapped, "Condenser.Rest", "Post", conduction, Plan(D("Body", body, "Method", "Post", "SkipBearerToken", true, "Uri", Get(jacket, "Addresses"))), item);
                    if (Merge(operation, sent))
                    {
                        return operation;
                    }
                    operation.SetResult(sent.GetResult());
                    break;
                case "handleresponse":
                    var raw = Get(config, "RawResponse");
                    var sentValue = Get(config, "ItemsSent");
                    var handledKey = S(config, "HandledResultKey");
                    if (raw == null || sentValue == null || string.IsNullOrWhiteSpace(handledKey) || item.GetPointer() == null)
                    {
                        return Fail(operation, "HandleResponse requires a receipt, sent count, handled key and item graph.");
                    }
                    if (raw is string text)
                    {
                        try
                        {
                            raw = V.Parse(text);
                        }
                        catch { return Fail(operation, "HandleResponse receipt is not valid JSON."); }
                    }
                    if (raw is not IDictionary)
                    {
                        return Fail(operation, "HandleResponse receipt must be an object.");
                    }
                    if (!Has(raw, "itemsReceived") || !Has(raw, "itemsAccepted"))
                    {
                        return Fail(operation, "HandleResponse receipt lacks required counts.");
                    }
                    var receivedValue = Get(raw, "itemsReceived");
                    var acceptedValue = Get(raw, "itemsAccepted");
                    if (!Whole(sentValue) || !Whole(receivedValue) || !Whole(acceptedValue))
                    {
                        return Fail(operation, "HandleResponse counts must be whole nonnegative integers.");
                    }
                    long sentCount, received, accepted;
                    try
                    {
                        sentCount = Convert.ToInt64(sentValue);
                        received = Convert.ToInt64(receivedValue);
                        accepted = Convert.ToInt64(acceptedValue);
                    }
                    catch (OverflowException) { return Fail(operation, "HandleResponse count exceeds supported range."); }
                    var errors = Get(raw, "errors");
                    if (!ValidReceiptCounts(raw, sentCount, out received, out accepted))
                    {
                        return Fail(operation, "HandleResponse receipt counts or errors are invalid.");
                    }
                    var result = D("ItemsReceived", received, "ItemsAccepted", accepted, "Result", accepted == sentCount);
                    if (Merge(operation, ((Graph)item.GetPointer()).RegisterResultAsSignal(handledKey, result)))
                    {
                        return operation;
                    }
                    operation.SetResult(result);
                    if (errors is Array array)
                    {
                        int index = 0;
                        foreach (var error in array)
                        {
                            Fail(operation, "Application Insights error[" + index++ + "]: code=" + S(error, "code") + " message=" + S(error, "message"));
                        }
                    }
                    break;
                default:
                    Warn(operation, "Unsupported Activity: " + activity);
                    operation.LogMessage("Information", " " + slot + "." + activity + " succeeded.");
                    break;
            }
        }
        catch (Exception error) { Fail(operation, "🔥 Exception in Satellite_AzureApplicationInsights.Invoke: " + error.Message); }
        return operation;
    }
}
