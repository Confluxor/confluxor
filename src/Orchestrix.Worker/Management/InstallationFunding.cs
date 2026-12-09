using System.Globalization;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string Finance = "installation.finance.read";
    internal sealed record FundingRow(Guid Id, string Resource, string? Currency, string? QuotaWindow,
        string Ceiling, string Consumed, string Reserved, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt);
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

    private static async Task<FundingPage> FundingProjection(IGlobalFundingReader store, Guid after, int limit, CancellationToken token)
    {
        var snapshot = await store.ReadGlobalFundingAsync(after, limit + 1, token);
        var rows = snapshot.Take(limit).Select(row => new FundingRow(row.Id,row.Resource.ToString(),row.Currency,row.QuotaWindow,
            Exact(row.Ceiling),Exact(row.Consumed),Exact(row.Reserved),row.StartsAt,row.EndsAt)).ToArray();
        return new(rows, snapshot.Count > limit ? rows[^1].Id : null, DateTimeOffset.UtcNow);
    }

    private static string Exact(decimal value) => value.ToString(CultureInfo.InvariantCulture);
}
