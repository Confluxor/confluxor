using System.Diagnostics;
using System.Text;
using NpgsqlTypes;
using Orchestrix.Core.Observability;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IInstallationIncidentReader
{
    private static readonly string[] InstallationIncidentMetrics = Enum.GetValues<OperationalMetric>()
        .Where(OperationalRule.IsInstallationMetric).Select(metric => metric.ToString()).ToArray();

    public Task<InstallationIncidentAggregate> ReadInstallationIncidentsAsync(Guid operationsWorkspace, CancellationToken token) =>
        ReadAsync((db, ct) => ProjectInstallationIncidentsAsync(db, operationsWorkspace, ct), token);

    public async Task<bool> DeliverInstallationIncidentsAsync(Guid operationsWorkspace, InstallationIncidentAggregate expected,
        Func<Func<bool>, CancellationToken, Task> deliver, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        return await UseAsync(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(ct);
            var db = new Session(connection, transaction);
            await db.ExecuteAsync("""
                SET LOCAL idle_in_transaction_session_timeout = '3s';
                SET LOCAL statement_timeout = '2s';
                SET LOCAL lock_timeout = '250ms';
                """, ct);
            if (await db.ScalarAsync("SELECT pg_try_advisory_xact_lock(hashtextextended($1::text,4601))",
                ct, Uuid(operationsWorkspace)) is not true) return false;
            var start = Stopwatch.GetTimestamp();
            var actual = await ProjectInstallationIncidentsAsync(db, operationsWorkspace, ct, protectAcknowledgements: true);
            if (actual.SourceSeal != expected.SourceSeal || actual.Coverage != expected.Coverage ||
                actual.Active != expected.Active) return false;
            bool Current() => !ct.IsCancellationRequested &&
                (expected.FreshUntilUtc == null || expected.FreshUntilUtc > actual.AsOfUtc + Stopwatch.GetElapsedTime(start));
            if (!Current()) return false;
            await deliver(Current, ct);
            return true;
        }, deadline.Token);
    }

    private static async Task<InstallationIncidentAggregate> ProjectInstallationIncidentsAsync(Session db, Guid workspace,
        CancellationToken token, bool protectAcknowledgements = false)
    {
        var now = await DirectoryClockAsync(db, token);
        var active = 0;
        var rows = 0;
        var coverage = InstallationIncidentCoverage.Current;
        DateTimeOffset? freshUntil = null;
        var source = new StringBuilder("installation-incidents/v1");
        // Pruning delivered history can delete old acknowledgements independently of the policy writer fence.
        // Protect only the exact transition rows used as evaluation evidence, without fencing delivery updates.
        var acknowledgementFence = protectAcknowledgements ? "FOR KEY SHARE OF a" : "";
        using var query = db.Command($"""
            WITH policy AS (
                SELECT DISTINCT ON(rule_id) rule_id,version,policy
                FROM observability.incident_policies
                WHERE workspace_id=$1 ORDER BY rule_id,version DESC
            ), acknowledgement AS MATERIALIZED (
                SELECT a.rule_id,a.revision,a.recorded_at
                FROM observability.incident_transitions a
                JOIN observability.incidents i ON i.workspace_id=a.workspace_id AND i.rule_id=a.rule_id AND i.revision=a.revision
                JOIN policy p ON p.rule_id=i.rule_id
                WHERE a.workspace_id=$1 AND a.transition='Acknowledged' AND i.state='Acknowledged'
                    AND p.policy->>'metric'=ANY($2) AND p.policy->>'enabled'='true'
                {acknowledgementFence}
            )
            SELECT policy.rule_id,policy.version,i.policy_version,i.evaluated_at,i.state,i.drift_state,a.recorded_at
            FROM policy LEFT JOIN observability.incidents i ON i.workspace_id=$1 AND i.rule_id=policy.rule_id
            LEFT JOIN acknowledgement a ON a.rule_id=i.rule_id AND a.revision=i.revision
            WHERE policy.policy->>'metric'=ANY($2) AND policy.policy->>'enabled'='true'
            ORDER BY policy.rule_id LIMIT 33
            """, Uuid(workspace), Param(NpgsqlDbType.Array | NpgsqlDbType.Text, InstallationIncidentMetrics));
        await using var reader = await query.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            if (++rows > 32)
                return new(now, InstallationIncidentCoverage.CapacityExceeded, null, "", null);
            var latest = reader.GetInt32(1);
            source.Append(FormattableString.Invariant($"\n{reader.GetGuid(0):D}/{latest}"));
            if (reader.IsDBNull(2) || reader.GetInt32(2) != latest)
            {
                coverage = InstallationIncidentCoverage.AwaitingEvaluation;
                continue;
            }
            var evaluatedAt = reader.GetFieldValue<DateTimeOffset>(3);
            var state = reader.GetString(4);
            var drift = reader.GetString(5);
            source.Append(FormattableString.Invariant($"/{evaluatedAt.UtcTicks}/{state}/{drift}"));
            if (state == "Acknowledged" && (reader.IsDBNull(6) || reader.GetFieldValue<DateTimeOffset>(6) >= evaluatedAt))
            {
                coverage = InstallationIncidentCoverage.AwaitingEvaluation;
                continue;
            }
            var expiry = evaluatedAt + InstallationIncidentAggregate.EvaluationWindow;
            if (evaluatedAt > now || expiry <= now)
            {
                if (coverage != InstallationIncidentCoverage.AwaitingEvaluation) coverage = InstallationIncidentCoverage.Stale;
                continue;
            }
            if (drift != "NormalVariation" || state is not ("Healthy" or "Open" or "Escalated" or "Acknowledged" or "Recovered"))
            {
                if (coverage == InstallationIncidentCoverage.Current) coverage = InstallationIncidentCoverage.InsufficientEvidence;
                continue;
            }
            if (freshUntil == null || expiry < freshUntil) freshUntil = expiry;
            if (state is "Open" or "Escalated" or "Acknowledged") active++;
        }
        if (rows == 0) coverage = InstallationIncidentCoverage.AwaitingEvaluation;
        return new(now, coverage, coverage == InstallationIncidentCoverage.Current ? active : null, PolicySeal(source.ToString()),
            coverage == InstallationIncidentCoverage.Current ? freshUntil : null);
    }
}
