using System.Text.Json;

namespace Orchestrix.Cli;

internal static class StopPolicyPlan
{
    internal static byte[] Encode(string revision, string admission, string dispatch, string publication, string[] disabled)
    {
        if (revision.Length != 64 || revision.Any(c => !char.IsAsciiHexDigitLower(c)) || disabled.Length > 128 ||
            disabled.Any(id => id.Length is < 1 or > 128 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.'))) ||
            disabled.Distinct(StringComparer.Ordinal).Count() != disabled.Length || string.Join(',', disabled).Length > 4096)
            throw new ArgumentException("Invalid startup policy projection.");
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("expectedRevision", revision);
            writer.WriteStartObject("proposed");
            writer.WriteBoolean("admissionEnabled", Enabled(admission));
            writer.WriteBoolean("dispatchEnabled", Enabled(dispatch));
            writer.WriteBoolean("publicationEnabled", Enabled(publication));
            writer.WriteStartArray("disabledProviders");
            foreach (var provider in disabled) writer.WriteStringValue(provider);
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    private static bool Enabled(string text) => text switch
    {
        "enabled" => true, "disabled" => false, _ => throw new ArgumentException("Use enabled or disabled for each startup control.")
    };
}
