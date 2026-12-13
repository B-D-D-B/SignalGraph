using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace ArtifactProcess;
public static class Requests
{
    public static bool SameOperationId(string? left, string? right) => Guid.TryParse(left, out var a) && Guid.TryParse(right, out var b) && a == b;
    public static readonly string[] ApplyOrder = ["ContractVersion", "SourceCode", "ArtifactName", "DocumentKind", "PartName", "Action", "PartVersion", "HashVersion", "MappingVersion", "SourcePath", "JsonText", "SourceByteHash", "SourceEncoding", "SourceRevision", "SourceModifiedUtc", "ContentHash", "ExpectedPartHeadVersion", "ExpectedArtifactVersion", "Reason", "SourceEventReference"];
    public static JsonObject Apply(string source, string artifact, string part, string text, string? head = null, Guid? operation = null)
    {
        var definition = Content.Part(part);
        return new JsonObject
        {
            ["ContractVersion"] = 4,
            ["OperationId"] = (operation ?? Guid.NewGuid()).ToString(),
            ["SourceCode"] = source,
            ["ArtifactName"] = artifact,
            ["DocumentKind"] = definition.Kind,
            ["PartName"] = part,
            ["Action"] = "Apply",
            ["PartVersion"] = 1,
            ["HashVersion"] = 1,
            ["MappingVersion"] = 4,
            ["SourcePath"] = artifact + definition.Suffix + ".Json",
            ["JsonText"] = text,
            ["SourceByteHash"] = Content.SourceHash(text),
            ["SourceEncoding"] = "Utf8",
            ["SourceRevision"] = null,
            ["SourceModifiedUtc"] = null,
            ["ContentHash"] = Content.PartHash(text, part),
            ["ExpectedPartHeadVersion"] = head,
            ["ExpectedArtifactVersion"] = null,
            ["Reason"] = null,
            ["SourceEventReference"] = null
        };
    }

    public static void ValidateIdentity(JsonObject request)
    {
        if (request.Count != ApplyOrder.Length + 1 || ApplyOrder.Any(k => !request.ContainsKey(k)) || !request.ContainsKey("OperationId"))
            throw new ContractException("InvalidEnvelope");
        _ = Guid.Parse((string)request["OperationId"]!);
        var part = Content.Part((string)request["PartName"]!);
        if ((string? )request["DocumentKind"] != part.Kind || (int? )request["ContractVersion"] != 4 || (int? )request["PartVersion"] != 1 || (int? )request["HashVersion"] != 1 || (int? )request["MappingVersion"] != 4)
            throw new ContractException("UnsupportedMigration");
        if ((string? )request["Action"] is not ("Apply" or "RemovePart" or "RestorePart"))
            throw new ContractException("InvalidEnvelope");
        foreach (string key in new[]
        {
            "ExpectedPartHeadVersion",
            "ExpectedArtifactVersion"
        })
            if (request[key] is not null)
            {
                string value = (string)request[key]!;
                byte[] bytes = Convert.FromBase64String(value);
                if (bytes.Length != 8 || Convert.ToBase64String(bytes) != value)
                    throw new ContractException("InvalidEnvelope");
            }
    }

    // SQL FOR JSON escapes '/', unlike System.Text.Json. Use the SQL spelling for parity.
    public static string SqlString(string value)
    {
        var b = new StringBuilder("\"");
        foreach (char character in value)
            b.Append(character switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '/' => "\\/",
                '\b' => "\\b",
                '\f' => "\\f",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ => character < 32 ? "\\u" + ((int)character).ToString("x4", CultureInfo.InvariantCulture) : character.ToString()});
        return b.Append('"').ToString();
    }

    public static string CanonicalApply(JsonObject request)
    {
        ValidateIdentity(request);
        var fields = new List<string>();
        foreach (string key in ApplyOrder)
        {
            var node = request[key];
            string value = "null";
            if (node is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var text))
            {
                if (key == "SourceModifiedUtc")
                    text = DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);
                if (key is "ContentHash" or "SourceByteHash")
                    text = text.ToUpperInvariant();
                value = SqlString(text);
            }
            else if (node is not null)
                value = node.ToJsonString(Content.JsonOptions);
            fields.Add(SqlString(key) + ":" + value);
        }

        return "{" + string.Join(',', fields) + "}";
    }
}
