using System.Globalization;
using System.Text.Json;

namespace Orchestrix.Cli;

internal static class WorkspaceProviderCommand
{
    internal static bool QualifiedReference(string id) => id.Length is > 0 and <= 128 && char.IsAsciiLetterOrDigit(id[0]) &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':' or '/');

    internal static byte[] Encode(string operation, string expected, string installation, string[] providers)
    {
        if (!Guid.TryParseExact(operation, "D", out var id) || id == Guid.Empty ||
            !long.TryParse(expected, NumberStyles.None, CultureInfo.InvariantCulture, out var revision) ||
            revision is < 0 or long.MaxValue || installation.Length != 64 || !installation.All(char.IsAsciiHexDigitLower) ||
            providers.Length > 64 || providers.Distinct(StringComparer.Ordinal).Count() != providers.Length ||
            !providers.All(QualifiedReference))
            throw new ArgumentException("Invalid workspace provider restriction.");
        using var bytes = new MemoryStream();
        using (var writer = new Utf8JsonWriter(bytes))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("operation", id);
            writer.WriteNumber("expectedRevision", revision);
            writer.WriteString("expectedInstallationRevision", installation);
            writer.WriteStartArray("allowedProviderRefs");
            foreach (var provider in providers) writer.WriteStringValue(provider);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return bytes.ToArray();
    }
}
