using System.Text;
using System.Text.Json;

namespace Orchestrix.Worker.Inference;

/// <summary>Portable subset of the two providers' closed-object JSON schema formats.</summary>
public sealed record NativeOutputSchema(string Name, JsonElement Schema)
{
    internal int BudgetBytes => Encoding.UTF8.GetByteCount(Schema.GetRawText()) + Name.Length + 128;

    internal bool Valid() => Name is { Length: > 0 and <= 64 } && Name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') &&
        Schema.ValueKind == JsonValueKind.Object && BudgetBytes <= 4096 && Node(Schema, null, 0) &&
        Schema.GetProperty("type").GetString() == "object";

    internal bool Accepts(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 10 });
            return Node(Schema, doc.RootElement, 0);
        }
        catch (JsonException) { return false; }
    }

    private static bool Node(JsonElement schema, JsonElement? value, int depth)
    {
        if (depth > 6 || schema.ValueKind != JsonValueKind.Object || !schema.TryGetProperty("type", out var type)
            || type.ValueKind != JsonValueKind.String) return false;
        int fields = schema.EnumerateObject().Count();
        switch (type.GetString())
        {
            case "object":
                if (fields != 4 || !schema.TryGetProperty("additionalProperties", out var additional) ||
                    additional.ValueKind != JsonValueKind.False || !schema.TryGetProperty("properties", out var properties) ||
                    properties.ValueKind != JsonValueKind.Object || !schema.TryGetProperty("required", out var required) ||
                    required.ValueKind != JsonValueKind.Array || value is { ValueKind: not JsonValueKind.Object }) return false;
                var names = properties.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
                if (names.Count is < 1 or > 32 || required.GetArrayLength() != names.Count ||
                    required.EnumerateArray().Any(r => r.ValueKind != JsonValueKind.String) ||
                    !names.SetEquals(required.EnumerateArray().Select(r => r.GetString()!)) ||
                    value.HasValue && value.Value.EnumerateObject().Count() != names.Count) return false;
                foreach (var field in properties.EnumerateObject())
                {
                    if (field.Name.Length is < 1 or > 64 || field.Name.Any(char.IsControl)) return false;
                    JsonElement? child = null;
                    if (value.HasValue)
                    {
                        if (!value.Value.TryGetProperty(field.Name, out var actual)) return false;
                        child = actual;
                    }
                    if (!Node(field.Value, child, depth + 1)) return false;
                }
                return true;
            case "array":
                return fields == 2 && schema.TryGetProperty("items", out var items) && Node(items, null, depth + 1) &&
                    (!value.HasValue || value.Value.ValueKind == JsonValueKind.Array &&
                        value.Value.EnumerateArray().All(i => Node(items, i, depth + 1)));
            case "string": return fields == 1 && value is null or { ValueKind: JsonValueKind.String };
            case "number": return fields == 1 && value is null or { ValueKind: JsonValueKind.Number };
            case "integer": return fields == 1 && (value == null || value.Value.ValueKind == JsonValueKind.Number && value.Value.TryGetInt64(out _));
            case "boolean": return fields == 1 && value is null or { ValueKind: JsonValueKind.True or JsonValueKind.False };
            case "null": return fields == 1 && value is null or { ValueKind: JsonValueKind.Null };
            default: return false;
        }
    }
}
