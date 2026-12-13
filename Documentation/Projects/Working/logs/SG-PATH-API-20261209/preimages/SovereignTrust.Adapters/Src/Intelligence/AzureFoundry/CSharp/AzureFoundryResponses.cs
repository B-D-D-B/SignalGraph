using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SignalGraph;
using SovereignTrust.Adapters.Transport;
using static SovereignTrust.Adapters.Intelligence.Iv;
namespace SovereignTrust.Adapters.Intelligence;

internal static class AzureFoundryResponses
{
    internal static Signal Send(object settings, object plan, Signal conduction, Signal item, MappedTransportInvocation mapped)
    {
        var operation = SignalGraph.Signal.Start("Invoke-AzureFoundryOpenAIResponses", conduction);
        try
        {
            var config = G(plan, "Config");
            var key = G(config, "ModelKey") ?? G(settings, "DefaultModelKey");
            if (key is not string k || G(G(settings, "Profiles"), k) is not object profile)
            {
                throw new ArgumentException("Foundry Config.ModelKey is not configured.");
            }
            if (G(config, "Model") != null)
            {
                throw new ArgumentException("Foundry Config.Model is unsupported; use Config.ModelKey.");
            }
            var role = G(config, "ProfileRole");
            if (!string.IsNullOrWhiteSpace(T(role)) && (T(role) != "reviewer" || !new[] { "text-reviewer-standard", "text-reviewer-advanced", "visual-reviewer-standard", "visual-reviewer-advanced" }.Contains(k, StringComparer.Ordinal)))
            {
                throw new ArgumentException("Foundry profile role is invalid.");
            }
            var prompt = G(config, "Prompt");
            string[] stable = { "StableSystem", "StableTexts", "StableMedia", "PhaseSystem", "PhaseTexts" };
            bool structured = stable.Any(n => G(prompt, n) != null);
            if (structured && (new[] { "System", "Texts", "Media" }.Any(n => G(prompt, n) != null) || G(config, "Content") != null))
            {
                throw new ArgumentException("Foundry prompt shapes are ambiguous.");
            }
            var input = new List<object>();
            var parts = new List<object>();
            var system = G(prompt, structured ? "StableSystem" : "System");
            if (!string.IsNullOrWhiteSpace(T(system)))
            {
                input.Add(D("role", "system", "content", T(system)));
            }
            foreach (var row in A(G(prompt, structured ? "StableTexts" : "Texts")))
            {
                if (row != null && !string.IsNullOrWhiteSpace(T(row)))
                {
                    parts.Add(D("type", "input_text", "text", T(row)));
                }
            }
            var content = G(config, "Content");
            if (!string.IsNullOrWhiteSpace(T(content)))
            {
                if (parts.Count > 0)
                {
                    throw new ArgumentException("Foundry Config.Content and Prompt.Texts are ambiguous.");
                }
                parts.Add(D("type", "input_text", "text", T(content)));
            }
            var media = A(G(prompt, structured ? "StableMedia" : "Media")).Where(v => v != null).ToArray();
            var legacyPath = G(config, "MediaPath");
            var legacyUrl = G(config, "MediaUrl");
            if (structured && (!string.IsNullOrWhiteSpace(T(legacyPath)) || !string.IsNullOrWhiteSpace(T(legacyUrl))))
            {
                throw new ArgumentException("Foundry prompt shapes are ambiguous.");
            }
            if (!string.IsNullOrWhiteSpace(T(legacyPath)) || !string.IsNullOrWhiteSpace(T(legacyUrl)))
            {
                if (media.Length > 0)
                {
                    throw new ArgumentException("Foundry media sources are ambiguous.");
                }
                media = new object[] { D("MediaPath", legacyPath, "MediaUrl", legacyUrl, "MediaType", "image", "Detail", "high") };
            }
            foreach (var row in media)
            {
                var path = G(row, "MediaPath");
                var url = G(row, "MediaUrl");
                var type = G(row, "MediaType") ?? "image";
                var detail = G(row, "Detail") ?? "high";
                if (T(type) != "image" || !new[] { "auto", "low", "high", "original" }.Contains(T(detail), StringComparer.Ordinal))
                {
                    throw new ArgumentException("Foundry image media options are invalid.");
                }
                if (!string.IsNullOrWhiteSpace(T(path)) && !string.IsNullOrWhiteSpace(T(url)))
                {
                    throw new ArgumentException("Foundry image media source is ambiguous.");
                }
                if (!string.IsNullOrWhiteSpace(T(path)))
                {
                    var mime = System.IO.Path.GetExtension(T(path)).ToLowerInvariant() switch
                    {
                        ".jpg" or ".jpeg" => "image/jpeg",
                        ".png" => "image/png",
                        ".webp" => "image/webp",
                        ".gif" => "image/gif",
                        _ => throw new ArgumentException("Foundry image format is unsupported.")
                    };
                    url = "data:" + mime + ";base64," + Convert.ToBase64String(File.ReadAllBytes(T(path)));
                }
                if (!string.IsNullOrWhiteSpace(T(url)))
                {
                    parts.Add(D("type", "input_image", "image_url", T(url), "detail", detail));
                }
            }
            if (structured && G(profile, "ExplicitPromptCacheSupported") is true)
            {
                if (parts.Count == 0)
                {
                    throw new ArgumentException("Foundry stable cache prefix is empty.");
                }
                ((Dictionary<string, object>)parts[^1])["prompt_cache_breakpoint"] = D("mode", "explicit");
            }
            if (parts.Count > 0)
            {
                input.Add(D("role", "user", "content", parts.ToArray()));
            }
            if (structured)
            {
                var phaseSystem = G(prompt, "PhaseSystem");
                if (!string.IsNullOrWhiteSpace(T(phaseSystem)))
                {
                    input.Add(D("role", "system", "content", T(phaseSystem)));
                }
                var phase = A(G(prompt, "PhaseTexts")).Where(v => v != null && !string.IsNullOrWhiteSpace(T(v))).Select(v => (object)D("type", "input_text", "text", T(v))).ToArray();
                if (phase.Length > 0)
                {
                    input.Add(D("role", "user", "content", phase));
                }
            }
            if (input.Count == 0)
            {
                throw new ArgumentException("Foundry prompt is empty.");
            }
            var body = D("model", G(profile, "Model"), "reasoning", D("effort", G(profile, "ReasoningEffort")), "input", input.ToArray(), "max_output_tokens", 13107);
            var clone = Clone(plan);
            var headers = D("Content-Type", "application/json");
            if (S(settings, "AuthenticationMode") == "ApiKey")
            {
                headers["api-key"] = G(settings, "Credential");
            }
            else
            {
                headers["Authorization"] = "Bearer " + S(settings, "Credential");
            }
            foreach (var field in new[] { ("Config.Method", (object)"Post"), ("Config.Host", G(settings, "Address")), ("Config.Uri", G(settings, "Address")), ("Config.CacheAccessToken", true), ("Config.SkipBearerToken", true), ("Config.Body", body), ("Config.Headers", headers) })
            {
                if (!Put(operation, clone, field.Item1, field.Item2))
                {
                    return operation;
                }
            }
            var result = mapped?.Invoke("Condenser.Rest", "POST", conduction, clone, item) ?? throw new InvalidOperationException("Mapped REST unavailable.");
            operation.MergeSignal(result);
            if (result.Failure() || !result.HasResult())
            {
                return operation;
            }
            var response = U(result.GetResult());
            if (response is string text)
            {
                response = Parse(text);
            }
            if (G(response, "status") is object status && T(status) != "completed")
            {
                throw new ArgumentException("Foundry Responses request did not complete.");
            }
            var output = G(response, "output") ?? throw new ArgumentException("Foundry Responses output is unavailable.");
            var texts = new List<string>();
            foreach (var row in A(output))
            {
                if (S(row, "type") != "message")
                {
                    continue;
                }
                foreach (var part in A(G(row, "content")))
                {
                    if (S(part, "type") == "output_text" && G(part, "text") is object textValue)
                    {
                        texts.Add(T(textValue));
                    }
                }
            }
            if (texts.Count == 0)
            {
                throw new ArgumentException("Foundry Responses output contains no assistant text.");
            }
            operation.SetResult(Normalized(string.Join("\n", texts), G(response, "usage")));
            operation.LogMessage("Information", "Foundry model profile '" + k + "' completed.");
        }
        catch (Exception error) { operation.LogMessage("Critical", "Foundry OpenAI Responses call failed: " + error.Message); }
        return operation;
    }
}