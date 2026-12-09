using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Orchestrix.Cli;

internal static class WorkspaceDisplayName
{
    internal static byte[] Encode(string operation, string expected, string policy, string name)
    {
        if (!Guid.TryParseExact(operation, "D", out var id) || id == Guid.Empty ||
            !long.TryParse(expected, NumberStyles.None, CultureInfo.InvariantCulture, out var revision) || revision < 0 || revision == long.MaxValue ||
            policy.Length != 64 || !policy.All(char.IsAsciiHexDigitLower) || string.IsNullOrWhiteSpace(name) || name.Length > 128 ||
            name.Trim() != name || !name.IsNormalized() || name.EnumerateRunes().Any(r => Rune.GetUnicodeCategory(r) is
                UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
            throw new ArgumentException("Enter a valid operation, revision, approved policy digest and workspace display name.");
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject(); writer.WriteNumber("version", 1); writer.WriteString("operation", id);
            writer.WriteNumber("expectedRevision", revision); writer.WriteString("expectedPolicy", policy); writer.WriteString("displayName", name); writer.WriteEndObject();
        }
        return stream.ToArray();
    }
}
