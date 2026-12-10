using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;

namespace Confluxor.Persistence.PostgreSql;

internal sealed record GuardrailHistoryCursor(DateTimeOffset At, int Source, Guid Request, long Ordinal);
internal sealed record GuardrailHistoryRow(Guid Request, string Action, string Outcome, DateTimeOffset At, DateTimeOffset ExpiresAt);
internal sealed record GuardrailHistoryPage(IReadOnlyList<GuardrailHistoryRow> Rows, GuardrailHistoryCursor? NextAfter);

public sealed partial class PostgreSqlOrchestrationPersistence
{
    private const int GuardrailHistoryPageSize = 25;

    private static Task<object?> OwnsGuardrailGrantAsync(Session db, Guid workspace, Guid actor, Guid grant,
        CancellationToken token) =>
        db.ScalarAsync("""
            SELECT EXISTS(SELECT FROM observability.guardrail_exception_events
                WHERE workspace_id=$1 AND actor_id=$2 AND grant_id=$3 AND kind=2)
            """, token, Uuid(workspace), Uuid(actor), Uuid(grant));

    internal Task<GuardrailHistoryPage?> ReadGuardrailHistoryAsync(Guid workspace, Guid actor, Guid grant,
        GuardrailHistoryCursor? after, CancellationToken token) =>
        ReadAsync<GuardrailHistoryPage?>(async (db, ct) =>
        {
            if (await CurrentMembershipAsync(db, workspace, actor, ct) is not { Status: MembershipStatus.Active } ||
                await OwnsGuardrailGrantAsync(db, workspace, actor, grant, ct) is not true) return null;

            using var command = db.Command("""
                WITH active AS MATERIALIZED (
                    SELECT * FROM observability.guardrail_exception_events
                    WHERE workspace_id=$1 AND actor_id=$2 AND grant_id=$3 AND kind=2
                ), lifecycle AS MATERIALIZED (
                    SELECT history.* FROM active
                    JOIN observability.guardrail_exception_events history
                        USING (workspace_id, actor_id, rule_id, operation_id, policy_version, binding)
                    WHERE history.grant_id=$3 OR (history.kind=1 AND history.grant_id=active.request_id)
                        OR (history.kind=4 AND history.request_id IN (active.request_id, active.grant_id))
                ), decisions AS (
                    SELECT request_id, recorded_at, expires_at, 0 AS source, kind::bigint AS ordinal,
                           CASE kind WHEN 1 THEN 'Preview' WHEN 2 THEN 'Activate' WHEN 3 THEN 'Use'
                               WHEN 4 THEN 'Request' ELSE 'Restore' END AS action,
                           CASE WHEN kind=4 THEN 'Denied' WHEN kind=3 THEN 'Exceptional'
                               WHEN kind=5 AND recorded_at>=expires_at THEN 'Expired'
                               WHEN kind=5 THEN 'Restored' ELSE 'Allowed' END AS outcome
                    FROM lifecycle
                    UNION ALL
                    SELECT target.request_id, evidence.observed_at, target.expires_at, 1, evidence.sequence,
                           CASE WHEN evidence.state=$11 THEN 'Reconcile'
                               WHEN evidence.governance->>'before'='3' THEN 'Use' ELSE 'Request' END,
                           CASE evidence.governance->>'outcome'
                               WHEN '2' THEN 'Denied' WHEN '4' THEN 'Unconfirmed'
                               WHEN '5' THEN CASE WHEN evidence.state=$11 THEN 'Reconciled' ELSE 'Resolved' END END
                    FROM observability.operational_events evidence
                    JOIN LATERAL (
                        SELECT entry.request_id, entry.expires_at FROM lifecycle entry
                        WHERE entry.request_id::text=evidence.governance->>'request'
                            AND entry.binding=evidence.governance->>'policyDigest'
                            AND (entry.kind=3 AND evidence.governance->>'before'='3'
                                 OR entry.kind=4 AND evidence.governance->>'outcome'='2')
                        ORDER BY entry.kind LIMIT 1
                    ) target ON true
                    WHERE evidence.workspace_id='00000000-0000-0000-0000-000000000000'
                        AND evidence.kind='security-decision' AND evidence.governance->>'version'='1'
                        AND evidence.governance->>'rule'=$10
                        AND evidence.governance->>'workspace'=$9
                        AND evidence.governance->>'actor'=$2::uuid::text AND evidence.governance->>'recipient'=$2::uuid::text
                        AND evidence.governance->>'privilegedEffect' IS NULL AND evidence.governance->>'deployment' IS NULL
                        AND evidence.governance->>'outcome' IN ('2','4','5')
                )
                SELECT request_id, recorded_at, expires_at, source, ordinal, action, outcome FROM decisions
                WHERE (recorded_at,source,request_id,ordinal)>($4,$5,$6,$7)
                ORDER BY recorded_at,source,request_id,ordinal LIMIT $8
                """, Uuid(workspace), Uuid(actor), Uuid(grant), Time(after?.At ?? DateTimeOffset.UnixEpoch),
                Int(after?.Source ?? 0), Uuid(after?.Request ?? Guid.Empty), Big(after?.Ordinal ?? 0),
                Int(GuardrailHistoryPageSize + 1), Text(workspace.ToString("D")),
                Text(((int)GovernanceRule.GuardrailEligibility).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                Int((int)SecurityDecision.ReconciliationRequired));
            var rows = new List<GuardrailHistoryRow>();
            GuardrailHistoryCursor? cursor = null;
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                if (rows.Count == GuardrailHistoryPageSize) return new(rows, cursor);
                var request = reader.GetGuid(0);
                var at = new DateTimeOffset(reader.GetDateTime(1));
                rows.Add(new(request, reader.GetString(5), reader.GetString(6), at, new(reader.GetDateTime(2))));
                cursor = new(at, reader.GetInt32(3), request, reader.GetInt64(4));
            }
            return new(rows, null);
        }, token);
}
