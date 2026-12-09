using System.Globalization;
using System.Text.Json;

namespace Orchestrix.Cli;

internal static class FundingAllocation
{
    internal static byte[] Encode(string[] args)
    {
        if (args is not [var action, var operationText, var versionText, .. var values] ||
            !Id(operationText, out var operation) ||
            !long.TryParse(versionText, NumberStyles.None, CultureInfo.InvariantCulture, out var expectedVersion) ||
            expectedVersion == long.MaxValue) throw new ArgumentException("An exact allocation operation and version are required.");
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("operation", operation);
            writer.WriteNumber("expectedVersion", expectedVersion);
            writer.WriteString("action", action);
            switch (action, values)
            {
                case ("create", [var to, var amount]) when Id(to, out var target):
                    writer.WriteString("to", target);
                    writer.WriteString("amount", Exact(amount));
                    break;
                case ("transfer", [var from, var to, var amount])
                    when Id(from, out var source) && Id(to, out var target) && source != target:
                    writer.WriteString("from", source);
                    writer.WriteString("to", target);
                    writer.WriteString("amount", Exact(amount));
                    break;
                case ("reverse", [var source]) when long.TryParse(source, NumberStyles.None, CultureInfo.InvariantCulture,
                    out var sourceVersion) && sourceVersion > 0:
                    writer.WriteNumber("sourceVersion", sourceVersion);
                    break;
                default:
                    throw new ArgumentException("Invalid allocation action or arguments.");
            }
            writer.WriteEndObject();
        }
        return body.ToArray();
    }

    private static bool Id(string value, out Guid id) => Guid.TryParseExact(value, "D", out id) && id != Guid.Empty;

    private static string Exact(string value) =>
        FundingCeiling.ParseUsd(value, 1_000_000_000_000_000_000_000_000m) > 0 ? value
            : throw new ArgumentException("A positive allocation amount is required.");
}
