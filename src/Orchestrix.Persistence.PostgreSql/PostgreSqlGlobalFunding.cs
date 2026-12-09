using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IGlobalFundingReader
{
    public Task<IReadOnlyList<GlobalFundingAccount>> ReadGlobalFundingAsync(Guid after, int limit, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 101);
        return ReadAsync<IReadOnlyList<GlobalFundingAccount>>(async (db, ct) =>
        {
            await CheckSchedulingFormatAsync(db, false, ct);
            using var command = db.Command("""
                SELECT a.account_id, resource_kind, currency, quota_window, coalesce(p.ceiling,capacity),
                    consumed, reserved, starts_at, ends_at, capacity, coalesce(p.version,0), p.deployment_id
                FROM accounting.capacity_accounts a
                LEFT JOIN LATERAL (SELECT c.ceiling,c.version,c.deployment_id FROM accounting.global_funding_ceilings c
                    WHERE c.account_id=a.account_id ORDER BY c.version DESC LIMIT 1) p ON true
                WHERE scope=$1 AND scope_id IS NULL AND task_project_id IS NULL AND account_id>$2
                    AND resource_kind IN ($3,$4,$5,$6)
                ORDER BY account_id LIMIT $7
                """, Small((short)CapacityScope.Global), Uuid(after), Small((short)ResourceKind.MonetarySpend),
                Small((short)ResourceKind.PrepaidDebit), Small((short)ResourceKind.UsageCredits),
                Small((short)ResourceKind.SubscriptionPercent), Big(limit));
            var rows = new List<GlobalFundingAccount>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                rows.Add(new(reader.GetGuid(0), (ResourceKind)reader.GetInt16(1), OptionalText(reader,2), OptionalText(reader,3),
                    reader.GetDecimal(4), reader.GetDecimal(5), reader.GetDecimal(6), OptionalTime(reader,7), OptionalTime(reader,8))
                    { DeclaredCeiling=reader.GetDecimal(9), Version=reader.GetInt64(10), ManagingDeployment=reader.IsDBNull(11) ? null : reader.GetGuid(11) });
            return rows;
        }, token);
    }
}
