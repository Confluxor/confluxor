using System.Globalization;
using System.Text.Json;

namespace Orchestrix.Cli;

internal static class EngineeringRoutingCommand
{
    internal static byte[] Encode(string operation, string expectedVersion, string inventory, string baseline,
        string target, string? declaration = null, string? sourceVersion = null)
    {
        if (!Guid.TryParseExact(operation, "D", out var op) || op == Guid.Empty ||
            !Guid.TryParseExact(baseline, "D", out var expectedBase) || expectedBase == Guid.Empty ||
            !Guid.TryParseExact(target, "D", out var generation) || generation == Guid.Empty || generation == expectedBase ||
            !long.TryParse(expectedVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var expected) ||
            inventory.Length != 64 || !inventory.All(char.IsAsciiHexDigitLower))
            throw new ArgumentException("A current inventory, baseline and exact routing operation are required.");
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
        return JsonSerializer.SerializeToUtf8Bytes(new { version = 1, operation = op, expectedVersion = expected,
            expectedInventory = inventory, expectedBase, target = generation, declaration = declarationId, sourceVersion = source });
    }
}
