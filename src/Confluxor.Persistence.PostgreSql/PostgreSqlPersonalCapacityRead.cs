using Confluxor.Core.Scheduling;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IPersonalCapacityReader
{
    public Task<PersonalCapacityPage?> ReadPersonalCapacityAsync(Guid deployment, Guid actor, CancellationToken token) =>
        ReadAsync<PersonalCapacityPage?>(async (db, ct) =>
        {
            if (deployment != actor || await db.ScalarAsync("""
                SELECT workspace_id FROM orchestration.personal_workspace
                WHERE singleton AND owner_id=$1
                """, ct, Uuid(deployment)) is not Guid workspace)
                return null;
            var overlay = ReadPersonalOutputPolicy?.Invoke() is { Valid: true } policy &&
                policy.Owner == actor && policy.Workspace == workspace
                ? new PersonalCapacityOverlay(policy.Provider, policy.OriginalLimit, policy.OutputLimit, policy.MaximumResponseTokens)
                : null;
            const int pageSize = 100;
            using var command = db.Command("""
                SELECT scope,scope_id,resource_kind,capacity,consumed,reserved,starts_at,ends_at
                FROM accounting.capacity_accounts
                WHERE scope IN (0,1) AND resource_kind IN ($1,$2)
                ORDER BY scope,scope_id,resource_kind,starts_at,account_id LIMIT $3
                """, Small((short)ResourceKind.OutputTokens), Small((short)ResourceKind.ConcurrentExecutions), Int(pageSize + 1));
            await using var reader = await command.ExecuteReaderAsync(ct);
            var rows = new List<PersonalCapacityRow>();
            while (await reader.ReadAsync(ct))
            {
                if (rows.Count == pageSize) return Page(true);
                rows.Add(new(((CapacityScope)reader.GetInt16(0)).ToString(), reader.IsDBNull(1) ? null : reader.GetString(1),
                    ((ResourceKind)reader.GetInt16(2)).ToString(), reader.GetDecimal(3), reader.GetDecimal(4), reader.GetDecimal(5),
                    OptionalTime(reader, 6), OptionalTime(reader, 7)));
            }
            return Page(false);

            PersonalCapacityPage Page(bool more) => new(1, rows.ToArray(), more) { ConfiguredOutputOverlay = overlay };
        }, token);
}
