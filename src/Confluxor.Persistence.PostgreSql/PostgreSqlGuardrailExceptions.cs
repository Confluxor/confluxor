using Confluxor.Core.Observability;

namespace Confluxor.Persistence.PostgreSql;

public enum GuardrailRequestKind { Preview = 1, Activate = 2, Use = 3, Revoke = 6 }

public sealed record GuardrailRequest(GuardrailRequestKind Kind, Guid Workspace, Guid Actor,
    string Rule, string Operation, int PolicyVersion, Guid Request, Guid Grant, string Binding, int DurationSeconds)
{
    internal DateTimeOffset? AbsoluteExpiry { get; init; }
    internal IReadOnlyList<GovernanceAttribution>? ApprovalEvidence { get; init; }
}

public sealed record GuardrailDecision(bool Allowed, Guid Grant, DateTimeOffset ExpiresAt);

public sealed partial class PostgreSqlOrchestrationPersistence
{
    private const int GuardrailExpiryBatchSize = 128;

    /// <summary>Recheck the exact acknowledged use against the current grant and database clock.</summary>
    public Task<bool> IsGuardrailUseCurrentAsync(GuardrailRequest request, CancellationToken token) =>
        request.Kind != GuardrailRequestKind.Use ? Task.FromResult(false) :
        ReadAsync((db, ct) => GuardrailUseCurrentAsync(db, request, ct), token);

