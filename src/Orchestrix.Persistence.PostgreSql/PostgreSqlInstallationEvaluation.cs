using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IInstallationEvaluationReader
{
    public Task<InstallationEvaluationPage?> ReadInstallationEvaluationAsync(Guid workspace, Guid actor,
        InstallationEvaluationRule[] rules, CancellationToken token) =>
        ReadAsync((db, ct) => ProjectInstallationEvaluationAsync(db, workspace, actor, rules, ct), token);

    public Task<bool> DeliverInstallationEvaluationAsync(Guid workspace, Guid actor, InstallationEvaluationRule[] rules,
        InstallationEvaluationPage expected, Func<Func<bool>, CancellationToken, Task> deliver, CancellationToken token) =>
        UseAsync(async (connection, _, outer) =>
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(outer);
            deadline.CancelAfter(TimeSpan.FromSeconds(2));
            var ct = deadline.Token;
            await using var tx = await connection.BeginTransactionAsync(ct);
            var db = new Session(connection, tx);
            await db.ExecuteAsync("""
                SET LOCAL idle_in_transaction_session_timeout='3s';
                SET LOCAL statement_timeout='2s';
                SET LOCAL lock_timeout='250ms';
                """, ct);
            // Follow the incident writer's ordering: scheduler/membership, then the incident scope.
            await CheckSchedulingFormatAsync(db, true, ct);
            if (await db.ScalarAsync("SELECT pg_try_advisory_xact_lock(hashtextextended($1::text,4601))", ct, Uuid(workspace)) is not true)
                return false;
            var start = Stopwatch.GetTimestamp();
            var current = await ProjectInstallationEvaluationAsync(db, workspace, actor, rules, ct, fenceAcknowledgement:true);
            if (current is null || current.SourceSeal != expected.SourceSeal || !current.Series.SequenceEqual(expected.Series)) return false;
            bool Current() => !ct.IsCancellationRequested &&
                (expected.FreshUntilUtc == null || expected.FreshUntilUtc > current.AsOfUtc + Stopwatch.GetElapsedTime(start));
            if (!Current()) return false;
            await deliver(Current, ct);
            return true;
        }, token);

    private static async Task<InstallationEvaluationPage?> ProjectInstallationEvaluationAsync(Session db, Guid workspace,
        Guid actor, InstallationEvaluationRule[] rules, CancellationToken ct, bool fenceAcknowledgement = false)
    {
        if (rules is not { Length: > 0 and <= 16 } || await CurrentMembershipAsync(db, workspace, actor, ct) is not
            { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator }) return null;
        var now = await DirectoryClockAsync(db, ct);
        var series = new List<InstallationEvaluationPoint>();
        var source = new StringBuilder("installation-evaluation/v1");
        DateTimeOffset? freshUntil = null;
        var lockRow = fenceAcknowledgement ? "FOR KEY SHARE OF a" : "";
        foreach (var rule in rules)
        {
            using var command = db.Command($"""
                SELECT p.policy::text, i.policy_version, i.evaluated_at, i.observed_value, i.samples, i.drift_state,
                    i.state, (SELECT a.recorded_at FROM observability.incident_transitions a
                     WHERE i.state='Acknowledged' AND a.workspace_id=$1 AND a.rule_id=$2
                        AND a.revision=i.revision AND a.transition='Acknowledged' {lockRow})
                FROM LATERAL (SELECT version,policy FROM observability.incident_policies
                   WHERE workspace_id=$1 AND rule_id=$2 ORDER BY version DESC LIMIT 1) p
                LEFT JOIN observability.incidents i ON i.workspace_id=$1 AND i.rule_id=$2
                WHERE p.version=$3
                """, Uuid(workspace), Uuid(rule.Rule), Small((short)rule.Version));
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) continue;
            var policy = JsonSerializer.Deserialize(reader.GetString(0), IncidentPolicyJson.Default.OperationalRule);
            if (policy is not { Enabled: true, Baseline: { } baseline, MinimumSamples: >= 5 } || policy.Rule != rule.Rule ||
                policy.Version != rule.Version || !policy.Valid(now) ||
                PolicySeal(JsonSerializer.Serialize(policy, IncidentPolicyJson.Default.OperationalRule)) != rule.PolicySha256 ||
                !rule.Drift && policy.Metric is not (OperationalMetric.VerificationPassRate or OperationalMetric.FirstPassRate)) continue;
            source.Append(FormattableString.Invariant($"\n{rule.PolicySha256}/{rule.Drift}"));
            if (reader.IsDBNull(1) || reader.GetInt32(1) != policy.Version)
            {
                series.Add(Unknown(policy.Metric, "awaiting-evaluation"));
                continue;
            }
            var evaluatedAt = reader.GetFieldValue<DateTimeOffset>(2);
            if (reader.GetString(6) == "Acknowledged" && (reader.IsDBNull(7) || reader.GetFieldValue<DateTimeOffset>(7) >= evaluatedAt))
            {
                series.Add(Unknown(policy.Metric, "awaiting-evaluation"));
                continue;
            }
            var expiry = evaluatedAt + InstallationIncidentAggregate.EvaluationWindow;
            if (baseline.ValidUntil < expiry) expiry = baseline.ValidUntil;
            if (evaluatedAt > now || expiry <= now)
            {
                series.Add(Unknown(policy.Metric, "stale"));
                continue;
            }
            if (freshUntil is null || expiry < freshUntil) freshUntil = expiry;
            var samples = reader.GetInt32(4);
            var drift = reader.GetString(5);
            var value = reader.IsDBNull(3) ? (decimal?)null : reader.GetDecimal(3);
            source.Append(FormattableString.Invariant($"/{evaluatedAt.UtcTicks}/{value}/{samples}/{drift}"));
            series.Add(samples < policy.MinimumSamples || value is null ||
                drift is not ("NormalVariation" or "PossibleDrift" or "ConfirmedDrift") || !rule.Drift && value is < 0 or > 1
                ? Unknown(policy.Metric, "insufficient-evidence")
                : new(policy.Metric.ToString(), "current", evaluatedAt, rule.Drift ? null : value, samples, rule.Drift ? drift : null));
        }
        // Silence withheld identities for changed/missing policy, and suppress duplicate metrics rather than mixing cohorts.
        if (series.Count != rules.Length || series.Select(point => point.Metric).Distinct().Count() != series.Count)
        {
            series.Clear();
            freshUntil = null;
        }
        return new(now, series.ToArray(), PolicySeal(source.ToString()), freshUntil);

        static InstallationEvaluationPoint Unknown(OperationalMetric metric, string coverage) =>
            new(metric.ToString(), coverage, null, null, null, null);
    }
}
