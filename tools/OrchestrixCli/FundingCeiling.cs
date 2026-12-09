using System.Globalization;
using System.Text.Json;

namespace Orchestrix.Cli;

internal static class FundingCeiling
{
    internal static byte[] Encode(string operation, string account, string expectedVersion, string amount)
    {
        if (!Guid.TryParseExact(operation, "D", out var operationId) || operationId == Guid.Empty ||
            !Guid.TryParseExact(account, "D", out var accountId) || accountId == Guid.Empty ||
            !long.TryParse(expectedVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ||
            version == long.MaxValue)
            throw new ArgumentException("An operation UUID, account UUID and writable account version are required.");

        ParseUsd(amount, 1_000_000_000_000_000_000_000_000m);

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("operation", operationId);
            writer.WriteString("account", accountId);
            writer.WriteNumber("expectedVersion", version);
            writer.WriteString("ceiling", amount);
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    internal static decimal ParseUsd(string amount, decimal maximum)
    {
        var point = amount.IndexOf('.');
        if (amount.Length is 0 or > 31 || amount[0] == '.' || amount[^1] == '.' ||
            amount.Length > 1 && amount[0] == '0' && amount[1] != '.' ||
            amount.Any(c => !char.IsAsciiDigit(c) && c != '.') || point >= 0 && amount.Length - point - 1 > 6 ||
            !decimal.TryParse(amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ||
            value > maximum ||
            value.ToString("0.######", CultureInfo.InvariantCulture) != (point < 0 ? amount : amount.TrimEnd('0').TrimEnd('.')))
            throw new ArgumentException("Enter an exact nonnegative USD amount with up to six fractional digits.");

        return value;
    }
}
