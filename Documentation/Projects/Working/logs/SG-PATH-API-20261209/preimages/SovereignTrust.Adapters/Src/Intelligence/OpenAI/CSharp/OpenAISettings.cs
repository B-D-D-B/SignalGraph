using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using static SovereignTrust.Adapters.Intelligence.Iv;
namespace SovereignTrust.Adapters.Intelligence;

internal static class OpenAISettings
{
    internal static readonly string[] Efforts = Iv.ReasoningEfforts;
    internal static string Endpoint(object address, string path)
    {
        if (address is not string value || !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "api.openai.com" || uri.Port != 443 || uri.AbsolutePath != path || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "")
        {
            throw new ArgumentException("endpoint");
        }
        return uri.AbsoluteUri;
    }
    internal static object Resolve(object jacket)
    {
        var version = G(jacket, "SchemaVersion");
        if (version != null && (!Int(version) || Convert.ToInt64(version) != 2))
        {
            throw new ArgumentException("schema");
        }
        return version != null ? V2(jacket) : Legacy(jacket);
    }
    static object Legacy(object jacket)
    {
        if (S(jacket, "ApiKind") != "OpenAIResponses")
        {
            throw new ArgumentException("kind");
        }
        var addresses = A(G(jacket, "Addresses"));
        var resources = A(G(jacket, "Resource"));
        if (addresses.Length != 1 || resources.Length != 1 || !Nonempty(resources[0]))
        {
            throw new ArgumentException("jacket");
        }
        var address = Endpoint(addresses[0], "/v1/responses");
        var key = Required(G(jacket, "DefaultModelKey"));
        var profiles = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var row in A(G(jacket, "Profiles")))
        {
            var k = Required(G(row, "ModelKey"));
            var model = Required(G(row, "Model"));
            var effort = G(row, "ReasoningEffort");
            var tokens = G(row, "MaxOutputTokens");
            Validate(effort, tokens);
            profiles.Add(k, D("Model", model, "ReasoningEffort", effort, "MaxOutputTokens", tokens));
        }
        if (!profiles.ContainsKey(key))
        {
            throw new ArgumentException("default");
        }
        return D("Address", address, "Credential", resources[0], "DefaultModelKey", key, "Profiles", profiles);
    }
    internal static void Validate(object effort, object tokens)
    {
        if (effort != null && (effort is not string s || !Efforts.Contains(s, StringComparer.Ordinal)))
        {
            throw new ArgumentException("effort");
        }
        if (tokens != null && (!Int(tokens) || Convert.ToInt64(tokens) <= 0))
        {
            throw new ArgumentException("tokens");
        }
    }
    static object V2(object jacket)
    {
        foreach (var name in new[] { "ApiKind", "DefaultModelKey", "Addresses" })
        {
            if (G(jacket, name) != null)
            {
                throw new ArgumentException("mixed-schema");
            }
        }
        var resources = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var r in A(G(jacket, "Resource")))
        {
            resources.Add(Required(G(r, "Key")), Required(G(r, "Credentials")));
        }
        if (resources.Count == 0)
        {
            throw new ArgumentException("resource");
        }
        var routes = new Dictionary<string, object>(StringComparer.Ordinal);
        var paths = new Dictionary<string, string>(StringComparer.Ordinal) { { "OpenAIResponses", "/v1/responses" }, { "OpenAIImageGeneration", "/v1/images/generations" }, { "OpenAIImageEdit", "/v1/images/edits" } };
        foreach (var r in A(G(jacket, "Routes")))
        {
            var k = Required(G(r, "Key"));
            var kind = Required(G(r, "ApiKind"));
            var resource = Required(G(r, "ResourceKey"));
            if (!paths.ContainsKey(kind) || !resources.ContainsKey(resource) || S(r, "AuthMode") != "ApiKey")
            {
                throw new ArgumentException("route");
            }
            routes.Add(k, D("Key", k, "ApiKind", kind, "Address", Endpoint(G(r, "Address"), paths[kind]), "Credential", resources[resource]));
        }
        if (routes.Count == 0)
        {
            throw new ArgumentException("routes");
        }
        var profiles = new Dictionary<string, object>(StringComparer.Ordinal);
        string selected = null;
        foreach (var row in A(G(jacket, "Profiles")))
        {
            var k = Required(G(row, "Key"));
            var routeKey = Required(G(row, "RouteKey"));
            var model = Required(G(row, "Model"));
            if (!routes.TryGetValue(routeKey, out var route) || G(row, "IsDefault") is not bool def)
            {
                throw new ArgumentException("profile");
            }
            var effort = G(row, "ReasoningEffort");
            var tokens = G(row, "MaxOutputTokens");
            if (S(route, "ApiKind") != "OpenAIResponses")
            {
                if (effort != null || tokens != null || def)
                {
                    throw new ArgumentException("image-profile");
                }
            }
            else
            {
                Validate(effort, tokens);
            }
            if (def)
            {
                if (selected != null)
                {
                    throw new ArgumentException("default");
                }
                selected = k;
            }
            profiles.Add(k, D("Key", k, "Model", model, "Route", route, "ReasoningEffort", effort, "MaxOutputTokens", tokens));
        }
        if (profiles.Count == 0 || selected == null)
        {
            throw new ArgumentException("default");
        }
        return D("SchemaVersion", 2, "Profiles", profiles, "DefaultModelKey", selected);
    }
}