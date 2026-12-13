using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using SignalGraph;
using static SovereignTrust.Adapters.Intelligence.Iv;
namespace SovereignTrust.Adapters.Intelligence;

internal static class OpenAIResponses
{
    internal static void StaticGif(byte[] bytes)
    {
        if (bytes.Length < 14 || !new[] { "GIF87a", "GIF89a" }.Contains(Encoding.ASCII.GetString(bytes, 0, 6), StringComparer.Ordinal))
        {
            throw new ArgumentException("gif-header");
        }
        int offset = 13, frames = 0;
        if ((bytes[10] & 128) != 0)
        {
            offset += 3 * (1 << (1 + (bytes[10] & 7)));
        }
        while (offset < bytes.Length)
        {
            int kind = bytes[offset++];
            if (kind == 59)
            {
                if (frames != 1)
                {
                    throw new ArgumentException("gif-frame");
                }
                return;
            }
            if (kind == 44)
            {
                if (++frames > 1 || offset + 9 > bytes.Length)
                {
                    throw new ArgumentException("gif-frame");
                }
                int packed = bytes[offset + 8];
                offset += 9;
                if ((packed & 128) != 0)
                {
                    offset += 3 * (1 << (1 + (packed & 7)));
                }
                offset++;
            }
            else if (kind == 33)
            {
                offset++;
            }
            else
            {
                throw new ArgumentException("gif-block");
            }
            while (offset < bytes.Length)
            {
                int count = bytes[offset++];
                if (count == 0)
                {
                    break;
                }
                offset += count;
                if (offset > bytes.Length)
                {
                    throw new ArgumentException("gif-subblock");
                }
            }
        }
        throw new ArgumentException("gif-trailer");
    }
    internal static object Image(object row)
    {
        var path = G(row, "MediaPath");
        var url = G(row, "MediaUrl");
        var detail = G(row, "Detail") ?? "auto";
        if (S(row, "MediaType") != "image" || detail is not string d || !new[] { "auto", "low", "high" }.Contains(d, StringComparer.Ordinal) || Nonempty(path) == Nonempty(url))
        {
            throw new ArgumentException("media");
        }
        if (Truth(path))
        {
            var imageFile = new FileInfo((string)path);
            if (!imageFile.Exists || imageFile.Length < 4 || imageFile.Length > 10 * 1024 * 1024)
            {
                throw new ArgumentException("size");
            }
            var bytes = File.ReadAllBytes(imageFile.FullName);
            string mime;
            switch (imageFile.Extension.ToLowerInvariant())
            {
                case ".png":
                    if (bytes.Length < 8 || Convert.ToHexString(bytes.AsSpan(0, 8)) != "89504E470D0A1A0A")
                    {
                        throw new ArgumentException("signature");
                    }
                    mime = "image/png";
                    break;
                case ".jpg":
                case ".jpeg":
                    if (bytes[0] != 255 || bytes[1] != 216 || bytes[^2] != 255 || bytes[^1] != 217)
                    {
                        throw new ArgumentException("signature");
                    }
                    mime = "image/jpeg";
                    break;
                case ".webp":
                    if (bytes.Length < 12 || Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF" || Encoding.ASCII.GetString(bytes, 8, 4) != "WEBP")
                    {
                        throw new ArgumentException("signature");
                    }
                    mime = "image/webp";
                    break;
                case ".gif":
                    StaticGif(bytes);
                    mime = "image/gif";
                    break;
                default:
                    throw new ArgumentException("extension");
            }
            url = "data:" + mime + ";base64," + Convert.ToBase64String(bytes);
        }
        else if (url is not string u || !Uri.TryCreate(u, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.UserInfo != "")
        {
            throw new ArgumentException("url");
        }
        return D("type", "input_image", "image_url", url, "detail", detail);
    }
    internal static Signal Send(object settings, object plan, Signal conduction, IIntelligenceHttpTransport http)
    {
        var operation = SignalGraph.Signal.Start("Invoke-OpenAIResponses", conduction);
        try
        {
            var config = G(plan, "Config");
            if (config == null || G(config, "Model") != null || G(config, "MediaPath") != null || G(config, "MediaUrl") != null)
            {
                throw new ArgumentException("config");
            }
            var key = G(config, "ModelKey") ?? G(settings, "DefaultModelKey");
            if (key is not string k || G(G(settings, "Profiles"), k) is not object profile)
            {
                throw new ArgumentException("model");
            }
            var prompt = G(config, "Prompt");
            var content = G(config, "Content");
            if (prompt != null && content != null)
            {
                throw new ArgumentException("prompt");
            }
            var input = new List<object>();
            var parts = new List<object>();
            if (prompt != null)
            {
                var system = G(prompt, "System");
                if (Nonempty(system))
                {
                    input.Add(D("role", "system", "content", system));
                }
                foreach (var value in A(G(prompt, "Texts")))
                {
                    if (value == null)
                    {
                        continue;
                    }
                    if (value is not string text)
                    {
                        throw new ArgumentException("text");
                    }
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        parts.Add(D("type", "input_text", "text", text));
                    }
                }
                var media = A(G(prompt, "Media")).Where(v => v != null).ToArray();
                if (media.Length > 10)
                {
                    throw new ArgumentException("count");
                }
                foreach (var row in media)
                {
                    parts.Add(Image(row));
                }
            }
            else if (Nonempty(content))
            {
                parts.Add(D("type", "input_text", "text", content));
            }
            if (parts.Count == 0)
            {
                throw new ArgumentException("empty");
            }
            input.Add(D("role", "user", "content", parts.ToArray()));
            var body = D("model", G(profile, "Model"), "input", input.ToArray());
            if (G(profile, "ReasoningEffort") is object effort)
            {
                body["reasoning"] = D("effort", effort);
            }
            if (G(profile, "MaxOutputTokens") is object tokens)
            {
                body["max_output_tokens"] = tokens;
            }
            var json = Json(body, false, 30);
            if (Encoding.UTF8.GetByteCount(json) > 20 * 1024 * 1024)
            {
                throw new ArgumentException("request-size");
            }
            var request = new IntelligenceHttpRequest { Uri = S(settings, "Address"), Body = json };
            request.Headers["Authorization"] = "Bearer " + S(settings, "Credential");
            request.Headers["Content-Type"] = "application/json";
            var reply = http.Send(request, CancellationToken.None);
            if (reply.StatusCode < 200 || reply.StatusCode >= 300)
            {
                operation.LogMessage("Critical", "OpenAI HTTP failure (" + reply.StatusCode + ").");
                return operation;
            }
            var parsed = Parse(reply.Content is byte[] bytes ? Encoding.UTF8.GetString(bytes) : T(reply.Content));
            if (S(parsed, "status") != "completed" || G(parsed, "error") != null || G(parsed, "incomplete_details") != null)
            {
                throw new ArgumentException("status");
            }
            var texts = new List<string>();
            foreach (var entry in A(G(parsed, "output")))
            {
                if (S(entry, "type") != "message" || S(entry, "role") != "assistant")
                {
                    continue;
                }
                foreach (var part in A(G(entry, "content")))
                {
                    if (S(part, "type") == "refusal")
                    {
                        throw new ArgumentException("refusal");
                    }
                    if (S(part, "type") == "output_text" && Nonempty(G(part, "text")))
                    {
                        texts.Add((string)G(part, "text"));
                    }
                }
            }
            if (texts.Count == 0)
            {
                throw new ArgumentException("output");
            }
            operation.SetResult(Normalized(string.Join("\n", texts)));
        }
        catch { operation.LogMessage("Critical", "OpenAI request failed."); }
        return operation;
    }
}