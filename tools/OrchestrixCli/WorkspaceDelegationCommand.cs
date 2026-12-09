using System.Globalization;
using System.Text.Json;

namespace Orchestrix.Cli;

internal static class WorkspaceDelegationCommand
{
    internal sealed record Receipt(Guid Workspace, Guid Principal, Guid Operation, long Revision);

    internal static byte[] Encode(Guid workspace, string operation, string principal, string expected, string grant,
        string state, string[] expiry, out Receipt receipt)
    {
        if (workspace == Guid.Empty || !Guid.TryParseExact(operation, "D", out var command) || command == Guid.Empty ||
            !Guid.TryParseExact(principal, "D", out var target) || target == Guid.Empty ||
            !long.TryParse(expected, NumberStyles.None, CultureInfo.InvariantCulture, out var revision) ||
            revision is < 0 or long.MaxValue || grant.Length != 64 || !grant.All(char.IsAsciiHexDigitLower) ||
            state is not ("active" or "withdrawn") || expiry.Length > 1 || state == "withdrawn" && expiry.Length != 0)
            throw new ArgumentException("Invalid provider delegation command.");
        DateTimeOffset? cutoff = null;
        if (expiry is [var value])
        {
            if (!value.EndsWith('Z') || !DateTimeOffset.TryParseExact(value, ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFF'Z'"],
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
                throw new ArgumentException("Expected an exact UTC expiry.");
            cutoff = parsed.ToUniversalTime();
        }

        receipt = new(workspace, target, command, revision + 1);
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("operation", command);
            writer.WriteString("principal", target);
            writer.WriteString("resource", workspace);
            writer.WriteStartArray("operations");
            writer.WriteStringValue("workspace.providers.read");
            writer.WriteEndArray();
            writer.WriteNumber("expectedRevision", revision);
            writer.WriteString("expectedGrantRevision", grant);
            writer.WriteString("state", state);
            if (cutoff is { } expires) writer.WriteString("expiresAtUtc", expires);
            writer.WriteEndObject();
        }
        return body.ToArray();
    }

    internal static bool MatchesReceipt(JsonElement? payload, Receipt expected) =>
        payload is { ValueKind: JsonValueKind.Object } body && body.EnumerateObject().Count() == 4 &&
        MatchesId(body, "workspace", expected.Workspace) && MatchesId(body, "principal", expected.Principal) &&
        MatchesId(body, "operation", expected.Operation) && body.TryGetProperty("revision", out var revision) &&
        revision.ValueKind == JsonValueKind.Number && revision.TryGetInt64(out var selected) && selected == expected.Revision;

    private static bool MatchesId(JsonElement body, string field, Guid expected) =>
        body.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String &&
        value.TryGetGuid(out var selected) && selected == expected;
}
