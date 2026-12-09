using System.Globalization;
using System.Text.Json;

namespace Orchestrix.Cli;

internal static class WorkspacePolicyCommand
{
    internal static byte[] Routing(Guid workspace, string operation, string revision, string installation, string fallback,
        string providerList, string fundingList, string[] modelRefs, out Func<JsonElement?, bool> receipt)
    {
        var providers = providerList == "-" ? [] : providerList.Split(',');
        var funding = fundingList == "-" ? [] : fundingList.Split(',');
        if (!Id(operation, out var id) || !Version(revision, out var expected) || !Digest(installation) ||
            fallback is not ("0" or "1") || providers.Length > 64 ||
            providers.Distinct(StringComparer.Ordinal).Count() != providers.Length || !providers.All(WorkspaceProviderCommand.QualifiedReference) ||
            funding.Length > 4 || funding.Distinct(StringComparer.Ordinal).Count() != funding.Length ||
            !funding.All(item => item is "Local" or "Subscription" or "MeteredMonetary" or "PrepaidMonetaryCredit") ||
            modelRefs.Length > 64 || modelRefs.Distinct(StringComparer.Ordinal).Count() != modelRefs.Length || !modelRefs.All(Digest))
            throw new ArgumentException("Invalid workspace routing policy.");
        var maximumFallbacks = fallback[0] - '0';
        Array.Sort(providers, StringComparer.Ordinal);
        Array.Sort(modelRefs, StringComparer.Ordinal);
        Array.Sort(funding, StringComparer.Ordinal);
        receipt = payload => payload is { ValueKind: JsonValueKind.Object } row &&
            Match(row, "workspace", workspace) && Match(row, "operation", id) && Integer(row, "version", 2) &&
            Integer(row, "revision", expected + 1) && Text(row, "installationRevision", installation) &&
            StringArray(row, "allowedProviderRefs", providers) &&
            row.TryGetProperty("routingLimit", out var routing) && routing.ValueKind == JsonValueKind.Object &&
            Integer(routing, "maximumFallbacks", maximumFallbacks) && StringArray(routing, "modelRevisionRefs", modelRefs) &&
            StringArray(routing, "fundingClasses", funding);
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 2);
            writer.WriteString("operation", id);
            writer.WriteNumber("expectedRevision", expected);
            writer.WriteString("expectedInstallationRevision", installation);
            WriteStrings(writer, "allowedProviderRefs", providers);
            writer.WriteStartObject("routingLimit");
            writer.WriteNumber("maximumFallbacks", maximumFallbacks);
            WriteStrings(writer, "modelRevisionRefs", modelRefs);
            WriteStrings(writer, "fundingClasses", funding);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return body.ToArray();
    }

    internal static byte[] Governance(Guid workspace, Guid principal, Guid rule, string operation, string revision, string grant,
        string policyVersion, string policyDigest, string state, string[] expiry, out Func<JsonElement?, bool> receipt)
    {
        if (!Id(operation, out var id) || !Version(revision, out var expected) || !Digest(grant) ||
            !PolicyVersion(policyVersion, out var selected) || !Digest(policyDigest) ||
            state is not ("active" or "withdrawn") || expiry.Length != (state == "active" ? 1 : 0))
            throw new ArgumentException("Invalid governance delegation.");
        DateTimeOffset? expiresAt = null;
        if (expiry is [var cutoff])
        {
            if (!DateTimeOffset.TryParseExact(cutoff, ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFF'Z'"],
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)) throw new ArgumentException("Expected UTC expiry.");
            expiresAt = parsed.ToUniversalTime();
        }
        receipt = payload => payload is { ValueKind: JsonValueKind.Object } row && Match(row, "workspace", workspace) &&
            Match(row, "principal", principal) && Match(row, "rule", rule) && Match(row, "operation", id) &&
            Integer(row, "revision", expected + 1) && Integer(row, "policyVersion", selected) &&
            Text(row, "policyDigest", policyDigest) && Text(row, "grantRevision", grant) && Text(row, "state", state) &&
            row.TryGetProperty("expiresAtUtc", out var expiryValue) && (expiresAt is null
                ? expiryValue.ValueKind == JsonValueKind.Null : expiryValue.ValueKind == JsonValueKind.String &&
                    expiryValue.TryGetDateTimeOffset(out var expiryTime) && expiryTime == expiresAt);
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("operation", id);
            writer.WriteNumber("expectedRevision", expected);
            writer.WriteString("expectedGrantRevision", grant);
            writer.WriteNumber("policyVersion", selected);
            writer.WriteString("policyDigest", policyDigest);
            writer.WriteString("state", state);
            if (expiresAt is { } expiryTime) writer.WriteString("expiresAtUtc", expiryTime);
            else writer.WriteNull("expiresAtUtc");
            writer.WriteEndObject();
        }
        return body.ToArray();
    }

    private static void WriteStrings(Utf8JsonWriter writer, string key, string[] values)
    {
        writer.WriteStartArray(key);
        foreach (var value in values) writer.WriteStringValue(value);
        writer.WriteEndArray();
    }

    internal static bool PolicyVersion(string value, out int version) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out version) && version is >= 1 and <= 1024;

    private static bool Id(string text, out Guid id) => Guid.TryParseExact(text, "D", out id) && id != Guid.Empty;
    private static bool Digest(string text) => text is { Length: 64 } && text.All(char.IsAsciiHexDigitLower);
    private static bool Version(string text, out long revision) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out revision) && revision is >= 0 and < long.MaxValue;
    private static bool Match(JsonElement row, string key, Guid expected) =>
        row.TryGetProperty(key, out var actual) && actual.ValueKind == JsonValueKind.String && actual.TryGetGuid(out var id) && id == expected;
    private static bool Integer(JsonElement row, string key, long expected) =>
        row.TryGetProperty(key, out var actual) && actual.ValueKind == JsonValueKind.Number && actual.TryGetInt64(out var number) && number == expected;
    private static bool Text(JsonElement row, string key, string expected) =>
        row.TryGetProperty(key, out var actual) && actual.ValueKind == JsonValueKind.String && actual.GetString() == expected;
    private static bool StringArray(JsonElement row, string key, string[] expected) =>
        row.TryGetProperty(key, out var actual) && actual.ValueKind == JsonValueKind.Array &&
        actual.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() : null).SequenceEqual(expected);
}
