using System.Text.Json;

namespace Orchestrator.Providers.Codex;

internal static class CodexJson
{
    internal static JsonElement Required(JsonElement value, string field, JsonValueKind kind) =>
        Optional(value, field, kind) ?? throw Invalid(field);

    internal static JsonElement? Optional(JsonElement value, string field, JsonValueKind kind)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw Invalid(field);
        if (!value.TryGetProperty(field, out var property) || property.ValueKind == JsonValueKind.Null)
            return null;
        if (property.ValueKind != kind)
            throw Invalid(field);
        return property;
    }

    internal static string RequiredString(JsonElement value, string field) =>
        Required(value, field, JsonValueKind.String).GetString()!;

    internal static string? String(JsonElement value, string field) =>
        Optional(value, field, JsonValueKind.String)?.GetString();

    internal static bool? Boolean(JsonElement value, string field)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw Invalid(field);
        if (!value.TryGetProperty(field, out var property) || property.ValueKind == JsonValueKind.Null)
            return null;
        if (property.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw Invalid(field);
        return property.GetBoolean();
    }

    internal static long? Integer(JsonElement value, string field)
    {
        var property = Optional(value, field, JsonValueKind.Number);
        if (property is null)
            return null;
        if (!property.Value.TryGetInt64(out var integer))
            throw Invalid(field);
        return integer;
    }

    internal static int RequiredInt32(JsonElement value, string field)
    {
        if (!Required(value, field, JsonValueKind.Number).TryGetInt32(out var integer))
            throw Invalid(field);
        return integer;
    }

    internal static DateTimeOffset? Timestamp(JsonElement value, string field)
    {
        if (Integer(value, field) is not { } timestamp)
            return null;
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(timestamp);
        }
        catch (ArgumentOutOfRangeException)
        {
            throw Invalid(field);
        }
    }

    internal static IReadOnlyList<T> ReadArray<T>(JsonElement array, Func<JsonElement, T> project) =>
        Array.AsReadOnly(array.EnumerateArray().Select(project).ToArray());

    internal static CodexProtocolException Invalid(string field) =>
        new(CodexProtocolError.InvalidPayload, $"Codex sent an invalid value for {field}.");
}
