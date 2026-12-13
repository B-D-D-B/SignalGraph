using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;

namespace SovereignTrust.Adapters.Intelligence;
public sealed class IntelligenceHttpRequest
{
    public string Uri { get; set; }
    public string Method { get; set; } = "Post";
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string Body { get; set; }
    public string ContentType { get; set; } = "application/json";
    public int ConnectionTimeoutSeconds { get; set; } = 30;
    public int OperationTimeoutSeconds { get; set; } = 60;
    public int MaximumRetryCount { get; set; }
    public int MaximumRedirection { get; set; }
}

public sealed class IntelligenceHttpResponse
{
    public int StatusCode { get; set; }
    public object Content { get; set; }
}

public interface IIntelligenceHttpTransport
{
    IntelligenceHttpResponse Send(IntelligenceHttpRequest request, CancellationToken cancellationToken);
}

public sealed class IntelligenceHttpTransport : IIntelligenceHttpTransport
{
    public IntelligenceHttpResponse Send(IntelligenceHttpRequest request, CancellationToken cancellationToken)
    {
        if (request.MaximumRetryCount != 0 || request.MaximumRedirection != 0)
            throw new ArgumentException("Unsupported transport policy.");

        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(request.ConnectionTimeoutSeconds)
        };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(request.OperationTimeoutSeconds));
        using var message = new HttpRequestMessage(new HttpMethod(request.Method), request.Uri);
        message.Content = new StringContent(request.Body, Encoding.UTF8, request.ContentType);
        foreach (var h in request.Headers)
            if (!h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                message.Headers.TryAddWithoutValidation(h.Key, h.Value);

        using var response = client.Send(message, deadline.Token);
        return new()
        {
            StatusCode = (int)response.StatusCode,
            Content = response.Content.ReadAsStringAsync(deadline.Token).GetAwaiter().GetResult()
        };
    }
}
