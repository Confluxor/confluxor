using System.Globalization;
using System.Text.Json;

namespace Confluxor.Cli;

internal static class SubscriptionInputLimitCommand
{
    internal const string InstallationPath = "api/v1/platform/provider-configuration/input-limits";
    // A route's own limit may exceed the range of a stored installation override.
    // It is the product's request bound, PersonalBuildTechnicalBounds.RequestBytes.
    internal const int Maximum = 768 * 1024;
    internal const int MaximumStored = 256 * 1024;
    private const int MaximumRoutes = 64;
    internal sealed record Limit(string Provider, int Words, int Bytes);

    internal static byte[] Installation(string operation, string expected, string provider, string words, string bytes,
        out Func<JsonElement?, bool> receipt)
    {
        var (id, revision) = Operation(operation, expected);
        var limit = Parse(provider, words, bytes, MaximumStored);
        receipt = payload => InstallationView(payload, revision + 1, limit);
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("operation", id);
            writer.WriteNumber("expectedRevision", revision);
            WriteFields(writer, limit);
            writer.WriteEndObject();
        }
        return body.ToArray();
    }

    internal static byte[] Workspace(Guid workspace, string operation, string expected, string installation,
        string effective, string[] values, out Func<JsonElement?, bool> receipt)
    {
        var (id, revision) = Operation(operation, expected);
        var providers = effective == "-" ? [] : effective.Split(',');
        if (installation.Length != 64 || !installation.All(char.IsAsciiHexDigitLower) ||
            providers.Length > MaximumRoutes || !providers.All(WorkspaceProviderCommand.QualifiedReference) ||
            providers.Distinct(StringComparer.Ordinal).Count() != providers.Length ||
            values.Length % 3 != 0 || values.Length / 3 > MaximumRoutes)
            throw new ArgumentException("Invalid workspace subscription input limits.");
        var limits = values.Chunk(3).Select(item => Parse(item[0], item[1], item[2], Maximum)).ToArray();
        if (limits.Select(limit => limit.Provider).Distinct(StringComparer.Ordinal).Count() != limits.Length)
            throw new ArgumentException("Duplicate subscription provider references.");
        receipt = payload => payload is { ValueKind: JsonValueKind.Object } row &&
            Number(row, "version", 1) && Number(row, "revision", revision + 1) &&
            Identity(row, "operation", id) && Identity(row, "workspace", workspace) &&
            Text(row, "installationRevision") == installation && RetainsEligibility(row, providers) &&
            row.TryGetProperty("subscriptionInputLimitOverrides", out var entries) &&
            TryReadLimits(entries, false, out var saved) &&
            saved.SetEquals(limits);
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("operation", id);
            writer.WriteNumber("expectedRevision", revision);
            writer.WriteString("expectedInstallationRevision", installation);
            writer.WriteBoolean("preserveProviderEligibility", true);
            writer.WriteStartArray("allowedProviderRefs");
            foreach (var provider in providers) writer.WriteStringValue(provider);
            writer.WriteEndArray();
            writer.WriteStartArray("subscriptionInputLimitOverrides");
            foreach (var limit in limits)
            {
                writer.WriteStartObject();
                WriteFields(writer, limit);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return body.ToArray();
    }

    internal static bool ReadInstallation(JsonElement? payload) => InstallationView(payload, null, null);

    private static bool RetainsEligibility(JsonElement row, string[] effective)
    {
        if (!row.TryGetProperty("allowedProviderRefs", out var allowlist)) return false;
        if (allowlist.ValueKind == JsonValueKind.Null) return true;
        if (allowlist.ValueKind != JsonValueKind.Array || allowlist.GetArrayLength() > MaximumRoutes) return false;
        var refs = new HashSet<string>(StringComparer.Ordinal);
        return allowlist.EnumerateArray().All(entry => entry.ValueKind == JsonValueKind.String &&
            entry.GetString() is { } provider && WorkspaceProviderCommand.QualifiedReference(provider) && refs.Add(provider)) &&
            effective.All(refs.Contains);
    }

    private static bool InstallationView(JsonElement? payload, long? revision, Limit? limit)
    {
        if (payload is not { ValueKind: JsonValueKind.Object } row || !Number(row, "version", 1) ||
            !row.TryGetProperty("revision", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt64(out var actual) || actual < 0 || revision is not null && actual != revision ||
            !row.TryGetProperty("routes", out var routes) || !TryReadLimits(routes, true, out var limits))
            return false;
        return limit is null || limits.Contains(limit) &&
            routes.EnumerateArray().Any(entry => Text(entry, "provider") == limit.Provider && Text(entry, "source") == "route");
    }

    private static bool TryReadLimits(JsonElement entries, bool installation, out HashSet<Limit> limits)
    {
        limits = [];
        if (entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() > MaximumRoutes)
            return false;
        var providers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in entries.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || Text(row, "provider") is not { } provider ||
                !WorkspaceProviderCommand.QualifiedReference(provider) || !providers.Add(provider) ||
                !ReadValue(row, "maximumWords", out var words) || !ReadValue(row, "maximumSerializedBytes", out var bytes) ||
                installation && Text(row, "source") is not ("default" or "route"))
                return false;
            limits.Add(new(provider, words, bytes));
        }
        return true;
    }

    private static (Guid Id, long Revision) Operation(string operation, string expected)
    {
        if (!Guid.TryParseExact(operation, "D", out var id) || id == Guid.Empty ||
            !long.TryParse(expected, NumberStyles.None, CultureInfo.InvariantCulture, out var revision) ||
            revision is < 0 or long.MaxValue)
            throw new ArgumentException("Invalid subscription input limit operation or revision.");
        return (id, revision);
    }

    private static Limit Parse(string provider, string words, string bytes, int maximum)
    {
        if (!WorkspaceProviderCommand.QualifiedReference(provider) ||
            !int.TryParse(words, NumberStyles.None, CultureInfo.InvariantCulture, out var maximumWords) ||
            !int.TryParse(bytes, NumberStyles.None, CultureInfo.InvariantCulture, out var maximumBytes) ||
            maximumWords < 1 || maximumWords > maximum || maximumBytes < 1 || maximumBytes > maximum)
            throw new ArgumentException("Invalid subscription input limit.");
        return new(provider, maximumWords, maximumBytes);
    }

    private static void WriteFields(Utf8JsonWriter writer, Limit limit)
    {
        writer.WriteString("provider", limit.Provider);
        writer.WriteNumber("maximumWords", limit.Words);
        writer.WriteNumber("maximumSerializedBytes", limit.Bytes);
    }

    private static bool ReadValue(JsonElement row, string property, out int number)
    {
        number = 0;
        return row.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt32(out number) && number is >= 1 and <= Maximum;
    }

    private static string? Text(JsonElement row, string property) =>
        row.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static bool Number(JsonElement row, string property, long expected) =>
        row.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out var actual) && actual == expected;
    private static bool Identity(JsonElement row, string property, Guid expected) =>
        row.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String &&
        value.TryGetGuid(out var actual) && actual == expected;
}
