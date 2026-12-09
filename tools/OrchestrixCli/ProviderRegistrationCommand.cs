using System.Globalization;
using System.Text.Json;

namespace Orchestrix.Cli;

internal static class ProviderRegistrationCommand
{
    internal static byte[] Encode(string operation, string expectedVersion, string inventory, string baseline, string provider,
        string action, string target, string? declaration = null, string? sourceVersion = null)
    {
        if (!Guid.TryParseExact(operation, "D", out var op) || op == Guid.Empty ||
            !Guid.TryParseExact(baseline, "D", out var expectedBase) || expectedBase == Guid.Empty ||
            !Guid.TryParseExact(target, "D", out var generation) || generation == Guid.Empty || generation == expectedBase ||
            !long.TryParse(expectedVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var expected) ||
            inventory.Length != 64 || !inventory.All(char.IsAsciiHexDigitLower) ||
            provider.Length is < 1 or > 128 || !char.IsAsciiLetterOrDigit(provider[0]) ||
            !provider.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or ':' or '/') ||
            action is not ("register" or "disable" or "re-enable"))
            throw new ArgumentException("A current inventory, baseline, qualified provider and exact operation are required.");
        Guid? declarationId = null;
        long? source = null;
        if (declaration != null)
        {
            if (!Guid.TryParseExact(declaration, "D", out var id) || id == Guid.Empty || id == op ||
                !long.TryParse(sourceVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version < 1)
                throw new ArgumentException("An exact declaration and its receipt version are required.");
            declarationId = id;
            source = version;
        }
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("operation", op);
            writer.WriteNumber("expectedVersion", expected);
            writer.WriteString("expectedInventory", inventory);
            writer.WriteString("expectedBase", expectedBase);
            writer.WriteString("provider", provider);
            writer.WriteString("action", action);
            writer.WriteString("target", generation);
            if (declarationId is { } id) writer.WriteString("declaration", id);
            else writer.WriteNull("declaration");
            if (source is { } version) writer.WriteNumber("sourceVersion", version);
            else writer.WriteNull("sourceVersion");
            writer.WriteEndObject();
        }
        return body.ToArray();
    }
}
