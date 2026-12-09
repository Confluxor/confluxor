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
        return (action, values) switch
        {
            ("create", [var to, var amount]) when Id(to, out var target) =>
                JsonSerializer.SerializeToUtf8Bytes(new { version = 1, operation, expectedVersion, action,
                    to = target, amount = Exact(amount) }),
            ("transfer", [var from, var to, var amount]) when Id(from, out var source) && Id(to, out var target) && source != target =>
                JsonSerializer.SerializeToUtf8Bytes(new { version = 1, operation, expectedVersion, action,
                    from = source, to = target, amount = Exact(amount) }),
            ("reverse", [var source]) when long.TryParse(source, NumberStyles.None, CultureInfo.InvariantCulture, out var sourceVersion) && sourceVersion > 0 =>
                JsonSerializer.SerializeToUtf8Bytes(new { version = 1, operation, expectedVersion, action, sourceVersion }),
            _ => throw new ArgumentException("Invalid allocation action or arguments.")
        };
    }

    private static bool Id(string value, out Guid id) => Guid.TryParseExact(value, "D", out id) && id != Guid.Empty;

    private static string Exact(string value) =>
        FundingCeiling.ParseUsd(value, 1_000_000_000_000_000_000_000_000m) > 0 ? value
            : throw new ArgumentException("A positive allocation amount is required.");
}
