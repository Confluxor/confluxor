namespace Orchestrix.Persistence.PostgreSql;

public enum GuardrailRequestKind { Preview = 1, Activate = 2, Use = 3, Revoke = 6 }

public sealed record GuardrailRequest(GuardrailRequestKind Kind, Guid Workspace, Guid Actor,
    string Rule, string Operation, int PolicyVersion, Guid Request, Guid Grant, string Binding, int DurationSeconds);

public sealed record GuardrailDecision(bool Allowed, Guid Grant, DateTimeOffset ExpiresAt);

public sealed partial class PostgreSqlOrchestrationPersistence
{
    /// <summary>Serializes one workspace's privileged decisions and commits the evidence before returning authority.</summary>
    public Task<GuardrailDecision> RecordGuardrailRequestAsync(GuardrailRequest request, CancellationToken token) =>
        request.DurationSeconds is < 1 or > 300
            ? throw new ArgumentOutOfRangeException(nameof(request))
            : UseAsync(async (connection, markCommitting, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(ct);
            var db = new Session(connection, transaction);
            await db.ScalarAsync("SELECT pg_advisory_xact_lock(hashtextextended($1::uuid::text, 682831))",
                ct, Uuid(request.Workspace));
            var now = new DateTimeOffset((DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
                ?? throw new InvalidOperationException("The database clock is unavailable.")));
            await RecordExpiredGuardrailsAsync(db, request.Workspace, now, ct);
            var alreadySeen = await db.ScalarAsync("""
                SELECT EXISTS (SELECT FROM observability.guardrail_exception_events
                    WHERE workspace_id=$1 AND request_id=$2 AND (NOT $3 OR kind=5))
                """, ct, Uuid(request.Workspace), Uuid(request.Request),
                Bool(request.Kind == GuardrailRequestKind.Revoke)) is true;

            var grant = request.Kind is GuardrailRequestKind.Preview or GuardrailRequestKind.Activate
                ? Guid.NewGuid() : request.Grant;
            var expiry = now.AddSeconds(request.DurationSeconds);
            var allowed = false;
            if (!alreadySeen)
            {
                switch (request.Kind)
                {
                    case GuardrailRequestKind.Preview:
                        allowed = true;
                        break;
                    case GuardrailRequestKind.Activate:
                        allowed = await db.ScalarAsync("""
                            SELECT EXISTS (SELECT FROM observability.guardrail_exception_events preview
                                WHERE workspace_id=$1 AND grant_id=$2 AND actor_id=$3 AND policy_version=$4
                                  AND rule_id=$5 AND operation_id=$6 AND binding=$7 AND kind=1 AND expires_at>$8
                                  AND NOT EXISTS (SELECT FROM observability.guardrail_exception_events restored
                                    WHERE restored.workspace_id=$1 AND restored.rule_id=$5 AND restored.operation_id=$6
                                      AND restored.kind=5 AND restored.recorded_at>=preview.recorded_at))
                               AND NOT EXISTS (SELECT FROM observability.guardrail_exception_events active
                                WHERE workspace_id=$1 AND rule_id=$5 AND operation_id=$6 AND kind=2
                                  AND (request_id=$2 OR (expires_at>$8 AND NOT EXISTS (
                                    SELECT FROM observability.guardrail_exception_events restored
                                    WHERE restored.workspace_id=$1 AND restored.grant_id=active.grant_id AND restored.kind=5))))
                            """, ct, Uuid(request.Workspace), Uuid(request.Grant), Uuid(request.Actor),
                            Int(request.PolicyVersion), Text(request.Rule), Text(request.Operation),
                            Text(request.Binding), Time(now)) is true;
                        break;
                    case GuardrailRequestKind.Revoke when request.Request != request.Grant:
                        break;
                    case GuardrailRequestKind.Revoke:
                    case GuardrailRequestKind.Use:
                        var until = await db.ScalarAsync("""
                            SELECT active.expires_at FROM observability.guardrail_exception_events active
                            WHERE workspace_id=$1 AND grant_id=$2 AND actor_id=$3 AND policy_version=$4
                              AND rule_id=$5 AND operation_id=$6 AND binding=$7 AND kind=2 AND expires_at>$8
                              AND NOT EXISTS (SELECT FROM observability.guardrail_exception_events restored
                                WHERE restored.workspace_id=active.workspace_id AND restored.grant_id=active.grant_id AND restored.kind=5)
                            """, ct, Uuid(request.Workspace), Uuid(request.Grant), Uuid(request.Actor),
                            Int(request.PolicyVersion), Text(request.Rule), Text(request.Operation),
                            Text(request.Binding), Time(now));
                        if (until is DateTime value)
                        {
                            expiry = new(value);
                            allowed = true;
                        }
                        break;
                }
            }

            // An activation consumes the preview's exact request ID. A use retains the
            // current grant's expiration, so a repeated or pending operation cannot extend it.
            var recordId = allowed && request.Kind == GuardrailRequestKind.Activate ? request.Grant : request.Request;
            // Early restoration uses the same journal key as expiry. A denied attempt
            // cannot consume that key or prevent the owner from restoring an active rule.
            var revoking = allowed && request.Kind == GuardrailRequestKind.Revoke;
            var kind = allowed ? (revoking ? (short)5 : (short)request.Kind) : (short)4;
            var written = await db.ExecuteAsync("""
                INSERT INTO observability.guardrail_exception_events
                    (workspace_id,request_id,actor_id,rule_id,operation_id,policy_version,kind,grant_id,binding,recorded_at,expires_at)
                VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11)
                ON CONFLICT DO NOTHING
                """, ct, Uuid(request.Workspace), Uuid(recordId), Uuid(request.Actor), Text(request.Rule),
                Text(request.Operation), Int(request.PolicyVersion), Small(kind), Uuid(grant),
                Text(request.Binding), Time(now), Time(expiry));
            if (revoking)
                allowed = written == 1;
            markCommitting();
            await transaction.CommitAsync(ct);
            return new GuardrailDecision(allowed, allowed ? grant : Guid.Empty, allowed && !revoking ? expiry : now);
        }, token);

    public Task<int> RecordExpiredGuardrailsAsync(CancellationToken token) =>
        UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(ct);
            var db = new Session(connection, transaction);
            var now = (DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
                ?? throw new InvalidOperationException("The database clock is unavailable."));
            var count = await RecordExpiredGuardrailsAsync(db, null, new DateTimeOffset(now), ct);
            committing();
            await transaction.CommitAsync(ct);
            return count;
        }, token);

    private static Task<int> RecordExpiredGuardrailsAsync(Session db, Guid? workspace, DateTimeOffset now,
        CancellationToken token) =>
        db.ExecuteAsync("""
            INSERT INTO observability.guardrail_exception_events
            SELECT active.workspace_id, active.grant_id, active.actor_id, active.rule_id, active.operation_id, active.policy_version,
                5, active.grant_id, active.binding, $2, active.expires_at
            FROM observability.guardrail_exception_events active
            WHERE ($1::uuid IS NULL OR active.workspace_id=$1) AND active.kind=2 AND active.expires_at<=$2
              AND NOT EXISTS (SELECT FROM observability.guardrail_exception_events restored
                  WHERE restored.workspace_id=active.workspace_id AND restored.request_id=active.grant_id AND restored.kind=5)
            ORDER BY active.expires_at,active.workspace_id,active.grant_id
            LIMIT 128
            ON CONFLICT DO NOTHING
            """, token, Uuid(workspace), Time(now));
}