    // The diagnostic has no external effects. Holding the same workspace lock
    // orders its invocation against early restoration on another connection.
    internal Task<string?> RunGuardrailDiagnosticAsync(GuardrailRequest request, Func<bool> currentOwner,
        Func<string> diagnostic, CancellationToken token) =>
        request.Kind != GuardrailRequestKind.Use ? Task.FromResult<string?>(null) :
        UseAsync<string?>(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(ct);
            var db = new Session(connection, transaction);
            await LockGuardrailWorkspaceAsync(db, request.Workspace, ct);
            if (!await GuardrailUseCurrentAsync(db, request, ct) || !currentOwner()) return null;
            ct.ThrowIfCancellationRequested();
            return diagnostic();
        }, token);

    /// <summary>Orders a committed, single-use admission against restoration through the actual invocation.</summary>
    internal Task<bool> InvokeGuardrailEffectAsync(GuardrailRequest request, Func<CancellationToken, Task<bool>> authorize,
        Func<bool> currentIdentityAndRegistry, Func<CancellationToken, Task> invoke, CancellationToken token) =>
        request.Kind != GuardrailRequestKind.Use ? Task.FromResult(false) :
        UseAsync(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(ct);
            var db = new Session(connection, transaction);
            await LockGuardrailWorkspaceAsync(db, request.Workspace, ct);
            if (!await GuardrailUseCurrentAsync(db, request, ct) || !await authorize(ct) ||
                !await GuardrailUseCurrentAsync(db, request, ct) || !currentIdentityAndRegistry()) return false;
            ct.ThrowIfCancellationRequested();
            await invoke(ct);
            return true;
        }, token);

    /// <summary>Observe a previously admitted use without consulting it as new execution authority.</summary>
    internal Task<int?> ObserveGuardrailEffectAsync(GuardrailRequest request, Func<CancellationToken, Task<bool>> authorize,
        Func<CancellationToken, Task<int>> observe, Func<int, GovernanceAttribution> evidence, CancellationToken token) =>
        UseAsync<int?>(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(ct);
            var db = new Session(connection, transaction);
            await LockGuardrailWorkspaceAsync(db, request.Workspace, ct);
            var admitted = await db.ScalarAsync("""
                SELECT EXISTS (SELECT FROM observability.guardrail_exception_events
                    WHERE workspace_id=$1 AND request_id=$2 AND grant_id=$3 AND actor_id=$4
                      AND policy_version=$5 AND rule_id=$6 AND operation_id=$7 AND binding=$8 AND kind=3)
                """, ct, Uuid(request.Workspace), Uuid(request.Request), Uuid(request.Grant), Uuid(request.Actor),
                Int(request.PolicyVersion), Text(request.Rule), Text(request.Operation), Text(request.Binding));
            if (admitted is not true || !await authorize(ct)) return null;
            int outcome = await observe(ct);
            var now = new DateTimeOffset((DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct))!);
            await AppendOperationalEventsAsync(db,
                [SecurityEvent(SecurityDecision.ReconciliationRequired, null, null, null, null, null, now)
                    with { Governance = evidence(outcome) }], ct);
            committing();
            await transaction.CommitAsync(ct);
            return outcome;
        }, token);

    private static async Task<bool> GuardrailUseCurrentAsync(Session db, GuardrailRequest request, CancellationToken ct) =>
        await db.ScalarAsync("""
            SELECT EXISTS (
              SELECT FROM observability.guardrail_exception_events used
              JOIN observability.guardrail_exception_events active
                ON active.workspace_id=used.workspace_id AND active.grant_id=used.grant_id
                AND active.actor_id=used.actor_id AND active.policy_version=used.policy_version
                AND active.rule_id=used.rule_id AND active.operation_id=used.operation_id
                AND active.binding=used.binding
              WHERE used.workspace_id=$1 AND used.request_id=$2 AND used.grant_id=$3 AND used.actor_id=$4
                AND used.policy_version=$5 AND used.rule_id=$6 AND used.operation_id=$7 AND used.binding=$8
                AND used.kind=3 AND active.kind=2 AND active.expires_at>clock_timestamp()
                AND NOT EXISTS (SELECT FROM observability.guardrail_exception_events restored
                    WHERE restored.workspace_id=active.workspace_id AND restored.grant_id=active.grant_id AND restored.kind=5)
            )
            """, ct, Uuid(request.Workspace), Uuid(request.Request), Uuid(request.Grant), Uuid(request.Actor),
            Int(request.PolicyVersion), Text(request.Rule), Text(request.Operation), Text(request.Binding)) is true;

    private static Task<object?> LockGuardrailWorkspaceAsync(Session db, Guid workspace, CancellationToken ct) =>
        db.ScalarAsync("SELECT pg_advisory_xact_lock(hashtextextended($1::uuid::text, 682831))", ct, Uuid(workspace));

    /// <summary>Serializes one workspace's privileged decisions and commits the evidence before returning authority.</summary>
    public Task<GuardrailDecision> RecordGuardrailRequestAsync(GuardrailRequest request, CancellationToken token) =>
        RecordGuardrailRequestAsync(request, null, token);

    internal Task<GuardrailDecision> RecordGuardrailRequestAsync(GuardrailRequest request, Func<bool>? currentOwner,
        CancellationToken token) =>
        request.DurationSeconds is < 1 or > 300
            ? throw new ArgumentOutOfRangeException(nameof(request))
            : UseAsync(async (connection, markCommitting, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(ct);
            var db = new Session(connection, transaction);
            await LockGuardrailWorkspaceAsync(db, request.Workspace, ct);
            var now = new DateTimeOffset((DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
                ?? throw new InvalidOperationException("The database clock is unavailable.")));
            await RecordExpiredGuardrailsAsync(db, request.Workspace, now, GuardrailExpiryBatchSize, ct,
                request.Rule, request.Operation);
            var alreadySeen = await db.ScalarAsync("""
                SELECT EXISTS (SELECT FROM observability.guardrail_exception_events
                    WHERE workspace_id=$1 AND request_id=$2 AND (NOT $3 OR kind=5))
                """, ct, Uuid(request.Workspace), Uuid(request.Request),
                Bool(request.Kind == GuardrailRequestKind.Revoke)) is true;

            var grant = request.Kind is GuardrailRequestKind.Preview or GuardrailRequestKind.Activate
                ? Guid.NewGuid() : request.Grant;
            var limit = now.AddSeconds(request.DurationSeconds);
            var expiry = request.AbsoluteExpiry is { } exact && exact < limit ? exact : limit;
            var allowed = false;
            if (!alreadySeen && expiry > now)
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

            // An activation consumes the preview's exact request ID. Restoration
            // keeps the grant ID as its natural key, shared with automatic expiry.
            if (currentOwner?.Invoke() == false)
                return new GuardrailDecision(false, Guid.Empty, now);
            var recordId = allowed && request.Kind == GuardrailRequestKind.Activate ? request.Grant : request.Request;
            var revoking = allowed && request.Kind == GuardrailRequestKind.Revoke;
            var kind = allowed ? (revoking ? (short)5 : (short)request.Kind) : (short)4;
            var written = await AppendAsync(recordId);
            if (!allowed && written == 0)
            {
                // The lifecycle key is intentionally unique. Retain each repeated
                // denial in the mandatory archive with its original request identity.
                await AppendOperationalEventsAsync(db,
                    [SecurityEvent(SecurityDecision.AuthorityDenied, null, null, null, null, null, now) with
                    {
                        Governance = new(GovernanceRule.GuardrailEligibility, GovernanceOutcome.Denied,
                            request.Request, request.Actor, PolicyDigest: request.Binding, Before: (int)request.Kind)
                            { Workspace = request.Workspace, Recipient = request.Actor }
                    }], ct);
            }
            else if (written != 1)
                throw new InvalidOperationException("A guardrail decision could not be appended.");
            if (allowed && request.ApprovalEvidence is { } approval)
                await AppendOperationalEventsAsync(db, approval.Select(evidence =>
                    SecurityEvent(SecurityDecision.AuthorityAllowed, null, null, null, null, null, now) with
                    { Governance = evidence }), ct);
            ct.ThrowIfCancellationRequested();
            if (currentOwner?.Invoke() == false)
                return new GuardrailDecision(false, Guid.Empty, now);
            markCommitting();
            await transaction.CommitAsync(ct);
            return new GuardrailDecision(allowed, allowed ? grant : Guid.Empty, allowed && !revoking ? expiry : now);

            Task<int> AppendAsync(Guid id) => db.ExecuteAsync("""
                INSERT INTO observability.guardrail_exception_events
                    (workspace_id,request_id,actor_id,rule_id,operation_id,policy_version,kind,grant_id,binding,recorded_at,expires_at)
                VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11)
                ON CONFLICT (workspace_id,request_id,kind) DO NOTHING
                """, ct, Uuid(request.Workspace), Uuid(id), Uuid(request.Actor), Text(request.Rule),
                Text(request.Operation), Int(request.PolicyVersion), Small(kind), Uuid(grant),
                Text(request.Binding), Time(now), Time(expiry));
        }, token);

    public Task<int> RecordExpiredGuardrailsAsync(CancellationToken token) =>
        UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(ct);
            var db = new Session(connection, transaction);
            var workspaces = new List<Guid>();
            await using (var command = db.Command("""
                SELECT active.workspace_id
                FROM observability.guardrail_exception_events active
                WHERE active.kind=2 AND active.expires_at<=statement_timestamp()
                  AND NOT EXISTS (SELECT FROM observability.guardrail_exception_events restored
                    WHERE restored.workspace_id=active.workspace_id AND restored.request_id=active.grant_id AND restored.kind=5)
                GROUP BY active.workspace_id
                ORDER BY min(active.expires_at),active.workspace_id
                LIMIT $1
                """, Int(GuardrailExpiryBatchSize)))
            await using (var rows = await command.ExecuteReaderAsync(ct))
                while (await rows.ReadAsync(ct)) workspaces.Add(rows.GetGuid(0));

            var count = 0;
            foreach (var workspace in workspaces)
            {
                // Use the same lock as foreground decisions. Skip a busy workspace
                // instead of holding its neighbours behind a concurrent decision.
                if (await db.ScalarAsync("SELECT pg_try_advisory_xact_lock(hashtextextended($1::uuid::text, 682831))",
                        ct, Uuid(workspace)) is not true) continue;
                var now = new DateTimeOffset((DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
                    ?? throw new InvalidOperationException("The database clock is unavailable.")));
                count += await RecordExpiredGuardrailsAsync(db, workspace, now, GuardrailExpiryBatchSize - count, ct);
                if (count == GuardrailExpiryBatchSize) break;
            }
            ct.ThrowIfCancellationRequested();
            committing();
            await transaction.CommitAsync(ct);
            return count;
        }, token);

    private static Task<int> RecordExpiredGuardrailsAsync(Session db, Guid workspace, DateTimeOffset now, int limit,
        CancellationToken token, string? rule = null, string? operation = null) =>
        db.ExecuteAsync("""
            INSERT INTO observability.guardrail_exception_events
                (workspace_id,request_id,actor_id,rule_id,operation_id,policy_version,kind,grant_id,binding,recorded_at,expires_at)
            SELECT active.workspace_id, active.grant_id, active.actor_id, active.rule_id, active.operation_id, active.policy_version,
                5, active.grant_id, active.binding, $2, active.expires_at
            FROM observability.guardrail_exception_events active
            WHERE active.workspace_id=$1 AND active.kind=2 AND active.expires_at<=$2
              AND ($4::text IS NULL OR (active.rule_id=$4 AND active.operation_id=$5))
              AND NOT EXISTS (SELECT FROM observability.guardrail_exception_events restored
                  WHERE restored.workspace_id=active.workspace_id AND restored.request_id=active.grant_id AND restored.kind=5)
            ORDER BY active.expires_at,active.grant_id
            LIMIT $3
            ON CONFLICT (workspace_id,request_id,kind) DO NOTHING
            """, token, Uuid(workspace), Time(now), Int(limit), Text(rule), Text(operation));
}
