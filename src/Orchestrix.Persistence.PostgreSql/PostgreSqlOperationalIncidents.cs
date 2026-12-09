using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed record IncidentHistory(long Revision, int PolicyVersion, DateTimeOffset RecordedAt, string Transition,
    int Severity, Guid? Actor, int DeliveryAttempts, string DeliveryStatus, DateTimeOffset? DeliveredAt);
public sealed record OperationalPolicy(Guid Workspace, OperationalRule Policy);
public sealed record OperationalPolicyVersion(Guid Actor, DateTimeOffset RecordedAt, OperationalRule Policy);
internal sealed record PendingNotification(IncidentDelivery Message, short Attempt, int PolicyVersion);

[JsonSerializable(typeof(OperationalRule))]
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
internal partial class IncidentPolicyJson : JsonSerializerContext;

public sealed partial class PostgreSqlOrchestrationPersistence
{
    public Task<ImmutableArray<OperationalPolicy>> IncidentPoliciesAsync(Guid workspace, CancellationToken token) =>
        ReadAsync(async (db, ct) =>
        {
            using var query = db.Command("""
                SELECT DISTINCT ON (rule_id) workspace_id, policy::text FROM observability.incident_policies
                WHERE workspace_id=$1 ORDER BY rule_id,version DESC LIMIT 33
                """, Uuid(workspace));
            return await ReadPolicyRows(query, ct);
        }, token);

