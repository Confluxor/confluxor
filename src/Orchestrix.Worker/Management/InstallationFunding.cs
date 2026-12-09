using System.Globalization;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string Finance = "installation.finance.read";
    internal sealed record FundingRow(Guid Id, string Resource, string? Currency, string? QuotaWindow,
        string Ceiling, string Consumed, string Reserved, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt,
        string DeclaredCeiling, long Version, bool Managed);
    internal sealed record FundingPage(FundingRow[] Accounts, Guid? NextAfter, DateTimeOffset ObservedAtUtc);

    private static bool FundingPageParameters(IQueryCollection query, out Guid after, out int limit)
    {
        after = Guid.Empty;
        limit = 50;
        return query.All(p => p.Key is "after" or "limit" && p.Value.Count == 1) &&
            (!query.TryGetValue("after", out var cursor) || Guid.TryParseExact(cursor, "D", out after)) &&
            (!query.TryGetValue("limit", out var page) ||
                int.TryParse(page, NumberStyles.None, CultureInfo.InvariantCulture, out limit) && limit is >= 1 and <= 100);
    }

    private static async Task<FundingPage> FundingProjection(IGlobalFundingReader store, Guid after, int limit, bool managed, Guid deployment, CancellationToken token)
    {
        var snapshot = await store.ReadGlobalFundingAsync(after, limit + 1, token);
        var rows = snapshot.Take(limit).Select(row => new FundingRow(row.Id, row.Resource.ToString(), row.Currency, row.QuotaWindow,
            Exact(row.Ceiling), Exact(row.Consumed), Exact(row.Reserved), row.StartsAt, row.EndsAt, Exact(row.DeclaredCeiling), row.Version,
            managed && (row.ManagingDeployment == null || row.ManagingDeployment == deployment) && row.Currency == "USD" && row.QuotaWindow == null && row.Resource is ResourceKind.MonetarySpend or ResourceKind.PrepaidDebit)).ToArray();
        return new(rows, snapshot.Count > limit ? rows[^1].Id : null, DateTimeOffset.UtcNow);
    }

    private static string Exact(decimal value) => value.ToString(CultureInfo.InvariantCulture);
}

internal sealed partial class InstallationManagementApi
{
    internal const string ManageFunding = "installation.finance.manage";
    internal sealed record CeilingRequest(
        [property: System.Text.Json.Serialization.JsonRequired] int Version,
        [property: System.Text.Json.Serialization.JsonRequired] Guid Operation,
        [property: System.Text.Json.Serialization.JsonRequired] Guid Account,
        [property: System.Text.Json.Serialization.JsonRequired] long ExpectedVersion,
        [property: System.Text.Json.Serialization.JsonRequired] string Ceiling);
    internal sealed record CeilingReceipt(Guid Operation, Guid Account, long Version, string Ceiling);

    internal static bool TryCeiling(string? text, out decimal value)
    {
        value = 0;
        if (string.IsNullOrEmpty(text) || text.Length > 31 || text[0] == '.' || text[^1] == '.' ||
            text.Length > 1 && text[0] == '0' && text[1] != '.' || text.Any(c => !char.IsAsciiDigit(c) && c != '.')) return false;
        var point = text.IndexOf('.');
        if (point >= 0 && text.Length - point - 1 > 6 ||
            !decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) ||
            value > 1_000_000_000_000_000_000_000_000m) return false;
        var canonical = point < 0 ? text : text.TrimEnd('0').TrimEnd('.');
        return value.ToString("0.######", CultureInfo.InvariantCulture) == canonical;
    }

    private static async Task<(int Status, byte[]? Data)> FundingChange(HttpContext context, bool managed, IGlobalFundingCeilings? store,
        Guid deployment, Guid actor, string grant, Func<bool> current, Func<IDisposable> hold)
    {
        if (!managed) return (409, null);
        if (store == null) return (503, null);
        var request = context.Request;
        if (!request.HasJsonContentType() || request.ContentLength is not (> 0 and <= 1024) ||
            request.Headers.ContainsKey("Content-Encoding") || request.Headers.ContainsKey("Transfer-Encoding") ||
            context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } size) return (400, null);
        size.MaxRequestBodySize = request.ContentLength;
        var bytes = new byte[(int)request.ContentLength];
        CeilingRequest? body;
        try
        {
            await request.Body.ReadExactlyAsync(bytes, context.RequestAborted);
            if (await request.Body.ReadAsync(new byte[1], context.RequestAborted) != 0) return (400, null);
            body = System.Text.Json.JsonSerializer.Deserialize(bytes, Wire.Default.CeilingRequest);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or EndOfStreamException) { return (400, null); }
        if (body is not { Version: 1 } || body.Operation == Guid.Empty || body.Account == Guid.Empty ||
            body.ExpectedVersion is < 0 or long.MaxValue || !TryCeiling(body.Ceiling, out var value)) return (400, null);
        using var lease = hold();
        if (!current()) return (403, null);
        var result = await store.SetCeilingAsync(deployment, actor, grant, new(body.Operation, body.Account, body.ExpectedVersion, value),
            current, context.RequestAborted);
        return (result.Status, result.Receipt is { } receipt ? System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            new CeilingReceipt(receipt.Operation, receipt.Account, receipt.Version, Exact(receipt.Ceiling)), Wire.Default.CeilingReceipt) : null);
    }
}
