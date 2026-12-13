using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ArtifactProcess;
public sealed class ContractException(string code) : Exception(code);
public sealed record Definition(string Name, string Kind, string Suffix, string[] Selectors);
public static class Content
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    public static readonly UTF8Encoding Utf8 = new(false, true);
    public static readonly Definition Core = new("Artifact-Core", "Main", "", ["/Identity/FullName", "/Identity/ID", "/Identity/Code", "/Identity/RefTag", "/Identity/ECode", "/Identity/EID", "/Identity/EStamp", "/Meta/Name", "/Meta/Title", "/Meta/Type", "/Meta/Classification", "/Meta/Artist", "/Meta/MediaType", "/Meta/Phase", "/Meta/SchemaVersion"]);
    public static readonly Definition Environments = new("Semantic-Environments", "Semantic", "_Semantic", ["/Semantic/Environments"]);
    public static Definition Part(string name) => name switch
    {
        "Artifact-Core" => Core,
        "Semantic-Environments" => Environments,
        _ => throw new ContractException("UnsupportedMigration")};
    public static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    public static string TextHash(string text) => Hash(Encoding.Unicode.GetBytes(text));
    public static byte[] SourceBytes(string text, string encoding)
    {
        byte[] bytes = Utf8.GetBytes(text);
        return encoding switch
        {
            "Utf8" => bytes,
            "Utf8Bom" => [0xEF, 0xBB, 0xBF, ..bytes],
            _ => throw new ContractException("InvalidEncoding")};
    }

    public static string SourceHash(string text, string encoding = "Utf8") => Hash(SourceBytes(text, encoding));
    public static void Unicode(string value)
    {
        for (int i = 0; i < value.Length; i++)
            if (char.IsHighSurrogate(value[i]))
            {
                if (++i == value.Length || !char.IsLowSurrogate(value[i]))
                    throw new ContractException("InvalidUnicode");
            }
            else if (char.IsLowSurrogate(value[i]))
                throw new ContractException("InvalidUnicode");
    }

    public static Dictionary<string, JsonElement> Scan(string text, bool requireObject = true)
    {
        if (text.Length > 8 * 1024 * 1024)
            throw new ContractException("TextLimit");
        Unicode(text);
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 64 });
        if (requireObject && document.RootElement.ValueKind != JsonValueKind.Object)
            throw new ContractException("InvalidRoot");
        var nodes = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        void Walk(JsonElement value, string path)
        {
            if (path.Length > 512 || nodes.Count >= 100000)
                throw new ContractException("NodePointerLimit");
            if (!nodes.TryAdd(path, value.Clone()))
                throw new ContractException("DuplicateProperty");
            if (value.ValueKind == JsonValueKind.Object)
            {
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in value.EnumerateObject())
                {
                    Unicode(property.Name);
                    if (!keys.Add(property.Name))
                        throw new ContractException("DuplicateProperty");
                    Walk(property.Value, path + "/" + property.Name.Replace("~", "~0").Replace("/", "~1"));
                }
            }
            else if (value.ValueKind == JsonValueKind.Array)
            {
                int i = 0;
                foreach (var child in value.EnumerateArray())
                    Walk(child, path + "/" + i++);
            }
            else if (value.ValueKind == JsonValueKind.String)
            {
                try
                {
                    Unicode(value.GetString()!);
                }
                catch (InvalidOperationException)
                {
                    throw new ContractException("InvalidUnicode");
                }
            }
        }

        Walk(document.RootElement, "");
        return nodes;
    }

    public static string PartHash(string text, IEnumerable<string> selectors)
    {
        var nodes = Scan(text);
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, Encoding.Unicode, true);
        writer.Write(Encoding.Unicode.GetBytes("ArtifactPartHashV1"));
        foreach (var pointer in selectors.Order(StringComparer.Ordinal))
        {
            if (pointer.Length > 512)
                throw new ContractException("PointerLimit");
            bool found = nodes.TryGetValue(pointer, out var node);
            string token = found ? (pointer == "" ? text : node.GetRawText()) : "";
            writer.Write((uint)pointer.Length);
            writer.Write(Encoding.Unicode.GetBytes(pointer));
            writer.Write((byte)(found ? 1 : 0));
            writer.Write((uint)token.Length);
            writer.Write(Encoding.Unicode.GetBytes(token));
        }

        writer.Flush();
        return Hash(buffer.ToArray());
    }

    public static string PartHash(string text, string part) => PartHash(text, Part(part).Selectors);
    // Exact base-10 arithmetic avoids decimal conversion silently rounding a token.
    public static BigInteger ScaledNumber(string token, int precision, int scale)
    {
        int exponentMarker = token.IndexOfAny(['e', 'E']);
        string mantissa = exponentMarker < 0 ? token : token[..exponentMarker];
        int exponent = 0;
        if (exponentMarker >= 0 && !int.TryParse(token[(exponentMarker + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
            exponent = token[exponentMarker + 1] == '-' ? int.MinValue : int.MaxValue;
        bool negative = mantissa.StartsWith('-');
        if (negative)
            mantissa = mantissa[1..];
        int dot = mantissa.IndexOf('.');
        int fractional = dot < 0 ? 0 : mantissa.Length - dot - 1;
        string digits = mantissa.Replace(".", "").TrimStart('0');
        if (digits.Length == 0)
            return BigInteger.Zero;
        long power = (long)exponent - fractional + scale;
        if (power < 0)
        {
            long remove = -power;
            if (remove > digits.Length || digits[^((int)remove)..].Any(c => c != '0'))
                throw new ContractException("PrecisionLoss");
            digits = digits[..^((int)remove)];
            power = 0;
        }

        if (digits.Length + power > precision)
            throw new ContractException("NumericOutOfRange");
        var value = BigInteger.Parse(digits + new string ('0', (int)power), CultureInfo.InvariantCulture);
        return negative ? -value : value;
    }

    public static void ValidateSource(string text, string part, string name, string path, string encoding, string byteHash)
    {
        var definition = Part(part);
        ValidatePath(path, name + definition.Suffix + ".Json");
        var bytes = SourceBytes(text, encoding);
        if (bytes.Length > 8 * 1024 * 1024)
            throw new ContractException("ByteLimit");
        if (Hash(bytes) != byteHash)
            throw new ContractException("SourceHashMismatch");
        var nodes = Scan(text);
        if (part == Core.Name)
        {
            String(nodes, "/Identity/FullName", 256, true, true);
            if (nodes["/Identity/FullName"].GetString() != name)
                throw new ContractException("IdentityMismatch");
            foreach (var(pointer, width)in new (string, int)[]
            {
                ("/Identity/Code", 64),
                ("/Identity/RefTag", 128),
                ("/Identity/ECode", 64),
                ("/Identity/EStamp", 512),
                ("/Meta/Name", 128),
                ("/Meta/Title", 512),
                ("/Meta/Type", 64),
                ("/Meta/Classification", 64),
                ("/Meta/Artist", 256),
                ("/Meta/MediaType", 64),
                ("/Meta/Phase", 64)
            })
                String(nodes, pointer, width);
            foreach (var(pointer, precision)in new (string, int)[]
            {
                ("/Identity/ID", 19),
                ("/Identity/EID", 38),
                ("/Meta/SchemaVersion", 10)
            })
                if (nodes.TryGetValue(pointer, out var value) && value.ValueKind != JsonValueKind.Null)
                {
                    if (value.ValueKind != JsonValueKind.Number)
                        throw new ContractException("InvalidKnownType");
                    var number = ScaledNumber(value.GetRawText(), precision, 0);
                    if (pointer.EndsWith("/ID") && (number < long.MinValue || number > long.MaxValue) || pointer.EndsWith("/SchemaVersion") && (number < int.MinValue || number > int.MaxValue))
                        throw new ContractException("NumericOutOfRange");
                }
        }
        else
        {
            if (!nodes.TryGetValue("/Semantic/Environments", out var array))
                throw new ContractException("MissingSource");
            if (array.ValueKind != JsonValueKind.Array)
                throw new ContractException("InvalidKnownType");
            int i = 0;
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    throw new ContractException("InvalidKnownType");
                string p = "/Semantic/Environments/" + i++;
                String(nodes, p + "/Name", 64, true, true);
                String(nodes, p + "/Title", 512);
                String(nodes, p + "/Item", int.MaxValue);
                String(nodes, p + "/ItemCategory", 256);
                if (nodes.TryGetValue(p + "/Score", out var score) && score.ValueKind != JsonValueKind.Null)
                {
                    if (score.ValueKind != JsonValueKind.Number)
                        throw new ContractException("InvalidKnownType");
                    var number = ScaledNumber(score.GetRawText(), 19, 12);
                    if (number < 0 || number > BigInteger.Pow(10, 12))
                        throw new ContractException("NumericOutOfRange");
                }
            }
        }
    }

    private static void String(Dictionary<string, JsonElement> nodes, string pointer, int width, bool required = false, bool code = false)
    {
        if (!nodes.TryGetValue(pointer, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            if (required)
                throw new ContractException("MissingRequiredIdentity");
            return;
        }

        if (value.ValueKind != JsonValueKind.String)
            throw new ContractException("InvalidKnownType");
        string stringValue = value.GetString()!;
        if (stringValue.Length > width)
            throw new ContractException("ValueTooLong");
        if (code && (stringValue.Length == 0 || stringValue.Trim() != stringValue))
            throw new ContractException("InvalidIdentity");
    }

    public static void ValidatePath(string path, string filename)
    {
        if (path.Length > 2048 || path.Contains('\\') || path.Contains(':') || path.StartsWith('/') || path.Split('/').Any(x => x is "" or "." or ".." || x.Equals("Working", StringComparison.OrdinalIgnoreCase) || x.Equals("Archive", StringComparison.OrdinalIgnoreCase) || x.Equals("Archives", StringComparison.OrdinalIgnoreCase)) || path.Split('/')[^1] != filename)
            throw new ContractException("InvalidSourcePath");
    }

    // Patch selected leaves in a fresh document; unknown fields survive structurally.
    public static string Merge(string fresh, string candidate, string part)
    {
        Scan(fresh);
        Scan(candidate);
        using var current = JsonDocument.Parse(fresh);
        using var incoming = JsonDocument.Parse(candidate);
        string[] selectors = Part(part).Selectors;
        string Rewrite(JsonElement source, JsonElement replacement, string prefix)
        {
            if (source.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined) || replacement.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined))
                throw new ContractException("InvalidKnownType");
            var names = new List<string>();
            if (source.ValueKind == JsonValueKind.Object)
                names.AddRange(source.EnumerateObject().Select(p => p.Name));
            foreach (var p in selectors.Where(p => p.StartsWith(prefix + "/", StringComparison.Ordinal)).Select(p => p[(prefix.Length + 1)..].Split('/')[0]).Distinct())
                if (!names.Contains(p, StringComparer.Ordinal))
                    names.Add(p);
            var fields = new List<string>();
            foreach (string name in names)
            {
                string pointer = prefix + "/" + name.Replace("~", "~0").Replace("/", "~1");
                JsonElement sourceNode = default, replacementNode = default;
                if (source.ValueKind == JsonValueKind.Object)
                    source.TryGetProperty(name, out sourceNode);
                if (replacement.ValueKind == JsonValueKind.Object)
                    replacement.TryGetProperty(name, out replacementNode);
                string? raw;
                if (selectors.Contains(pointer, StringComparer.Ordinal))
                    raw = replacementNode.ValueKind == JsonValueKind.Undefined ? null : replacementNode.GetRawText();
                else if (selectors.Any(p => p.StartsWith(pointer + "/", StringComparison.Ordinal)))
                    raw = Rewrite(sourceNode, replacementNode, pointer);
                else
                    raw = sourceNode.ValueKind == JsonValueKind.Undefined ? null : sourceNode.GetRawText();
                if (raw is not null)
                    fields.Add(JsonSerializer.Serialize(name, JsonOptions) + ":" + raw);
            }

            return "{" + string.Join(',', fields) + "}";
        }

        return Rewrite(current.RootElement, incoming.RootElement, "");
    }

    public static string Freshness(JsonObject part)
    {
        var ingestion = part["Ingestion"]!;
        var content = part["Content"]!;
        if ((string? )ingestion["VerificationStatus"] != "Verified")
            return "Unknown";
        if ((string? )ingestion["State"] == "Removed")
            return "Removed";
        string? status = (string? )content["Status"];
        if (status == "Unknown")
            return "Unknown";
        if (status == "Invalid")
            return "SourceInvalid";
        if (status == "Missing")
            return "MissingSource";
        if ((string? )ingestion["State"] == "Absent")
            return "NotIngested";
        var receipt = ingestion["LastSuccess"];
        if (receipt is null || (int? )receipt["PartVersion"] != (int? )content["PartVersion"] || (int? )receipt["HashVersion"] != (int? )content["HashVersion"] || (int? )receipt["MappingVersion"] != 4)
            return "ReprojectRequired";
        return (string? )receipt["ContentHash"] == (string? )content["ContentHash"] ? "Current" : "Changed";
    }
}
