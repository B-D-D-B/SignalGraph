#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace SovereignTrust.Foundation.Utilities.Adapters.Condenser.Execution;

/// <summary>Trusted native startup declaration for one exact endpoint. Never deserialized from application metadata.</summary>
public sealed class ExecutionRestResourceBinding
{
    public int Version => 1;
    public Guid BindingId { get; } = Guid.NewGuid();
    public string Service { get; }
    public string ResourceScope { get; }
    public Uri ResourceUri { get; }
    public string Classifier { get; }
    public IReadOnlyList<string> Methods { get; }
    public bool AllowReadReplay { get; }
    public bool AllowNotAcceptedPostReplay { get; }
    internal string ResourceKey { get; }
    readonly Func<string, ExecutionRestResponseMetadata, ExecutionRestClassification> classify;

    public ExecutionRestResourceBinding(string service, string resourceScope, Uri resourceUri, string classifier,
        IEnumerable<string> methods, bool allowReadReplay, bool allowNotAcceptedPostReplay,
        Func<string, ExecutionRestResponseMetadata, ExecutionRestClassification> classify)
    {
        static void Text(string text, string name)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Contains('\r') || text.Contains('\n'))
            {
                throw new ArgumentException("InvalidService: invalid " + name + ".");
            }
        }
        Text(service, "service");
        Text(resourceScope, "resource scope");
        Text(classifier, "classifier");
        if (service.Length > 128 || classifier.Length > 128 || classifier == "TerminalOnly")
        {
            throw new ArgumentException("InvalidService: invalid native classifier or alias.");
        }
        ResourceKey = CanonicalResource(resourceUri);
        var allowedMethods = (methods ?? throw new ArgumentNullException(nameof(methods))).Select(method => method?.ToUpperInvariant()).ToArray();
        if (allowedMethods.Length == 0 || allowedMethods.Any(method => method is not ("GET" or "HEAD" or "POST")) || allowedMethods.Distinct(StringComparer.Ordinal).Count() != allowedMethods.Length)
        {
            throw new ArgumentException("InvalidService: supported distinct methods required.");
        }
        Service = service;
        ResourceScope = resourceScope;
        ResourceUri = resourceUri;
        Classifier = classifier;
        Methods = Array.AsReadOnly(allowedMethods!);
        AllowReadReplay = allowReadReplay;
        AllowNotAcceptedPostReplay = allowNotAcceptedPostReplay;
        this.classify = classify ?? throw new ArgumentNullException(nameof(classify));
    }
    internal static string CanonicalResource(Uri uri)
    {
        if (uri == null || !uri.IsAbsoluteUri || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
        {
            throw new ArgumentException("InvalidService: invalid exact REST resource.");
        }
        string suffix = uri.GetComponents(UriComponents.PathAndQuery, UriFormat.UriEscaped);
        return ExecutionService.CanonicalAuthority(uri.GetLeftPart(UriPartial.Authority)) + (suffix.StartsWith('/') ? "" : "/") + suffix;
    }
    internal bool Allows(string method) => Methods.Contains(method, StringComparer.Ordinal);
    internal ExecutionAttemptOutcome Classify(string method, ExecutionHttpResponse response)
    {
        try
        {
            var decision = classify(method, new ExecutionRestResponseMetadata(response.Status, response.Headers));
            if (decision == null || decision.Disposition is ExecutionDisposition.Succeeded or ExecutionDisposition.Accepted && response.Status is not (>= 200 and <= 299))
            {
                throw new ArgumentException("Invalid native REST classification.");
            }
            var replay = method == "POST" ? (AllowNotAcceptedPostReplay ? ExecutionReplay.NotAcceptedOnly : ExecutionReplay.Never) :
                AllowReadReplay ? ExecutionReplay.Idempotent : ExecutionReplay.Never;
            return new ExecutionAttemptOutcome(decision.Disposition, decision.Acceptance, replay,
                result: decision.Disposition is ExecutionDisposition.Succeeded or ExecutionDisposition.Accepted ? response : null,
                providerCode: decision.ProviderCode, status: response.Status, retryAfter: decision.RetryAfter);
        }
        catch (Exception error)
        {
            // The real HTTP task is already terminal. A classifier cannot alter transport cleanup or grant replay on failure.
            return new ExecutionAttemptOutcome(ExecutionDisposition.TerminalFailure, providerCode: "ClassificationFailure", status: response.Status, error: error);
        }
    }
}

public sealed class ExecutionRestResponseMetadata
{
    public int Status { get; }
    public IReadOnlyDictionary<string, string> Headers { get; }
    internal ExecutionRestResponseMetadata(int status, IReadOnlyDictionary<string, string> headers)
    {
        Status = status;
        Headers = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase));
    }
}

public sealed class ExecutionRestClassification
{
    public ExecutionDisposition Disposition { get; }
    public ExecutionAcceptance Acceptance { get; }
    public string? ProviderCode { get; }
    public TimeSpan? RetryAfter { get; }
    public ExecutionRestClassification(ExecutionDisposition disposition, ExecutionAcceptance acceptance = ExecutionAcceptance.Unknown,
        string? providerCode = null, TimeSpan? retryAfter = null)
    {
        if (disposition is not (ExecutionDisposition.Succeeded or ExecutionDisposition.Accepted or ExecutionDisposition.TransientFailure or ExecutionDisposition.TerminalFailure or ExecutionDisposition.Unknown) ||
            !Enum.IsDefined(acceptance) || retryAfter < TimeSpan.Zero || providerCode != null && (providerCode.Length == 0 || providerCode.Length > 128 || providerCode.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.'))))
        {
            throw new ArgumentException("Invalid native REST classification.");
        }
        Disposition = disposition;
        Acceptance = acceptance;
        ProviderCode = providerCode;
        RetryAfter = retryAfter;
    }
}
