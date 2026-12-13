using System.Text.Json;
using System.Text.RegularExpressions;

namespace ArtifactProcess;
/// <summary>Validator for the closed keyword subset in the supplied contract schemas.</summary>
public sealed class Schema(string schemaText)
{
    private readonly JsonElement root = JsonDocument.Parse(schemaText).RootElement.Clone();
    public void Validate(string text)
    {
        Content.Scan(text);
        using var document = JsonDocument.Parse(text);
        if (!Matches(document.RootElement, root, 0))
            throw new ContractException("SchemaValidation");
    }

    private bool Matches(JsonElement node, JsonElement schema, int depth)
    {
        if (depth > 32)
            throw new ContractException("SchemaDepth");
        foreach (var property in schema.EnumerateObject())
            if (!new[]
            {
                "$schema",
                "$defs",
                "$ref",
                "title",
                "description",
                "type",
                "required",
                "properties",
                "additionalProperties",
                "const",
                "enum",
                "minimum",
                "maximum",
                "minLength",
                "maxLength",
                "pattern",
                "format",
                "anyOf",
                "oneOf",
                "allOf",
                "if",
                "then",
                "else",
                "items",
                "minItems",
                "maxItems"
            }.Contains(property.Name))
                throw new ContractException("UnsupportedSchemaKeyword:" + property.Name);
        if (schema.TryGetProperty("$ref", out var reference))
        {
            string name = reference.GetString()!;
            if (!name.StartsWith("#/$defs/", StringComparison.Ordinal))
                throw new ContractException("UnsupportedSchemaReference");
            if (!Matches(node, root.GetProperty("$defs").GetProperty(name[8..]), depth + 1))
                return false;
        }

        if (schema.TryGetProperty("type", out var type))
        {
            bool valid = type.GetString() switch
            {
                "object" => node.ValueKind == JsonValueKind.Object,
                "array" => node.ValueKind == JsonValueKind.Array,
                "string" => node.ValueKind == JsonValueKind.String,
                "number" => node.ValueKind == JsonValueKind.Number,
                "integer" => node.ValueKind == JsonValueKind.Number && node.TryGetDecimal(out var numericValue) && numericValue == decimal.Truncate(numericValue),
                "boolean" => node.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "null" => node.ValueKind == JsonValueKind.Null,
                _ => false
            };
            if (!valid)
                return false;
        }

        static bool Equal(JsonElement left, JsonElement right) => left.ValueKind == right.ValueKind && (left.ValueKind == JsonValueKind.String ? left.GetString() == right.GetString() : left.GetRawText() == right.GetRawText());
        if (schema.TryGetProperty("const", out var constant) && !Equal(node, constant))
            return false;
        if (schema.TryGetProperty("enum", out var values) && !values.EnumerateArray().Any(enumValue => Equal(node, enumValue)))
            return false;
        if (schema.TryGetProperty("oneOf", out var one) && one.EnumerateArray().Count(subschema => Matches(node, subschema, depth + 1)) != 1)
            return false;
        if (schema.TryGetProperty("allOf", out var all) && !all.EnumerateArray().All(subschema => Matches(node, subschema, depth + 1)))
            return false;
        if (schema.TryGetProperty("anyOf", out var any) && !any.EnumerateArray().Any(subschema => Matches(node, subschema, depth + 1)))
            return false;
        if (schema.TryGetProperty("if", out var condition) && schema.TryGetProperty(Matches(node, condition, depth + 1) ? "then" : "else", out var branch) && !Matches(node, branch, depth + 1))
            return false;
        if (node.ValueKind == JsonValueKind.String)
        {
            string value = node.GetString()!;
            if (schema.TryGetProperty("minLength", out var minimum) && value.Length < minimum.GetInt32() || schema.TryGetProperty("maxLength", out var maximum) && value.Length > maximum.GetInt32())
                return false;
            if (schema.TryGetProperty("pattern", out var pattern) && !Regex.IsMatch(value, pattern.GetString()!, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
                return false;
            if (schema.TryGetProperty("format", out var format) && format.GetString() == "date-time" && !DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out _))
                return false;
        }

        if (node.ValueKind == JsonValueKind.Number)
        {
            if (schema.TryGetProperty("minimum", out var minimum) && node.GetDecimal() < minimum.GetDecimal() || schema.TryGetProperty("maximum", out var maximum) && node.GetDecimal() > maximum.GetDecimal())
                return false;
        }

        if (node.ValueKind == JsonValueKind.Object)
        {
            if (schema.TryGetProperty("required", out var required) && required.EnumerateArray().Any(n => !node.TryGetProperty(n.GetString()!, out _)))
                return false;
            bool hasProperties = schema.TryGetProperty("properties", out var properties);
            foreach (var property in node.EnumerateObject())
            {
                if (hasProperties && properties.TryGetProperty(property.Name, out var rule))
                {
                    if (!Matches(property.Value, rule, depth + 1))
                        return false;
                }
                else if (schema.TryGetProperty("additionalProperties", out var additional) && additional.ValueKind == JsonValueKind.False)
                    return false;
            }
        }

        if (node.ValueKind == JsonValueKind.Array)
        {
            if (schema.TryGetProperty("minItems", out var minimum) && node.GetArrayLength() < minimum.GetInt32() || schema.TryGetProperty("maxItems", out var maximum) && node.GetArrayLength() > maximum.GetInt32())
                return false;
            if (schema.TryGetProperty("items", out var items) && node.EnumerateArray().Any(n => !Matches(n, items, depth + 1)))
                return false;
        }

        return true;
    }
}
