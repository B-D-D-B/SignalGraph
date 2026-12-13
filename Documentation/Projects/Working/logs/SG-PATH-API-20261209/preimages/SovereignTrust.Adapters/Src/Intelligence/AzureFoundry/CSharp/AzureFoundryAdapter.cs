using System;
using System.Linq;
using System.Text;
using SignalGraph;
using SovereignTrust.Foundation.Wrappers.Adapters;
using SovereignTrust.Adapters.Transport;
using static SovereignTrust.Adapters.Intelligence.Iv;
namespace SovereignTrust.Adapters.Intelligence;

public sealed class AzureFoundryAdapter : IAdapterInvoker
{
    readonly MappedTransportInvocation mapped; readonly CondenserTransportInvocation condenser; public Signal Signal
    {
        get; set;
    }
    public object Settings
    {
        get; set;
    }
    public AzureFoundryAdapter(MappedTransportInvocation mapped = null, CondenserTransportInvocation condenser = null)
    {
        this.mapped = mapped;
        this.condenser = condenser;
    }
    public Signal Construct(object dictionary)
    {
        var operation = SignalGraph.Signal.Start("Intelligence_AzureFoundry.Construct");
        try
        {
            Settings = AzureFoundrySettings.Resolve(dictionary);
            Signal = SignalGraph.Signal.Start("Intelligence_AzureFoundry");
            Attach(Signal, dictionary);
            operation.LogMessage("Information", "Intelligence_AzureFoundry constructed successfully with provided jacket.");
        }
        catch (Exception error) { operation.LogMessage("Critical", "Error constructing Intelligence_AzureFoundry: " + error.Message); }
        return operation;
    }
    static int Index(object[] rows, string key)
    {
        int found = -1;
        for (int i = 0; i < rows.Length; i++)
        {
            if (G(rows[i], "Key") is string k && k == key)
            {
                if (found >= 0)
                {
                    throw new ArgumentException("Foundry duplicate key");
                }
                found = i;
            }
        }
        return found >= 0 ? found : throw new ArgumentException("Foundry key unavailable");
    }
    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operation = SignalGraph.Signal.Start("Intelligence_AzureFoundry.Invoke:" + slot + "." + activity, conduction);
        try
        {
            if (conduction == null)
            {
                operation.LogMessage("Critical", "Null ConductionSignal passed to Intelligence_AzureFoundry.Invoke()");
                return operation;
            }
            if (string.IsNullOrEmpty(activity))
            {
                operation.LogMessage("Warning", "No Activity provided to Intelligence_AzureFoundry.Invoke()");
                return operation;
            }
            if (activity.Equals("SendMessageOriginal", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Unsupported Foundry activity.");
            }
            var config = G(plan, "Config");
            bool v2 = Convert.ToInt64(G(Settings, "SchemaVersion") ?? 0) == 2;
            if (v2 && config != null && !Object(config))
            {
                throw new ArgumentException("Foundry Config is invalid.");
            }
            if (!Truth(config))
            {
                operation.LogMessage("Warning", "StorageNetwork Config not found on Plan.Config (no fallback enabled).");
            }
            if (activity.Equals("ValidateProfiles", StringComparison.OrdinalIgnoreCase))
            {
                if (!v2)
                {
                    throw new ArgumentException("Foundry profile validation requires schema 2.");
                }
                var worker = G(config, "WorkerProfile");
                var reviewer = G(config, "ReviewerProfile");
                if (worker is not string w || w != "visual-worker-standard" || reviewer is not string r || !new[] { "visual-reviewer-standard", "visual-reviewer-advanced" }.Contains(r, StringComparer.Ordinal) || G(G(Settings, "Profiles"), w) == null || G(G(Settings, "Profiles"), r) == null)
                {
                    throw new ArgumentException("Foundry artifact profiles are invalid.");
                }
                operation.SetResult(true);
                return operation;
            }
            if (activity.Equals("SendMessage", StringComparison.OrdinalIgnoreCase))
            {
                var selected = Settings;
                if (v2)
                {
                    var selector = G(config, "Profile");
                    if (selector != null)
                    {
                        Fields(config, new[] { "Profile", "Prompt" }, new[] { "Profile", "Prompt" });
                        Fields(selector, new[] { "Key" }, new[] { "Key" });
                        var key = Required(G(selector, "Key"));
                        var binding = G(G(Settings, "Profiles"), key) ?? throw new ArgumentException("Foundry profile unavailable");
                        var bindingRoute = G(binding, "Route");
                        if (!new[] { "OpenAIImageGeneration", "OpenAIImageEdit", "BlackForestLabsFlux2" }.Contains(S(bindingRoute, "ApiKind"), StringComparer.Ordinal))
                        {
                            throw new ArgumentException("Foundry profile is not an image route.");
                        }
                        var jacket = Read(Signal, "%.@");
                        var profiles = A(G(jacket, "Profiles"));
                        var routes = A(G(jacket, "Routes"));
                        var resources = A(G(jacket, "Resource"));
                        var profile = profiles[Index(profiles, key)];
                        var routeKey = Required(G(profile, "RouteKey"));
                        var model = Required(G(profile, "Model"));
                        var route = routes[Index(routes, routeKey)];
                        var resource = resources[Index(resources, Required(G(route, "ResourceKey")))];
                        var kind = S(route, "ApiKind");
                        var auth = S(route, "AuthMode");
                        if (!new[] { "OpenAIImageGeneration", "OpenAIImageEdit", "BlackForestLabsFlux2" }.Contains(kind, StringComparer.Ordinal) || S(binding, "Model") != model || S(bindingRoute, "Key") != routeKey || S(bindingRoute, "ApiKind") != kind || S(bindingRoute, "AuthMode") != auth)
                        {
                            throw new ArgumentException("Foundry binding is invalid.");
                        }
                        var address = AzureFoundrySettings.Route(G(route, "Address"), kind);
                        if (address != S(bindingRoute, "Address"))
                        {
                            throw new ArgumentException("Foundry address is invalid.");
                        }
                        var credential = Required(G(resource, "Credentials"));
                        if (credential != S(bindingRoute, "Credential"))
                        {
                            throw new ArgumentException("Foundry credential is unavailable.");
                        }
                        var prompt = G(config, "Prompt");
                        if (!Object(prompt) || G(prompt, "model") is not string named || named != model)
                        {
                            throw new ArgumentException("Foundry prompt model is invalid.");
                        }
                        if (Keys(prompt).Contains("stream", StringComparer.Ordinal) && G(prompt, "stream") is not false)
                        {
                            throw new ArgumentException("Foundry stream is unsupported.");
                        }
                        if (Encoding.UTF8.GetByteCount(Json(prompt, true)) > 1024 * 1024)
                        {
                            throw new ArgumentException("Foundry request exceeds the limit.");
                        }
                        var headers = D("Content-Type", "application/json");
                        if (kind == "BlackForestLabsFlux2" && auth == "BearerApiKey")
                        {
                            headers["Authorization"] = "Bearer " + credential;
                        }
                        else if (kind != "BlackForestLabsFlux2" && auth == "ApiKey")
                        {
                            headers["api-key"] = credential;
                        }
                        else
                        {
                            throw new ArgumentException("Foundry image auth is invalid.");
                        }
                        var clone = Clone(plan);
                        foreach (var f in new[] { ("Config.Method", (object)"Post"), ("Config.Host", address), ("Config.Uri", address), ("Config.SkipBearerToken", true), ("Config.Body", prompt), ("Config.Headers", headers) })
                        {
                            if (!Put(operation, clone, f.Item1, f.Item2))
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
                    var modelKey = G(config, "ModelKey") ?? G(Settings, "DefaultModelKey");
                    if (modelKey is not string mk || G(G(Settings, "Profiles"), mk) is not object chosen || S(G(chosen, "Route"), "ApiKind") != "OpenAIResponses")
                    {
                        throw new ArgumentException("Foundry profile is not a Responses route.");
                    }
                    var routeChosen = G(chosen, "Route");
                    selected = D("ApiKind", "OpenAIResponses", "DefaultModelKey", mk, "Profiles", D(mk, D("Model", G(chosen, "Model"), "ReasoningEffort", G(chosen, "ReasoningEffort"), "MaxInputTokens", null, "ExplicitPromptCacheSupported", G(chosen, "ExplicitPromptCacheSupported"))), "Address", G(routeChosen, "Address"), "Credential", G(routeChosen, "Credential"), "AuthenticationMode", G(routeChosen, "AuthMode"));
                }
                var text = AzureFoundryResponses.Send(selected, plan, conduction, item, mapped);
                operation.MergeSignal(text);
                if (!text.Failure() && text.HasResult())
                {
                    operation.SetResult(text.GetResult());
                }
                return operation;
            }
            if (activity.Equals("HandleMessage", StringComparison.OrdinalIgnoreCase))
            {
                return Handle(operation, plan, item, conduction, condenser);
            }
            operation.LogMessage("Warning", "Unsupported Activity: " + activity);
            operation.SetResult(null);
            operation.LogMessage("Information", slot + "." + activity + " succeeded.");
        }
        catch (Exception error) { operation.LogMessage("Critical", "Exception in Intelligence_AzureFoundry.Invoke: " + error.Message); }
        return operation;
    }
}