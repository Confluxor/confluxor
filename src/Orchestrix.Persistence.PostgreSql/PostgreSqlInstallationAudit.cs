using Orchestrix.Core.Observability;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IInstallationAuditReader
{
    public Task<IReadOnlyList<InstallationAuditEvent>> ReadInstallationAuditAsync(Guid deployment, int maximumRows, CancellationToken token)
    {
        if (deployment == Guid.Empty || maximumRows is < 1 or > 101) throw new ArgumentException("Invalid scoped audit request.");
        return ReadAsync<IReadOnlyList<InstallationAuditEvent>>(async (db, ct) =>
        {
            using var command = db.Command("""
                SELECT (governance->>'request')::uuid, (governance->>'rule')::int,
                       (governance->>'outcome')::int, observed_at, governance->>'policyDigest', governance->>'artifactDigest'
                  FROM observability.operational_events
                 WHERE workspace_id=$1 AND kind='security-decision' AND (governance->>'deployment')=$2
                   AND task_id IS NULL AND run_id IS NULL AND job_id IS NULL AND source_id IS NULL
                   AND dispatch_id IS NULL AND governance->>'workspace' IS NULL
                   AND governance->>'recipient' IS NULL AND governance->>'privilegedEffect' IS NULL
                 ORDER BY sequence DESC LIMIT $3
                """, Uuid(Guid.Empty), Text(deployment.ToString("D")), Big(maximumRows));
            var records = new List<InstallationAuditEvent>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var rule = (GovernanceRule)reader.GetInt32(1);
                var outcome = (GovernanceOutcome)reader.GetInt32(2);
                if (!Enum.IsDefined(rule) || !Enum.IsDefined(outcome)) throw new InvalidDataException("Unsupported audit version.");
                records.Add(new(reader.GetGuid(0), rule, outcome, new DateTimeOffset(reader.GetDateTime(3)),
                    OptionalText(reader, 4), OptionalText(reader, 5)));
            }
            return records;
        }, token);
    }
}
