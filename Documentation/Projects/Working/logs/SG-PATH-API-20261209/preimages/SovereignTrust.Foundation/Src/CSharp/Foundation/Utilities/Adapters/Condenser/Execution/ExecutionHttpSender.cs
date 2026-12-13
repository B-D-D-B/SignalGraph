#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SovereignTrust.Foundation.Utilities.Adapters.Condenser.Execution;

internal sealed class ExecutionHttpRequest
{
    internal string Method { get; }
    internal Uri Uri { get; }
    readonly byte[]? body;
    internal IReadOnlyDictionary<string, string> Headers { get; }
    internal string? ContentType { get; }
    internal byte[]? CopyBody() => body == null ? null : (byte[])body.Clone();
    internal ExecutionHttpRequest(string method, Uri uri, object? body = null, IReadOnlyDictionary<string, string>? headers = null,
        string? contentType = null, bool form = false, bool sourcePath = false, bool targetPath = false, bool streaming = false)
    {
        Method = method.ToUpperInvariant();
        if (Method is not ("GET" or "HEAD" or "POST") || form || sourcePath || targetPath || streaming ||
            (Method == "POST" && body is not (string or byte[])) || (Method != "POST" && body != null))
        {
            throw new ArgumentException("InvalidPolicy: unsupported delegated HTTP request mode.");
        }
        if (!uri.IsAbsoluteUri || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
        {
            throw new ArgumentException("InvalidService: HTTP URI is invalid.");
        }
        Uri = uri;
        this.body = body is string text ? Encoding.UTF8.GetBytes(text) : body is byte[] bytes ? (byte[])bytes.Clone() : null;
        Headers = new ReadOnlyDictionary<string, string>(headers == null ? new Dictionary<string, string>() : new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase));
        ContentType = contentType;
    }
}

internal sealed record ExecutionHttpResponse(int Status, IReadOnlyDictionary<string, string> Headers, byte[] Body);

internal static class ExecutionHttpSender
{
    internal static Func<ExecutionHttpRequest, CancellationToken, Func<Task<ExecutionHttpResponse>>, Task<ExecutionHttpResponse>>? TestTransport = null;
    internal static ExecutionAttemptOutcome Send(ExecutionHttpRequest prepared, ExecutionContext context, CancellationToken cancellation,
        Func<ExecutionHttpResponse, ExecutionAttemptOutcome>? trustedClassifier = null)
    {
        context.AssertOwner();
        var testTransport = TestTransport;
        Task<ExecutionHttpResponse> transportTask = testTransport == null ? SendOnceAsync(prepared, cancellation) : testTransport(prepared, cancellation, () => SendOnceAsync(prepared, cancellation));
        // Waiting remains on the owner thread; all internal awaits below opt out of a synchronization context.
        try
        {
            bool completedWithinBudget;
            try
            {
                completedWithinBudget = transportTask.Wait(context.RemainingTotalMs());
            }
            catch (AggregateException)
            {
                completedWithinBudget = true;
            }
            if (!completedWithinBudget)
            {
                context.RequestCancellation();
                if (transportTask.IsCompleted)
                {
                    return Terminal(transportTask, context, trustedClassifier);
                }
                return new ExecutionAttemptOutcome(ExecutionDisposition.Unknown, cleanupComplete: false, cancellationAcknowledged: false, pendingTermination: transportTask, providerCode: "TransportTerminationUnacknowledged");
            }
            return Terminal(transportTask, context, trustedClassifier);
        }
        catch (OperationCanceledException error)
        {
            return new ExecutionAttemptOutcome(ExecutionDisposition.Unknown, error: error, providerCode: "TransportCancelled");
        }
        catch (Exception error)
        {
            // A failed POST may have been accepted. No transport exception itself permits replay.
            return new ExecutionAttemptOutcome(ExecutionDisposition.Unknown, error: error, providerCode: "TransportFailure");
        }
    }

    static ExecutionAttemptOutcome Terminal(Task<ExecutionHttpResponse> task, ExecutionContext context, Func<ExecutionHttpResponse, ExecutionAttemptOutcome>? classifier)
    {
        var response = task.GetAwaiter().GetResult();
        context.AssertOwner();
        // Default production binding is TerminalOnly: no status code grants replay authority.
        return classifier != null ? classifier(response) : new ExecutionAttemptOutcome(
            response.Status is >= 200 and <= 299 ? ExecutionDisposition.Succeeded : ExecutionDisposition.TerminalFailure,
            result: response.Status is >= 200 and <= 299 ? response : null, status: response.Status);
    }

    static async Task<ExecutionHttpResponse> SendOnceAsync(ExecutionHttpRequest prepared, CancellationToken cancellation)
    {
        // A fresh, nonredirecting HTTP/1.1 connection avoids inherited retry/auth/redirect owners.
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, Credentials = null, AutomaticDecompression = DecompressionMethods.None };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(new HttpMethod(prepared.Method), prepared.Uri) { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
        request.Headers.ConnectionClose = true;
        if (prepared.CopyBody() is { } bytes)
        {
            request.Content = new ByteArrayContent(bytes);
        }
        foreach (var header in prepared.Headers)
        {
            if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value) && request.Content != null)
            {
                request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }
        if (request.Content != null && prepared.ContentType != null)
        {
            request.Content.Headers.Remove("Content-Type");
            request.Content.Headers.TryAddWithoutValidation("Content-Type", prepared.ContentType);
        }
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        byte[] body = await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in response.Headers)
        {
            headers[header.Key] = string.Join(",", header.Value);
        }
        foreach (var header in response.Content.Headers)
        {
            headers[header.Key] = string.Join(",", header.Value);
        }
        return new ExecutionHttpResponse((int)response.StatusCode, new ReadOnlyDictionary<string, string>(headers), body);
    }

    internal static TimeSpan? ParseRetryAfter(string? text, DateTimeOffset utcNow, out string? diagnostic)
    {
        diagnostic = null;
        if (text == null)
        {
            return null;
        }
        text = text.Trim();
        bool isDeltaSeconds = text.Length != 0;
        foreach (char character in text)
        {
            if (character < '0' || character > '9')
            {
                isDeltaSeconds = false;
                break;
            }
        }
        if (isDeltaSeconds)
        {
            // Arbitrarily large valid delta-seconds remain an excessive lower bound, never a malformed value that permits early replay.
            if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds) || seconds > TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerSecond)
            {
                return TimeSpan.MaxValue;
            }
            return TimeSpan.FromTicks(seconds * TimeSpan.TicksPerSecond);
        }
        if (DateTimeOffset.TryParseExact(text, "r", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) && date >= utcNow)
        {
            return date - utcNow;
        }
        diagnostic = "InvalidRetryAfter";
        return null;
    }
}