    public Task<ImmutableArray<OperationalPolicyVersion>> IncidentVersionsAsync(Guid workspace, Guid rule, int after, CancellationToken token) =>
        ReadAsync(async (db, ct) =>
        {
            using var query = db.Command("""
                SELECT actor_id, recorded_at, policy::text FROM observability.incident_policies
                WHERE workspace_id=$1 AND rule_id=$2 AND version>$3 ORDER BY version LIMIT 32
                """, Uuid(workspace), Uuid(rule), Big(after));
            var rows = ImmutableArray.CreateBuilder<OperationalPolicyVersion>();
            await using var reader = await query.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) rows.Add(new(reader.GetGuid(0), reader.GetFieldValue<DateTimeOffset>(1),
                JsonSerializer.Deserialize(reader.GetString(2), IncidentPolicyJson.Default.OperationalRule)
                ?? throw new InvalidOperationException("Invalid stored incident policy.")));
            return rows.ToImmutable();
        }, token);

    public Task<ImmutableArray<OperationalPolicy>> IncidentPolicyPageAsync(Guid? afterWorkspace, Guid? afterRule, CancellationToken token) =>
        ReadAsync(async (db, ct) =>
        {
            using var query = db.Command("""
                SELECT DISTINCT ON (workspace_id,rule_id) workspace_id, policy::text FROM observability.incident_policies
                WHERE $1::uuid IS NULL OR (workspace_id,rule_id)>($1,$2) ORDER BY workspace_id,rule_id,version DESC LIMIT 32
                """, Uuid(afterWorkspace), Uuid(afterRule));
            return await ReadPolicyRows(query, ct);
        }, token);

    private static async Task<ImmutableArray<OperationalPolicy>> ReadPolicyRows(NpgsqlCommand query, CancellationToken ct)
    {
        var rows = ImmutableArray.CreateBuilder<OperationalPolicy>();
        await using var reader = await query.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            rows.Add(new(reader.GetGuid(0), JsonSerializer.Deserialize(reader.GetString(1), IncidentPolicyJson.Default.OperationalRule)
                ?? throw new InvalidOperationException("Invalid stored incident policy.")));
        if (rows.Count > 32) throw new InvalidOperationException("Policy bound exceeded.");
        return rows.ToImmutable();
    }

    public Task<bool> AddIncidentPolicyAsync(Guid workspace, Guid actor, OperationalRule rule, CancellationToken token) =>
        AddIncidentPolicyAsync(workspace, actor, rule, null, token);

    internal Task<bool> AddIncidentPolicyAsync(Guid workspace, Guid actor, OperationalRule rule,
        Func<bool>? hasCurrentIdentity, CancellationToken token) =>
        IncidentTransaction(workspace, rule.Rule, actor, async (db, ct) =>
        {
            if (!rule.Valid(DateTimeOffset.UtcNow)) return false;
            var previous = (int)(await db.ScalarAsync("SELECT COALESCE(MAX(version),0) FROM observability.incident_policies WHERE workspace_id=$1 AND rule_id=$2",
                ct, Uuid(workspace), Uuid(rule.Rule)))!;
            if (previous != rule.Version - 1) return false;
            if (previous == 0 && (long)(await db.ScalarAsync("SELECT count(DISTINCT rule_id) FROM observability.incident_policies WHERE workspace_id=$1", ct, Uuid(workspace)))! >= 32)
                return false;
            // Updating a firing rule cannot disable monitoring or select a replacement baseline silently.
            await db.ExecuteAsync("""
                INSERT INTO observability.incident_policies(workspace_id,rule_id,version,actor_id,recorded_at,policy)
                VALUES($1,$2,$3,$4,clock_timestamp(),$5)
                """, ct, Uuid(workspace), Uuid(rule.Rule), Big(rule.Version), Uuid(actor),
                Json(JsonSerializer.Serialize(rule, IncidentPolicyJson.Default.OperationalRule)));
            return true;
        }, token, hasCurrentIdentity, PolicySeal(JsonSerializer.Serialize(rule, IncidentPolicyJson.Default.OperationalRule)));

    public Task<ImmutableArray<OperationalIncident>> ReadIncidentsAsync(Guid workspace, CancellationToken token) =>
        ReadAsync(async (db, ct) =>
        {
            var rows = ImmutableArray.CreateBuilder<OperationalIncident>();
            using var query = db.Command(IncidentSelect + " WHERE workspace_id=$1 ORDER BY rule_id LIMIT 33", Uuid(workspace));
            await using var reader = await query.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) rows.Add(IncidentRow(reader));
            if (rows.Count > 32) throw new InvalidOperationException("Incident bound exceeded.");
            return rows.ToImmutable();
        }, token);

    private const string IncidentSelect = "SELECT rule_id,revision,policy_version,evaluated_at,opened_at,state,severity,observed_value,samples,drift_state FROM observability.incidents";
    private static OperationalIncident IncidentRow(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetInt64(1), r.GetInt32(2),
        r.GetFieldValue<DateTimeOffset>(3), OptionalTime(r, 4), r.GetString(5), r.GetInt16(6), r.IsDBNull(7) ? null : r.GetDecimal(7), r.GetInt32(8), r.GetString(9));

    public Task<bool> EvaluateIncidentAsync(Guid workspace, OperationalRule rule, OperationalSample sample, DateTimeOffset evaluatedAt, CancellationToken token) =>
        IncidentTransaction(workspace, rule.Rule, null, async (db, ct) =>
        {
            if (await db.ScalarAsync("SELECT MAX(version) FROM observability.incident_policies WHERE workspace_id=$1 AND rule_id=$2", ct,
                Uuid(workspace), Uuid(rule.Rule)) is not int version || version != rule.Version) return false;
            var prior = await FindIncident(db, workspace, rule.Rule, ct);
            var decision = OperationalIncidentEvaluation.Evaluate(rule, sample, evaluatedAt, prior);
            if (decision.Next == prior) return true;
            await RecordIncident(db, workspace, decision, null, ct);
            return true;
        }, token);

    public Task<bool> AcknowledgeIncidentAsync(Guid workspace, Guid rule, long revision, Guid actor, CancellationToken token) =>
        AcknowledgeIncidentAsync(workspace, rule, revision, actor, null, token);

    internal Task<bool> AcknowledgeIncidentAsync(Guid workspace, Guid rule, long revision, Guid actor,
        Func<bool>? hasCurrentIdentity, CancellationToken token) =>
        IncidentTransaction(workspace, rule, actor, async (db, ct) =>
        {
            var prior = await FindIncident(db, workspace, rule, ct);
            if (prior is null || OperationalIncidentEvaluation.Acknowledge(prior, revision, DateTimeOffset.UtcNow) is not { } decision) return false;
            await RecordIncident(db, workspace, decision, actor, ct);
            return true;
        }, token, hasCurrentIdentity, PolicySeal(FormattableString.Invariant($"incident-acknowledgement-v1\n{rule:D}\n{revision}")));

    private Task<bool> IncidentTransaction(Guid workspace, Guid rule, Guid? actor,
        Func<Session, CancellationToken, Task<bool>> apply, CancellationToken token, Func<bool>? hasCurrentIdentity = null,
        string? approvedEffect = null) =>
        UseAsync(async (connection, committing, ct) =>
        {
            await using var tx = await connection.BeginTransactionAsync(ct);
            var db = new Session(connection, tx);
            var request = Guid.NewGuid();
            if (actor.HasValue)
            {
                await CheckSchedulingFormatAsync(db, true, ct);
                if (hasCurrentIdentity?.Invoke() == false || await db.ScalarAsync("""
                    SELECT member_role=1 AND member_status=1 FROM orchestration.workspace_membership_events
                    WHERE workspace_id=$1 AND principal_id=$2 ORDER BY revision DESC LIMIT 1
                    """, ct, Uuid(workspace), Uuid(actor)) is not true)
                    return await FinishAsync(false, false);
            }
            // The installation aggregate takes the exclusive side for its exact source workspace.
            await db.ScalarAsync("SELECT pg_advisory_xact_lock_shared(hashtextextended($1::text,4601))", ct, Uuid(workspace));
            // Serialize an individual fingerprint, including its first insert on concurrent evaluators.
            await db.ScalarAsync("SELECT pg_advisory_xact_lock(hashtextextended($1::text || $2::text,42))", ct, Uuid(workspace), Uuid(rule));
            if (actor.HasValue)
            {
                if (hasCurrentIdentity?.Invoke() == false) return await FinishAsync(false, true);
                await tx.SaveAsync("incident_effect", ct);
                await RecordAsync(GovernanceOutcome.Allowed, true);
            }
            var applied = hasCurrentIdentity?.Invoke() != false && await apply(db, ct) &&
                hasCurrentIdentity?.Invoke() != false;
            if (!applied && actor.HasValue) await tx.RollbackAsync("incident_effect", ct);
            return await FinishAsync(applied, true);

            async Task<bool> FinishAsync(bool applied, bool scoped)
            {
                if (actor.HasValue) await RecordAsync(applied ? GovernanceOutcome.Resolved : GovernanceOutcome.Denied, scoped);
                if (applied || actor.HasValue)
                {
                    committing();
                    await tx.CommitAsync(ct);
                }
                return applied;
            }

            Task RecordAsync(GovernanceOutcome outcome, bool scoped)
            {
                var classification = outcome == GovernanceOutcome.Denied ? SecurityDecision.AuthorityDenied : SecurityDecision.AuthorityAllowed;
                return AppendOperationalEventsAsync(db, [SecurityEvent(classification, null, null, null, null, null, DateTimeOffset.UtcNow)
                    with
                    {
                        Governance = new(GovernanceRule.OperationalMonitoring, outcome, request, actor,
                            scoped ? PolicySeal($"incident-rule-v1\n{rule:D}") : null, scoped ? approvedEffect : null)
                        { Workspace = scoped ? workspace : null }
                    }], ct);
            }
        }, token);

    private static string PolicySeal(string input) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)));

    private static async Task<OperationalIncident?> FindIncident(Session db, Guid workspace, Guid rule, CancellationToken ct)
    {
        using var query = db.Command(IncidentSelect + " WHERE workspace_id=$1 AND rule_id=$2", Uuid(workspace), Uuid(rule));
        await using var reader = await query.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? IncidentRow(reader) : null;
    }

    private static async Task RecordIncident(Session db, Guid workspace, IncidentDecision decision, Guid? actor, CancellationToken ct)
    {
        var row = decision.Next;
        await db.ExecuteAsync("""
            INSERT INTO observability.incidents(workspace_id,rule_id,revision,policy_version,evaluated_at,opened_at,state,severity,observed_value,samples,drift_state)
            VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11)
            ON CONFLICT (workspace_id,rule_id) DO UPDATE SET revision=excluded.revision, policy_version=excluded.policy_version,
                evaluated_at=excluded.evaluated_at,opened_at=excluded.opened_at,state=excluded.state,severity=excluded.severity,
                observed_value=excluded.observed_value,samples=excluded.samples,drift_state=excluded.drift_state
            """, ct, Uuid(workspace), Uuid(row.Rule), Big(row.Revision), Big(row.PolicyVersion), Time(row.EvaluatedAt),
            Time(row.OpenedAt), Text(row.State), Small((short)row.Severity), Number(row.ObservedValue), Big(row.Samples), Text(row.DriftState));
        if (decision.Transition is not null)
            await db.ExecuteAsync("""
                INSERT INTO observability.incident_transitions(workspace_id,rule_id,revision,policy_version,recorded_at,transition,severity,actor_id,next_delivery_at)
                VALUES($1,$2,$3,$4,$5,$6,$7,$8,$5)
                """, ct, Uuid(workspace), Uuid(row.Rule), Big(row.Revision), Big(row.PolicyVersion), Time(row.EvaluatedAt),
                Text(decision.Transition), Small((short)row.Severity), Uuid(actor));
    }

    public Task<ImmutableArray<IncidentHistory>> IncidentHistoryAsync(Guid workspace, Guid rule, CancellationToken token) =>
        ReadAsync(async (db, ct) =>
        {
            var rows = ImmutableArray.CreateBuilder<IncidentHistory>();
            using var query = db.Command("""
                SELECT revision,policy_version,recorded_at,transition,severity,actor_id,delivery_attempts,delivery_status,delivered_at
                FROM observability.incident_transitions WHERE workspace_id=$1 AND rule_id=$2 ORDER BY revision DESC LIMIT 256
                """, Uuid(workspace), Uuid(rule));
            await using var r = await query.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) rows.Add(new(r.GetInt64(0), r.GetInt32(1), r.GetFieldValue<DateTimeOffset>(2),
                r.GetString(3), r.GetInt16(4), r.IsDBNull(5) ? null : r.GetGuid(5), r.GetInt16(6), r.GetString(7), OptionalTime(r, 8)));
            return rows.ToImmutable();
        }, token);

    public Task<ImmutableArray<IncidentDelivery>> ReadNotificationInboxAsync(Guid workspace, CancellationToken token) =>
        ReadAsync(async (db, ct) =>
        {
            var messages = ImmutableArray.CreateBuilder<IncidentDelivery>();
            using var query = db.Command("""
                SELECT rule_id,revision,transition,severity FROM observability.incident_transitions
                WHERE workspace_id=$1 AND delivery_status='Delivered' ORDER BY delivered_at DESC,rule_id,revision DESC LIMIT 256
                """, Uuid(workspace));
            await using var r = await query.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) messages.Add(new(workspace, r.GetGuid(0), r.GetInt64(1), r.GetString(2), r.GetInt16(3)));
            return messages.ToImmutable();
        }, token);

    public async Task<bool> DeliverIncidentAsync(IIncidentNotificationSink sink, CancellationToken token)
    {
        // Claim one pending item; a process crash leaves a bounded visibility timeout. Delivery is at least once.
        // A crash on the eighth attempt has an unknown delivery outcome. Preserve its history for inspection.
        await ReadAsync((db, ct) => db.ExecuteAsync("""
            UPDATE observability.incident_transitions SET delivery_status='Exhausted'
            WHERE (workspace_id,rule_id,revision) IN (
                SELECT workspace_id,rule_id,revision FROM observability.incident_transitions
                WHERE delivery_status IN ('Pending','Retry') AND delivery_attempts=8 AND next_delivery_at<=clock_timestamp()
                LIMIT 32 FOR UPDATE SKIP LOCKED)
            """, ct), token);
        var pending = await ReadAsync(async (db, ct) =>
        {
            using var query = db.Command("""
                WITH due AS (SELECT workspace_id,rule_id,revision FROM observability.incident_transitions
                    WHERE delivery_status IN ('Pending','Retry') AND delivery_attempts<8 AND next_delivery_at<=clock_timestamp()
                    ORDER BY next_delivery_at,workspace_id,rule_id,revision LIMIT 1 FOR UPDATE SKIP LOCKED)
                UPDATE observability.incident_transitions t SET delivery_attempts=LEAST(8,t.delivery_attempts+1),
                    next_delivery_at=clock_timestamp()+interval '60 seconds'
                FROM due WHERE (t.workspace_id,t.rule_id,t.revision)=(due.workspace_id,due.rule_id,due.revision)
                RETURNING t.workspace_id,t.rule_id,t.revision,t.transition,t.severity,t.delivery_attempts,t.policy_version
                """);
            await using var r = await query.ExecuteReaderAsync(ct);
            return await r.ReadAsync(ct) ? new PendingNotification(new(r.GetGuid(0), r.GetGuid(1), r.GetInt64(2), r.GetString(3), r.GetInt16(4)), r.GetInt16(5), r.GetInt32(6)) : null;
        }, token);
        if (pending is null) return false;
        var m = pending.Message;
        var request = Guid.NewGuid();
        var policy = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"incident-notification-v1\n{m.Workspace:D}\n{m.Rule:D}\n{pending.PolicyVersion}"))));
        var evidence = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"{m.Revision}\n{m.Transition}\n{m.Severity}\n{pending.Attempt}"))));
        await Record(GovernanceOutcome.Allowed, token);
        bool success = false, attempted = false;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            success = await IncidentTransaction(m.Workspace, m.Rule, null, async (db, ct) =>
            {
                var latest = await db.ScalarAsync("""
                    SELECT version=$3 AND policy->>'enabled'='true'
                    FROM observability.incident_policies WHERE workspace_id=$1 AND rule_id=$2 ORDER BY version DESC LIMIT 1
                    """, ct, Uuid(m.Workspace), Uuid(m.Rule), Int(pending.PolicyVersion));
                if (latest is not true) return false;
                ct.ThrowIfCancellationRequested();
                attempted = true;
                await sink.DeliverAsync(m, ct);
                return true;
            }, deadline.Token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            using var cancelledBudget = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await Record(attempted ? GovernanceOutcome.Unconfirmed : GovernanceOutcome.Denied, cancelledBudget.Token);
            throw;
        }
        catch (Exception) when (!token.IsCancellationRequested) { }
        using var evidenceBudget = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await Record(success ? GovernanceOutcome.Resolved : attempted ? GovernanceOutcome.Unconfirmed : GovernanceOutcome.Denied,
            evidenceBudget.Token);
        await ReadAsync((db, ct) => db.ExecuteAsync("""
            UPDATE observability.incident_transitions SET delivery_status=$5,
                delivered_at=CASE WHEN $5='Delivered' THEN clock_timestamp() END,
                next_delivery_at=clock_timestamp()+make_interval(secs=>power(2,delivery_attempts)::integer)
            WHERE workspace_id=$1 AND rule_id=$2 AND revision=$3 AND delivery_attempts=$4 AND delivery_status IN ('Pending','Retry')
            """, ct, Uuid(m.Workspace), Uuid(m.Rule), Big(m.Revision), Small(pending.Attempt), Text(success ? "Delivered" : pending.Attempt >= 8 ? "Exhausted" : "Retry")), token);
        return true;

        Task Record(GovernanceOutcome outcome, CancellationToken ct) => RecordGovernanceDecisionAsync(
            new(GovernanceRule.DeliveryAuthority, outcome, request, ArtifactDigest: evidence, PolicyDigest: policy,
                Before: pending.Attempt) { Workspace = m.Workspace, Recipient = m.Workspace },
            outcome == GovernanceOutcome.Denied ? SecurityDecision.AuthorityDenied : SecurityDecision.AuthorityAllowed, ct);
    }

    public Task<int> PruneDeliveredIncidentsAsync(DateTimeOffset before, CancellationToken token) =>
        ReadAsync((db, ct) => db.ExecuteAsync("""
            DELETE FROM observability.incident_transitions WHERE (workspace_id,rule_id,revision) IN
            (SELECT workspace_id,rule_id,revision FROM observability.incident_transitions
             WHERE delivery_status='Delivered' AND delivered_at<$1 ORDER BY delivered_at LIMIT 128)
            """, ct, Time(before)), token);
}
