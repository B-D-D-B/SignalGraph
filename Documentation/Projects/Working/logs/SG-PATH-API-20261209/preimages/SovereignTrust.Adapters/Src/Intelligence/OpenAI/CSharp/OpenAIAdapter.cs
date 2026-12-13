using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SignalGraph;
using SovereignTrust.Foundation.Wrappers.Adapters;
using SovereignTrust.Adapters.Transport;
using static SovereignTrust.Adapters.Intelligence.Iv;
namespace SovereignTrust.Adapters.Intelligence;

public sealed class OpenAIAdapter : IAdapterInvoker
{
    readonly MappedTransportInvocation mapped; readonly CondenserTransportInvocation condenser; readonly IIntelligenceHttpTransport http;
    public Signal Signal
    {
        get; set;
    }
    public object Settings
    {
        get; set;
    }
    public OpenAIAdapter(MappedTransportInvocation mapped = null, CondenserTransportInvocation condenser = null, IIntelligenceHttpTransport http = null)
    {
        this.mapped = mapped;
        this.condenser = condenser;
        this.http = http ?? new IntelligenceHttpTransport();
    }
    public Signal Construct(object dictionary)
    {
        var s = SignalGraph.Signal.Start("Intelligence_OpenAI.Construct");
        try
        {
            Settings = OpenAISettings.Resolve(dictionary);
            Signal = SignalGraph.Signal.Start("Intelligence_OpenAI");
            Attach(Signal, dictionary);
        }
        catch { s.LogMessage("Critical", "OpenAI construction failed."); }
        return s;
    }
    static int Index(object[] rows, string key)
    {
        int found = -1;
        for (int n = 0; n < rows.Length; n++)
        {
            if (G(rows[n], "Key") is string s && s == key)
            {
                if (found >= 0)
                {
                    throw new ArgumentException("duplicate-key");
                }
                found = n;
            }
        }
        return found >= 0 ? found : throw new ArgumentException("missing-key");
    }
    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operation = SignalGraph.Signal.Start("Intelligence_OpenAI.Invoke:" + slot + "." + activity, conduction);
        try
        {
            if (conduction == null)
            {
                throw new ArgumentException("context");
            }
            if (activity == "SendMessage")
            {
                var selected = Settings;
                var config = G(plan, "Config");
                if (Convert.ToInt64(G(Settings, "SchemaVersion") ?? 0) == 2)
                {
                    var selector = G(config, "Profile");
                    if (selector != null)
                    {
                        Fields(config, new[] { "Profile", "Prompt" }, new[] { "Profile", "Prompt" });
                        Fields(selector, new[] { "Key" }, new[] { "Key" });
                        var key = Required(G(selector, "Key"));
                        var binding = G(G(Settings, "Profiles"), key) ?? throw new ArgumentException("profile-key");
                        var bindingRoute = G(binding, "Route");
                        if (!new[] { "OpenAIImageGeneration", "OpenAIImageEdit" }.Contains(S(bindingRoute, "ApiKind"), StringComparer.Ordinal))
                        {
                            throw new ArgumentException("activity-profile");
                        }
                        var jacket = Read(Signal, "%.@");
                        var profiles = A(G(jacket, "Profiles"));
                        var routes = A(G(jacket, "Routes"));
                        var resources = A(G(jacket, "Resource"));
                        var profile = profiles[Index(profiles, key)];
                        var routeKey = Required(G(profile, "RouteKey"));
                        var model = G(profile, "Model");
                        var route = routes[Index(routes, routeKey)];
                        var resource = resources[Index(resources, Required(G(route, "ResourceKey")))];
                        var kind = S(route, "ApiKind");
                        var path = kind switch
                        {
                            "OpenAIImageGeneration" => "/v1/images/generations",
                            "OpenAIImageEdit" => "/v1/images/edits",
                            _ => throw new ArgumentException("route-kind")
                        };
                        if (S(route, "AuthMode") != "ApiKey" || !Equals(G(binding, "Model"), model) || S(bindingRoute, "Key") != routeKey)
                        {
                            throw new ArgumentException("binding");
                        }
                        var address = OpenAISettings.Endpoint(G(route, "Address"), path);
                        var credential = Required(G(resource, "Credentials"));
                        var prompt = G(config, "Prompt");
                        if (!Object(prompt) || G(prompt, "model") is not string promptModel || !Equals(model, promptModel))
                        {
                            throw new ArgumentException("prompt-model");
                        }
                        if (Keys(prompt).Any(k => k.Equals("stream", StringComparison.OrdinalIgnoreCase)) && G(prompt, "stream") is not false)
                        {
                            throw new ArgumentException("stream");
                        }
                        if (Encoding.UTF8.GetByteCount(Json(prompt, true)) > 1024 * 1024)
                        {
                            throw new ArgumentException("request-size");
                        }
                        var clone = Clone(plan);
                        foreach (var field in new[] { ("Config.Method", (object)"Post"), ("Config.Host", address), ("Config.Uri", address), ("Config.SkipBearerToken", true), ("Config.Body", prompt), ("Config.Headers", D("Authorization", "Bearer " + credential, "Content-Type", "application/json")) })
                        {
                            if (!Put(operation, clone, field.Item1, field.Item2))
                            {
                                return operation;
                            }
                        }
                        var result = mapped?.Invoke("Condenser.Rest", "POST", conduction, clone, item) ?? throw new InvalidOperationException("Mapped REST unavailable.");
                        operation.MergeSignal(result);
                        if (!result.Failure() && result.HasResult())
                        {
                            operation.SetResult(result.GetResult());
                        }
                        return operation;
                    }
                    var keyValue = G(config, "ModelKey") ?? G(Settings, "DefaultModelKey");
                    if (keyValue is not string modelKey || G(G(Settings, "Profiles"), modelKey) is not object chosen || S(G(chosen, "Route"), "ApiKind") != "OpenAIResponses")
                    {
                        throw new ArgumentException("profile");
                    }
                    selected = D("Address", G(G(chosen, "Route"), "Address"), "Credential", G(G(chosen, "Route"), "Credential"), "DefaultModelKey", modelKey, "Profiles", D(modelKey, D("Model", G(chosen, "Model"), "ReasoningEffort", G(chosen, "ReasoningEffort"), "MaxOutputTokens", G(chosen, "MaxOutputTokens"))));
                }
                var text = OpenAIResponses.Send(selected, plan, conduction, http);
                operation.MergeSignal(text);
                if (!text.Failure() && text.HasResult())
                {
                    operation.SetResult(text.GetResult());
                }
                return operation;
            }
            if (string.Equals(activity, "HandleMessage", StringComparison.OrdinalIgnoreCase))
            {
                return Handle(operation, plan, item, conduction, condenser, false, true);
            }
            throw new ArgumentException("activity");
        }
        catch { operation.LogMessage("Critical", "OpenAI activity failed."); }
        return operation;
    }
}