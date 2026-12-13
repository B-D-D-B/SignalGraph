using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using static SovereignTrust.Adapters.Intelligence.Iv;
namespace SovereignTrust.Adapters.Intelligence;

internal static class AzureFoundrySettings
{
    internal static string Route(object address, string kind)
    {
        if (address is not string text || !Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Port != 443 || uri.UserInfo != "" || uri.Fragment != "" || !Regex.IsMatch(uri.Host, @"^[a-zA-Z0-9-]+\.(services\.ai\.azure\.com|api\.cognitive\.microsoft\.com)$"))
        {
            throw new ArgumentException("Foundry route is invalid.");
        }
        if (kind == "BlackForestLabsFlux2")
        {
            if (!uri.Host.EndsWith(".api.cognitive.microsoft.com", StringComparison.OrdinalIgnoreCase) || !new[] { "/providers/blackforestlabs/v1/flux-2-pro", "/providers/blackforestlabs/v1/flux-2-flex" }.Contains(uri.AbsolutePath, StringComparer.Ordinal) || uri.Query != "?api-version=preview")
            {
                throw new ArgumentException("Foundry route is invalid.");
            }
        }
        else
        {
            var suffix = kind switch
            {
                "OpenAIResponses" => "/openai/v1/responses",
                "OpenAIImageGeneration" => "/openai/v1/images/generations",
                "OpenAIImageEdit" => "/openai/v1/images/edits",
                _ => throw new ArgumentException("Foundry route kind is invalid.")
            };
            if (!uri.Host.EndsWith(".services.ai.azure.com", StringComparison.OrdinalIgnoreCase) || !Regex.IsMatch(uri.AbsolutePath, @"^/api/projects/[^/]+/openai/v1/", RegexOptions.CultureInvariant) || !uri.AbsolutePath.EndsWith(suffix, StringComparison.Ordinal) || uri.Query != "")
            {
                throw new ArgumentException("Foundry route is invalid.");
            }
        }
        return uri.AbsoluteUri;
    }
    internal static object Resolve(object jacket)
    {
        if (jacket == null)
        {
            throw new ArgumentException("Null jacket");
        }
        var version = G(jacket, "SchemaVersion");
        if (version != null && (!Int(version) || Convert.ToInt64(version) != 2))
        {
            throw new ArgumentException("Foundry schema is invalid.");
        }
        return version != null ? V2(jacket) : Legacy(jacket);
    }
    static object Legacy(object jacket)
    {
        if (S(jacket, "ApiKind") != "OpenAIResponses")
        {
            throw new ArgumentException("Foundry ApiKind must be OpenAIResponses.");
        }
        var selected = Required(G(jacket, "DefaultModelKey"));
        var profiles = new Dictionary<string, object>(StringComparer.Ordinal);
        var rows = G(jacket, "Profiles");
        if (rows is string || rows is not IEnumerable)
        {
            throw new ArgumentException("Foundry profiles are invalid.");
        }
        foreach (var row in A(rows))
        {
            var k = Required(G(row, "ModelKey"));
            var model = Required(G(row, "Model"));
            var effort = Required(G(row, "ReasoningEffort"));
            if (!Iv.ReasoningEfforts.Contains(effort, StringComparer.Ordinal))
            {
                throw new ArgumentException("Foundry profiles are invalid.");
            }
            var max = G(row, "MaxInputTokens");
            if (max != null && (!Int(max) || Convert.ToInt64(max) <= 0))
            {
                throw new ArgumentException("Foundry profiles are invalid.");
            }
            profiles.Add(k, D("ModelKey", k, "Model", model, "ReasoningEffort", effort, "MaxInputTokens", max));
        }
        if (!profiles.ContainsKey(selected))
        {
            throw new ArgumentException("Foundry profiles are invalid.");
        }
        var addresses = A(G(jacket, "Addresses"));
        var resources = A(G(jacket, "Resource"));
        if (addresses.Length != 1 || addresses[0] is not string address || !Regex.IsMatch(address, @"^https://[^/]+/openai/v1/responses/?$", RegexOptions.IgnoreCase) || resources.Length != 1 || !Nonempty(resources[0]))
        {
            throw new ArgumentException("Foundry binding invalid.");
        }
        var auth = G(jacket, "AuthenticationMode") ?? "ApiKey";
        if (auth is not string mode || !new[] { "ApiKey", "Entra" }.Contains(mode, StringComparer.Ordinal))
        {
            throw new ArgumentException("Foundry AuthenticationMode must be ApiKey or Entra.");
        }
        return D("ApiKind", "OpenAIResponses", "DefaultModelKey", selected, "Profiles", profiles, "Address", address, "Credential", resources[0], "AuthenticationMode", mode);
    }
    static object V2(object jacket)
    {
        foreach (var name in new[] { "ApiKind", "DefaultModelKey", "Addresses", "AuthenticationMode" })
        {
            if (G(jacket, name) != null)
            {
                throw new ArgumentException("Foundry mixed schema");
            }
        }
        var resources = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var row in A(G(jacket, "Resource")))
        {
            resources.Add(Required(G(row, "Key")), Required(G(row, "Credentials")));
        }
        if (resources.Count == 0)
        {
            throw new ArgumentException("Foundry resource");
        }
        var routes = new Dictionary<string, object>(StringComparer.Ordinal);
        var routeRows = G(jacket, "Routes");
        if (routeRows is string || routeRows is not IEnumerable)
        {
            throw new ArgumentException("Foundry route");
        }
        foreach (var row in A(routeRows))
        {
            var key = Required(G(row, "Key"));
            var kind = Required(G(row, "ApiKind"));
            var resource = Required(G(row, "ResourceKey"));
            var auth = Required(G(row, "AuthMode"));
            if (!resources.ContainsKey(resource) || !new[] { "OpenAIResponses", "OpenAIImageGeneration", "OpenAIImageEdit", "BlackForestLabsFlux2" }.Contains(kind, StringComparer.Ordinal) || kind == "BlackForestLabsFlux2" && auth != "BearerApiKey" || kind != "BlackForestLabsFlux2" && !new[] { "ApiKey", "Entra" }.Contains(auth, StringComparer.Ordinal) || kind != "OpenAIResponses" && auth == "Entra")
            {
                throw new ArgumentException("Foundry route");
            }
            routes.Add(key, D("Key", key, "ApiKind", kind, "Address", Route(G(row, "Address"), kind), "ResourceKey", resource, "Credential", resources[resource], "AuthMode", auth));
        }
        if (routes.Count == 0)
        {
            throw new ArgumentException("Foundry route unavailable");
        }
        var profiles = new Dictionary<string, object>(StringComparer.Ordinal);
        string selected = null;
        var profileRows = G(jacket, "Profiles");
        if (profileRows is string || profileRows is not IEnumerable)
        {
            throw new ArgumentException("Foundry profile");
        }
        foreach (var row in A(profileRows))
        {
            var key = Required(G(row, "Key"));
            var routeKey = Required(G(row, "RouteKey"));
            var model = Required(G(row, "Model"));
            if (!routes.TryGetValue(routeKey, out var route) || G(row, "IsDefault") is not bool def)
            {
                throw new ArgumentException("Foundry profile");
            }
            var effort = G(row, "ReasoningEffort");
            var cache = G(row, "ExplicitPromptCacheSupported");
            if (S(route, "ApiKind") == "OpenAIResponses")
            {
                if (effort != null && (effort is not string e || !Iv.ReasoningEfforts.Contains(e, StringComparer.Ordinal)) || cache != null && cache is not bool)
                {
                    throw new ArgumentException("Foundry text profile");
                }
            }
            else if (effort != null || cache != null)
            {
                throw new ArgumentException("Foundry image profile");
            }
            if (def)
            {
                if (selected != null)
                {
                    throw new ArgumentException("Foundry default ambiguous");
                }
                selected = key;
            }
            profiles.Add(key, D("Key", key, "Model", model, "Route", route, "ReasoningEffort", effort, "ExplicitPromptCacheSupported", cache is true));
        }
        if (profiles.Count == 0 || selected == null)
        {
            throw new ArgumentException("Foundry default unavailable");
        }
        return D("SchemaVersion", 2, "Profiles", profiles, "DefaultModelKey", selected);
    }
}