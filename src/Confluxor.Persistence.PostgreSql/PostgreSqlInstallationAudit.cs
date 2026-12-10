using Confluxor.Core.Observability;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IInstallationAuditTimelineReader
{
    public Task<IReadOnlyList<InstallationAuditEvent>> ReadInstallationAuditAsync(Guid deployment, int maximumRows, CancellationToken token)
    {
        if (deployment == Guid.Empty || maximumRows is < 1 or > 101) throw new ArgumentException("Invalid scoped audit request.");
        return ReadAsync<IReadOnlyList<InstallationAuditEvent>>(async (db, ct) =>
            (await ReadAuditAsync(db, deployment, maximumRows, null, ct)).Rows, token);
    }

    public Task<InstallationAuditPage> ReadInstallationTimelineAsync(Guid deployment, long? before, CancellationToken token)
    {
        if (deployment == Guid.Empty || before <= 0) throw new ArgumentException("Invalid scoped audit request.");
        return ReadAsync((db, ct) => ReadAuditAsync(db, deployment, 101, before, ct), token);
    }

    private static async Task<InstallationAuditPage> ReadAuditAsync(Session db, Guid deployment, int maximumRows,
        long? before, CancellationToken ct)
    {
        using var command = db.Command("""
            WITH scoped AS NOT MATERIALIZED (
                SELECT sequence, governance, observed_at
                  FROM observability.operational_events
                 WHERE workspace_id=$1 AND kind='security-decision' AND governance->>'deployment'=$2
                   AND task_id IS NULL AND run_id IS NULL AND job_id IS NULL AND source_id IS NULL
                   AND dispatch_id IS NULL AND governance->>'workspace' IS NULL
                   AND governance->>'recipient' IS NULL AND governance->>'privilegedEffect' IS NULL
            )
            SELECT (governance->>'request')::uuid AS request, (governance->>'rule')::int AS rule,
                   (governance->>'outcome')::int AS outcome, observed_at,
                   governance->>'policyDigest' AS policy_digest, governance->>'artifactDigest' AS artifact_digest, sequence
              FROM scoped
             WHERE $4=0 OR (sequence<$4 AND EXISTS (SELECT 1 FROM scoped WHERE sequence=$4))
             ORDER BY sequence DESC LIMIT $3
            """, Uuid(Guid.Empty), Text(deployment.ToString("D")), Big(maximumRows), Big(before ?? 0));
        var records = new List<InstallationAuditEvent>();
        long? next = null;
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var rule = (GovernanceRule)reader.GetInt32(1);
            var outcome = (GovernanceOutcome)reader.GetInt32(2);
            if (!Enum.IsDefined(rule) || !Enum.IsDefined(outcome)) throw new InvalidDataException("Unsupported audit version.");
            records.Add(new(reader.GetGuid(0), rule, outcome, new DateTimeOffset(reader.GetDateTime(3)),
                OptionalText(reader, 4), OptionalText(reader, 5)));
            if (records.Count == 100) next = reader.GetInt64(6);
        }
        return new(records, records.Count > 100 ? next : null);
    }
}
