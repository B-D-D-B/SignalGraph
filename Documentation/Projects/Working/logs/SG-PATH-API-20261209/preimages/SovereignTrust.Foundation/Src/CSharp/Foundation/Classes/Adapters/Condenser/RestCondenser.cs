using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Xml;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Wrappers.Adapters;
using ValueData = SignalGraph.ValueData;

namespace SovereignTrust.Foundation.Classes.Adapters.Condenser;

public sealed class RestCondenser : IAdapterInvoker
{
    public Conductor Conductor { get; }
    public Signal Signal { get; } = SignalGraph.Signal.Start("RestCondenser.Control");
    // Only token acquisition crosses this provider boundary; HTTP and retry policy remain native.
    public Func<string, Signal> BearerTokenProvider { get; set; }
    public RestCondenser(Conductor conductor = null)
    {
        Conductor = conductor;
    }
    static readonly string[] Activities = { "Get", "Head", "Post", "Put", "Patch", "Delete", "Options" };
    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operationSignal = SignalGraph.Signal.Start("RestCondenser.Invoke", item);
        if (!Activities.Contains(activity, StringComparer.OrdinalIgnoreCase))
        {
            operationSignal.LogMessage("Critical", "Unsupported RestCondenser activity: '" + activity + "'.");
            return operationSignal;
        }
        if (Conductor != null && ExecutionCondenser.IsRestAttempt(Conductor))
        {
            return ExecutionCondenser.InvokeDelegatedRest(Conductor, plan, item);
        }
        if (Conductor != null)
        {
            ExecutionCondenser.ObservePreparation(Conductor);
        }
        bool redact = ValueData.Truth(Paths.Read(plan, "Config.RedactDiagnostics"));
        try
        {
            object token = null;
            if (!ValueData.Truth(Paths.Read(plan, "Config.SkipBearerToken", false)))
            {
                var resolved = ResolveBearerToken(conduction, plan, false);
                if (resolved == null || resolved.Failure() || !resolved.HasResult() || string.IsNullOrWhiteSpace(ValueData.Text(resolved.Result)))
                {
                    if (resolved != null && !redact)
                    {
                        operationSignal.MergeSignal(resolved);
                    }
                    if (!operationSignal.Failure())
                    {
                        operationSignal.LogMessage("Critical", "Bearer token resolution failed before REST invocation.");
                    }
                    return operationSignal;
                }
                token = resolved.Result;
            }
            var headers = GetStorageVersionHeaders(conduction, plan);
            var config = ValueData.Dictionary(ValueData.Members(Paths.Read(plan, "Config")).SelectMany(member => new object[] { member.Key, member.Value }).ToArray());
            if (headers.HasResult())
            {
                Paths.WriteMember(config, "Headers", headers.Result);
            }
            if (token != null)
            {
                Paths.WriteMember(config, "BearerToken", token);
            }
            var prepared = ValueData.Dictionary("Config", config, "Activity", activity);
            var result = Conductor != null && ExecutionCondenser.IsDelegatedRest(Conductor)
                ? ExecutionCondenser.InvokeDelegatedRest(Conductor, prepared, item)
                : Execute(conduction, prepared, item);
            if (redact && result.Failure())
            {
                operationSignal.LogMessage("Critical", "REST request failed.");
                return operationSignal;
            }
            operationSignal.MergeSignal(result);
            if (result.HasResult())
            {
                operationSignal.SetResult(ValueData.Truth(Paths.Read(plan, "Config.ReturnHttpStatus", false)) ? result.Result : Paths.Read(result.Result, "Response"));
            }
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", redact ? "REST request failed." : "REST invocation failed: " + error.Message, null, redact ? null : error);
        }
        return operationSignal;
    }
    public Signal GetStorageVersionHeaders(Signal conduction, object plan)
    {
        var operationSignal = SignalGraph.Signal.Start("RestCondenser.GetStorageVersionHeaders", conduction);
        if (plan == null)
        {
            operationSignal.LogMessage("Critical", "Plan is null.");
            return operationSignal;
        }
        var supplied = Paths.Read(plan, "Config.Headers");
        if (supplied != null)
        {
            operationSignal.SetResult(supplied);
            return operationSignal;
        }
        try
        {
            var uri = new Uri(ValueData.Text(ValueData.Items(Paths.Read(plan, "Config.Uri")).FirstOrDefault()));
            bool storage = System.Text.RegularExpressions.Regex.IsMatch(uri.DnsSafeHost.ToLowerInvariant(), @"\.(blob|queue|table|dfs)\.core\.")
                || new[] { "localhost", "127.0.0.1" }.Contains(uri.DnsSafeHost) && new[] { 10000, 10001, 10002 }.Contains(uri.Port);
            if (storage)
            {
                operationSignal.SetResult(ValueData.Dictionary("x-ms-version", "2023-11-03", "x-ms-date", DateTime.UtcNow.ToString("R"), "Accept", "application/xml"));
            }
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", "Plan.Url is not a valid Uri: " + error.Message, null, error);
        }
        return operationSignal;
    }
    public Signal ResolveBearerToken(Signal conduction, object plan, bool clearExistingFirst)
    {
        var operationSignal = SignalGraph.Signal.Start("RestCondenser.ResolveBearerToken", conduction);
        try
        {
            if (conduction == null)
            {
                throw new ArgumentException("ConductionSignal is null.");
            }
            if (plan == null)
            {
                throw new ArgumentException("Plan is null.");
            }
            string host = ValueData.String(plan, "Config.Host");
            if (string.IsNullOrEmpty(host))
            {
                throw new ArgumentException("Plan.Host was empty.");
            }
            var parent = Paths.Read(conduction, "%.*") as Graph;
            if (parent == null)
            {
                throw new ArgumentException("Failed to resolve AccessTokens parent graph.");
            }
            Graph tokens;
            if (parent.Grid.Contains("AccessTokens") && parent.Grid["AccessTokens"].Result is Graph existing)
            {
                tokens = existing;
            }
            else
            {
                tokens = (Graph)Graph.Start("AccessTokens", conduction, false).Result;
                parent.RegisterResultAsSignal("AccessTokens", tokens);
            }
            if (clearExistingFirst && tokens.Grid.Contains(host))
            {
                tokens.UnRegisterSignal(host);
            }
            if (tokens.Grid.Contains(host) && tokens.Grid[host].HasResult() && tokens.Grid[host].Result != null)
            {
                operationSignal.SetResult(tokens.Grid[host].Result);
                return operationSignal;
            }
            var result = BearerTokenProvider?.Invoke(host);
            if (result == null)
            {
                throw new InvalidOperationException("Resolve-BearerToken provider is unavailable.");
            }
            operationSignal.MergeSignal(result);
            if (operationSignal.Failure())
            {
                return operationSignal;
            }
            if (!result.HasResult() || !ValueData.Truth(result.Result))
            {
                throw new InvalidOperationException("Resolve-BearerToken returned empty token.");
            }
            tokens.RegisterResultAsSignal(host, result.Result);
            operationSignal.SetResult(result.Result);
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", "Exception in ResolveBearerToken: " + error.Message, null, error);
        }
        return operationSignal;
    }
    static Encoding ContentEncoding(string contentType)
    {
        if (!string.IsNullOrWhiteSpace(contentType) && System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(contentType, out var parsed) && !string.IsNullOrWhiteSpace(parsed.CharSet))
        {
            return Encoding.GetEncoding(parsed.CharSet.Trim('"'));
        }
        return Encoding.UTF8;
    }
    static object ParseResponse(byte[] bytes, string type)
    {
        if (bytes.Length == 0)
        {
            return "";
        }
        string text = ContentEncoding(type).GetString(bytes);
        if (type?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
        {
            return ValueData.Parse(text);
        }
        if (type?.Contains("xml", StringComparison.OrdinalIgnoreCase) == true)
        {
            var document = new XmlDocument { XmlResolver = null };
            document.LoadXml(text.TrimStart('\uFEFF'));
            return document;
        }
        return text;
    }
    public Signal Execute(Signal conduction, object plan, Signal item = null)
    {
        var operationSignal = SignalGraph.Signal.Start("Invoke-RestCondenserCore", item);
        var config = Paths.Read(plan, "Config");
        bool targetProvided = Paths.TryMember(config, "TargetPath", out var targetValue);
        bool status = ValueData.Truth(Paths.Read(config, "ReturnHttpStatus", false));
        bool redact = status || ValueData.Truth(Paths.Read(config, "RedactDiagnostics"));
        string targetPath = null, temporaryDownloadPath = null;
        int attemptCount = 0, authenticationRefreshCount = 0, targetAuthenticationRefreshCount = 0;
        if (targetProvided)
        {
            targetPath = ValueData.Text(targetValue);
            if (string.IsNullOrWhiteSpace(targetPath) || !Path.IsPathFullyQualified(targetPath) || System.Text.RegularExpressions.Regex.IsMatch(targetPath, @"^[^:]+::"))
            {
                operationSignal.LogMessage("Critical", "Config.TargetPath must be a nonempty absolute filesystem path.");
                return operationSignal;
            }
            try
            {
                targetPath = Path.GetFullPath(targetPath);
            }
            catch (Exception error)
            {
                operationSignal.LogMessage("Critical", "Config.TargetPath is not a valid filesystem path: " + error.Message, null, error);
                return operationSignal;
            }
            if (status || !ValueData.String(config, "Method").Equals("Get", StringComparison.OrdinalIgnoreCase)
                || Paths.Read(config, "SourcePath") != null || Paths.Read(config, "Body") != null || Paths.Read(config, "Form") != null)
            {
                operationSignal.LogMessage("Critical", "Config.TargetPath requires a GET without status or request body options.");
                return operationSignal;
            }
        }
        using var handler = new HttpClientHandler();
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        while (true)
        {
            string url = null, method = null, errorDetails = null;
            var attemptStopwatch = new Stopwatch();
            try
            {
                url = ValueData.Text(ValueData.Items(Paths.Read(config, "Uri")).FirstOrDefault());
                string query = ValueData.String(config, "Querystring");
                if (query.Length > 0 && !url.EndsWith(query, StringComparison.OrdinalIgnoreCase))
                {
                    url += query;
                }
                var body = Paths.Read(config, "Body");
                var form = Paths.Read(config, "Form");
                var source = Paths.Read(config, "SourcePath");
                method = ValueData.String(config, "Method");
                if (method.Length == 0)
                {
                    method = source != null ? "Put" : body != null ? "Post" : "Get";
                }
                string[] methods = { "Default", "Get", "Head", "Post", "Put", "Delete", "Trace", "Options", "Merge", "Patch" };
                if (int.TryParse(method, out int methodNumber) && methodNumber >= 0 && methodNumber < methods.Length)
                {
                    method = methods[methodNumber];
                }
                if (!methods.Contains(method, StringComparer.OrdinalIgnoreCase))
                {
                    throw new ArgumentException("Config.Method is not a supported WebRequestMethod.");
                }
                if (method.Equals("Default", StringComparison.OrdinalIgnoreCase))
                {
                    method = "Get";
                }
                using var request = new HttpRequestMessage(new HttpMethod(method), url);
                string contentType = ValueData.String(config, "ContentType");
                if (source != null)
                {
                    request.Content = new ByteArrayContent(File.ReadAllBytes(ValueData.Text(source)));
                }
                else if (body != null)
                {
                    request.Content = new ByteArrayContent(body is byte[] binary ? binary : ContentEncoding(contentType).GetBytes(body is string text ? text : ValueData.Json(body, true)));
                    if (contentType.Length == 0)
                    {
                        contentType = "application/json; charset=utf-8";
                    }
                }
                else if (ValueData.Truth(form))
                {
                    var multipart = new MultipartFormDataContent();
                    request.Content = multipart;
                    foreach (var pair in ValueData.Members(form))
                    {
                        string formValue = ValueData.Text(pair.Value);
                        if (File.Exists(formValue))
                        {
                            var fileContent = new ByteArrayContent(File.ReadAllBytes(formValue));
                            fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                            multipart.Add(fileContent, pair.Key, Path.GetFileName(formValue));
                        }
                        else
                        {
                            multipart.Add(new StringContent(formValue), pair.Key);
                        }
                    }
                }
                if (request.Content == null && method.Equals("Post", StringComparison.OrdinalIgnoreCase))
                {
                    request.Content = new ByteArrayContent(Array.Empty<byte>());
                    if (contentType.Length == 0)
                    {
                        contentType = "application/x-www-form-urlencoded";
                    }
                }
                // The source copies PSCustomObject headers, but retains supplied dictionaries.
                var suppliedDictionary = Paths.Read(config, "Headers") as IDictionary;
                string token = ValueData.String(config, "BearerToken");
                if (suppliedDictionary != null)
                {
                    if (token.Length > 0)
                    {
                        suppliedDictionary["Authorization"] = "Bearer " + token;
                    }
                    if (body != null)
                    {
                        suppliedDictionary["Content-Type"] = contentType;
                        if (Paths.Read(config, "ContentType") == null)
                        {
                            suppliedDictionary["Accept"] = "application/json";
                        }
                    }
                }
                foreach (var pair in ValueData.Members(Paths.Read(config, "Headers")))
                {
                    if (!request.Headers.TryAddWithoutValidation(pair.Key, ValueData.Items(pair.Value).Select(ValueData.Text)) && request.Content != null)
                    {
                        request.Content.Headers.TryAddWithoutValidation(pair.Key, ValueData.Items(pair.Value).Select(ValueData.Text));
                    }
                }
                if (token.Length > 0)
                {
                    request.Headers.Remove("Authorization");
                    request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                }
                if (contentType.Length > 0 && request.Content != null)
                {
                    request.Content.Headers.Remove("Content-Type");
                    request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
                }
                if (body != null && Paths.Read(config, "ContentType") == null)
                {
                    request.Headers.Remove("Accept");
                    request.Headers.TryAddWithoutValidation("Accept", "application/json");
                }
                attemptStopwatch.Start();
                using var response = client.Send(request, HttpCompletionOption.ResponseHeadersRead);
                if ((int)response.StatusCode == 401 && (status || targetProvided))
                {
                    throw new HttpRequestException("401 (Unauthorized)");
                }
                if (!status || ValueData.Truth(form) && source == null && body == null)
                {
                    // Invoke-RestMethod exposes HTTP response details separately from the
                    // original exception. Ordinary retry classification prefers those details.
                    if (!status && !targetProvided && !response.IsSuccessStatusCode)
                    {
                        var details = ContentEncoding(response.Content.Headers.ContentType?.ToString()).GetString(response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult());
                        if (details.Length > 0)
                        {
                            errorDetails = details;
                        }
                    }
                    response.EnsureSuccessStatusCode();
                }
                object value;
                if (targetProvided)
                {
                    string directory = Path.GetDirectoryName(targetPath);
                    Directory.CreateDirectory(directory);
                    temporaryDownloadPath = Path.Combine(directory, ".st-read-" + Guid.NewGuid().ToString("N") + ".tmp");
                    using (var stream = File.Create(temporaryDownloadPath))
                    {
                        response.Content.CopyTo(stream, null, CancellationToken.None);
                    }
                    File.Move(temporaryDownloadPath, targetPath, true);
                    temporaryDownloadPath = null;
                    value = targetPath;
                }
                else
                {
                    value = ParseResponse(response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult(), response.Content.Headers.ContentType?.ToString());
                }
                attemptStopwatch.Stop();
                var headers = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in response.Headers.Concat(response.Content.Headers))
                {
                    headers[pair.Key] = pair.Value.ToArray();
                }
                operationSignal.LogMessage("Information", "Rest " + method + " Successful against " + url, new[] { "Verbose" });
                operationSignal.SetResult(ValueData.Dictionary(
                    "Response", value,
                    "Url", url,
                    "Method", method,
                    "ResourceName", Paths.Read(plan, "ResourceName"),
                    "Success", true,
                    "StatusCode", status && !ValueData.Truth(form) ? (int)response.StatusCode : null,
                    "Headers", status && !ValueData.Truth(form) ? headers : null,
                    "ElapsedMilliseconds", attemptStopwatch.ElapsedMilliseconds));
                return operationSignal;
            }
            catch (Exception error)
            {
                attemptStopwatch.Stop();
                if (temporaryDownloadPath != null && File.Exists(temporaryDownloadPath))
                {
                    File.Delete(temporaryDownloadPath);
                }
                temporaryDownloadPath = null;
                attemptCount++;
                string message = errorDetails ?? error.Message;
                bool authenticationFailure = message.Contains("token is expired", StringComparison.OrdinalIgnoreCase) || message.Contains("401 (Unauthorized)", StringComparison.OrdinalIgnoreCase) || message.Contains("authenticate header", StringComparison.OrdinalIgnoreCase);
                if (authenticationFailure)
                {
                    if (status || targetProvided)
                    {
                        if (targetProvided && targetAuthenticationRefreshCount++ >= 1 || authenticationRefreshCount++ >= 1)
                        {
                            operationSignal.LogMessage("Critical", redact ? "REST authentication refresh failed." : "Authentication still failed after token refresh for '" + url + "'.", null, redact ? null : error);
                            return operationSignal;
                        }
                    }
                    var fresh = ValueData.Truth(Paths.Read(config, "SkipBearerToken", false)) ? null : ResolveBearerToken(conduction, plan, true);
                    if (fresh == null || !fresh.HasResult())
                    {
                        operationSignal.LogMessage("Critical", redact ? "REST bearer token refresh failed." : "Failed to refresh bearer token. Cannot retry request to '" + url + "'.", null, redact ? null : error);
                        return operationSignal;
                    }
                    Paths.WriteMember(config, "BearerToken", fresh.Result);
                    if (!targetProvided)
                    {
                        attemptCount = 0;
                    }
                }
                if (message.Contains("No such host is known", StringComparison.OrdinalIgnoreCase))
                {
                    var fresh = ValueData.Truth(Paths.Read(config, "SkipBearerToken", false)) ? null : ResolveBearerToken(conduction, plan, true);
                    if (fresh == null || !fresh.HasResult())
                    {
                        operationSignal.LogMessage("Critical", redact ? "REST bearer token refresh failed." : "Failed to refresh bearer token. Cannot retry request to '" + url + "'.", null, redact ? null : error);
                        return operationSignal;
                    }
                    Paths.WriteMember(config, "BearerToken", fresh.Result);
                }
                if (attemptCount > 2)
                {
                    operationSignal.LogMessage("Critical", redact ? "REST request failed." : "Exception during attempt " + attemptCount + " on call to '" + url + "' " + message, null, redact ? null : error);
                    return operationSignal;
                }
                operationSignal.LogMessage("Warning", redact ? "REST request retry." : "Attempt " + attemptCount + " Error during call to '" + url + "' " + message, new[] { "Retry" });
            }
        }
    }
}
