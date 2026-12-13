using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using static SovereignTrust.Adapters.Intelligence.Iv;
namespace SovereignTrust.Adapters.Intelligence;

internal sealed class CodexRequest
{
    internal string Text, ModelKey, Model, Effort, SchemaJson; internal object[] Media = Array.Empty<object>();
}
internal static class CodexPrompt
{
    static void Allowed(object value, string[] names, string context)
    {
        if (!Object(value) || Keys(value).Any(k => !names.Contains(k, StringComparer.Ordinal)))
        {
            throw new ArgumentException("Unsupported " + context + " member.");
        }
    }
    internal static string Schema(object value)
    {
        if (!Object(value))
        {
            throw new ArgumentException("OutputSchema must be an object.");
        }
        Allowed(value, new[] { "$schema", "type", "properties", "required", "additionalProperties" }, "OutputSchema");
        if (H(value, "$schema") && G(value, "$schema") is not string id || H(value, "$schema") && S(value, "$schema") != "https://json-schema.org/draft/2020-12/schema" || G(value, "type") is not string type || type != "object" || G(value, "additionalProperties") is not false)
        {
            throw new ArgumentException("OutputSchema must be a flat closed object.");
        }
        var properties = G(value, "properties");
        if (!Object(properties))
        {
            throw new ArgumentException("OutputSchema properties are required.");
        }
        var names = Keys(properties);
        if (names.Length > 256 || names.Sum(n => n.Length) > 16384)
        {
            throw new ArgumentException("OutputSchema property limit exceeded.");
        }
        var required = G(value, "required");
        if (required is string || required is not IEnumerable)
        {
            throw new ArgumentException("OutputSchema required list is invalid.");
        }
        var list = A(required);
        if (list.Length != names.Length || list.Select(T).Distinct(StringComparer.Ordinal).Count() != names.Length)
        {
            throw new ArgumentException("OutputSchema requires every property exactly once.");
        }
        foreach (var name in names)
        {
            var p = G(properties, name);
            if (!Object(p) || Keys(p).Length != 1 || !H(p, "type") || G(p, "type") is not string ptype || !new[] { "string", "integer", "number", "boolean", "null" }.Contains(ptype, StringComparer.Ordinal))
            {
                throw new ArgumentException("OutputSchema property type is unsupported.");
            }
        }
        foreach (var n in list)
        {
            if (n is not string s || !names.Contains(s, StringComparer.Ordinal))
            {
                throw new ArgumentException("OutputSchema required list is invalid.");
            }
        }
        return Json(value, false, 10);
    }
    internal static CodexRequest Resolve(object cfg, CodexRuntime runtime)
    {
        if (cfg == null)
        {
            throw new ArgumentException("CodexCLI requires Plan.Config.");
        }
        var request = new CodexRequest();
        if (runtime.V2)
        {
            Fields(cfg, new[] { "Profile", "Prompt" }, new[] { "Profile", "Prompt" });
            if (Keys(cfg).Length != 2)
            {
                throw new ArgumentException("CodexCLI v2 Config is invalid.");
            }
            var selector = G(cfg, "Profile");
            Fields(selector, new[] { "Key" }, new[] { "Key" });
            var key = Required(G(selector, "Key"));
            if (!runtime.Profiles.ContainsKey(key))
            {
                throw new ArgumentException("CodexCLI v2 Profile.Key is not configured.");
            }
            request.Text = Required(G(cfg, "Prompt"));
            request.ModelKey = key;
        }
        else
        {
            Allowed(cfg, new[] { "Prompt", "Content", "ModelKey", "OutputSchema", "Break" }, "Config");
            var content = G(cfg, "Content");
            if (content != null && content is not string)
            {
                throw new ArgumentException("Config.Content must be text.");
            }
            var prompt = G(cfg, "Prompt");
            bool has = prompt != null && (prompt is not string s || !string.IsNullOrWhiteSpace(s));
            if (has && !string.IsNullOrWhiteSpace(T(content)))
            {
                throw new ArgumentException("Config.Prompt and Config.Content are ambiguous.");
            }
            if (prompt is string text)
            {
                request.Text = text;
            }
            else if (prompt != null)
            {
                Allowed(prompt, new[] { "System", "Texts", "Media" }, "Prompt");
                var pieces = new List<string>();
                var system = G(prompt, "System");
                if (system != null && system is not string)
                {
                    throw new ArgumentException("Prompt.System must be text.");
                }
                if (!string.IsNullOrWhiteSpace(T(system)))
                {
                    pieces.Add("System:\n" + T(system));
                }
                var texts = G(prompt, "Texts");
                if (texts != null)
                {
                    if (texts is string || texts is not IEnumerable)
                    {
                        throw new ArgumentException("Prompt.Texts must be a list.");
                    }
                    foreach (var row in A(texts))
                    {
                        if (row != null && row is not string)
                        {
                            throw new ArgumentException("Prompt.Texts items must be text.");
                        }
                        if (!string.IsNullOrWhiteSpace(T(row)))
                        {
                            pieces.Add(T(row));
                        }
                    }
                }
                request.Text = string.Join("\n\n", pieces);
                var media = G(prompt, "Media");
                if (media != null)
                {
                    if (media is string || media is not IEnumerable)
                    {
                        throw new ArgumentException("Prompt.Media must be a list.");
                    }
                    request.Media = A(media);
                }
            }
            else if (!string.IsNullOrWhiteSpace(T(content)))
            {
                request.Text = T(content);
            }
            var selected = G(cfg, "ModelKey");
            if (selected != null && !Nonempty(selected))
            {
                throw new ArgumentException("Config.ModelKey must be nonblank text.");
            }
            request.ModelKey = selected as string ?? runtime.DefaultKey;
            if (!runtime.Profiles.ContainsKey(request.ModelKey))
            {
                throw new ArgumentException("CodexCLI model profile is unavailable.");
            }
            if (G(cfg, "OutputSchema") is object schema)
            {
                request.SchemaJson = Schema(schema);
            }
        }
        if (string.IsNullOrWhiteSpace(request.Text) && request.Media.Length == 0)
        {
            throw new ArgumentException("CodexCLI prompt is empty.");
        }
        if (Encoding.UTF8.GetByteCount(request.Text ?? "") + Encoding.UTF8.GetByteCount(request.SchemaJson ?? "") > runtime.Limits["MaxPromptBytes"])
        {
            throw new ArgumentException("CodexCLI prompt exceeds the configured limit.");
        }
        var profile = runtime.Profiles[request.ModelKey];
        request.Model = S(profile, "Model");
        request.Effort = S(profile, "ReasoningEffort");
        return request;
    }
}