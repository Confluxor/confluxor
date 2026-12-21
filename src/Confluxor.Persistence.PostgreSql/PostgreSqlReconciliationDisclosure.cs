using System.Collections.Immutable;
using System.Data;
using Npgsql;
using NpgsqlTypes;
using Confluxor.Core;
using Confluxor.Core.Scheduling;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence
{
    private static async Task<bool> IsReconciliationAdminAsync(Session db, Guid workspace, Guid actor, CancellationToken ct) =>
        await CurrentMembershipAsync(db,workspace,actor,ct) is {Status:MembershipStatus.Active,Role:WorkspaceRole.Administrator};

    private static string[] ScopeForms(Guid workspace) => new[] {"D","N","B","P","X"}.Select(workspace.ToString).ToArray();

    private static async Task<long> SchedulingRevisionAsync(Session db, CancellationToken ct) =>
        (long)(await db.ScalarAsync("SELECT version FROM orchestration.scheduler_state WHERE singleton AND format_version=1",ct)
            ?? throw new InvalidOperationException("Missing scheduling revision."));

    private static async Task<CaseCheckpoint> ReconciliationCheckpointAsync(NpgsqlConnection connection, Guid actor,
        WorkspaceProjection.ReconciliationPage page, Func<bool> currentIdentity, CancellationToken ct)
    {
        // Take a consistent full-page and version without holding the scheduler's writer.
        // A different job can enter the page while we wait; revalidate the version inside the final handoff.
        if (page.Limit is < 1 or > 100 || page.Rows.IsDefault || page.Rows.Length > page.Limit)
            throw new ArgumentException("Invalid reconciliation page.");
        var observed = await ReadReconciliationSnapshotAsync(connection,page.Workspace,actor,page.After,page.Limit,currentIdentity,ct);
        return new(observed.Version, MatchesPage:observed.Rows?.SequenceEqual(page.Rows) == true);
    }

    private static async Task<(long Version, ImmutableArray<ReconciliationCase>? Rows)> ReadReconciliationSnapshotAsync(
        NpgsqlConnection connection, Guid workspace, Guid actor, Guid after, int limit, Func<bool> currentIdentity, CancellationToken ct)
    {
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead,ct);
        var db = new Session(connection,transaction);
        await db.ExecuteAsync("SET TRANSACTION READ ONLY",ct);
        var version = await SchedulingRevisionAsync(db,ct);
        if (!currentIdentity() || !await IsReconciliationAdminAsync(db,workspace,actor,ct)) return (version,null);
        using var command = db.Command("""
            SELECT j.job_id,j.dispatch_id,j.version,j.reason,j.lease_expires_at,
                held.global_tokens,held.provider_tokens,held.global_slots,held.provider_slots
            FROM orchestration.scheduled_jobs j
            CROSS JOIN LATERAL (
                SELECT sum(r.held_amount) FILTER (WHERE a.scope=0 AND a.resource_kind=$6) AS global_tokens,
                    sum(r.held_amount) FILTER (WHERE a.scope=1 AND a.resource_kind=$6) AS provider_tokens,
                    sum(r.held_amount) FILTER (WHERE a.scope=0 AND a.resource_kind=$7) AS global_slots,
                    sum(r.held_amount) FILTER (WHERE a.scope=1 AND a.resource_kind=$7) AS provider_slots
                FROM accounting.resource_reservations r JOIN accounting.capacity_accounts a USING(account_id)
                WHERE r.job_id=j.job_id AND r.lease_epoch=j.lease_epoch AND r.held_amount>0
                    AND (a.scope=0 OR a.scope=1 AND a.scope_id=j.provider_id) AND a.resource_kind IN ($6,$7)
            ) held
            WHERE j.state=$1 AND j.dispatch_id IS NOT NULL AND j.job_id>$2
              AND EXISTS (SELECT FROM orchestration.clarification_events c WHERE c.job_id=j.job_id
                AND c.event_kind=$3 AND c.payload #>> '{Inputs,MembershipRevision}' IS NOT NULL
                AND lower(btrim(c.payload #>> '{Inputs,Authority,Scope,Workspace}'))=ANY($4))
            ORDER BY j.job_id LIMIT $5
            """,
            Small((short)ScheduledState.ReconciliationRequired),Uuid(after),Small((short)ClarificationEventKind.Registered),
            Param(NpgsqlDbType.Array | NpgsqlDbType.Text, ScopeForms(workspace)),Int(limit),
            Small((short)ResourceKind.OutputTokens),Small((short)ResourceKind.ConcurrentExecutions));
        var rows = ImmutableArray.CreateBuilder<ReconciliationCase>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) rows.Add(new(reader.GetGuid(0),reader.GetGuid(1),reader.GetInt64(2),
            ((SchedulingReason)reader.GetInt16(3)).ToString())
        {
            LeaseExpiresAtUtc = OptionalTime(reader, 4),
            HeldCapacity = ReconciliationHeldCapacity.Create(Amount(5), Amount(6), Amount(7), Amount(8))
        });
        decimal? Amount(int column) => reader.IsDBNull(column) ? null : reader.GetDecimal(column);
        return (version,rows.ToImmutable());
    }

    private static async Task<bool> MatchesReconciliationReceiptAsync(Session db, WorkspaceProjection.ReconciliationReceipt r,
        CancellationToken ct)
    {
        // Check the same exact dispatch, version and immutable registration as CheckResolution.
        // A later replay by a different current administrator may see the same terminal outcome.
        // Either the recorded receipt resolved this version, or an authenticated provider outcome
        // completed the case that this version identified (CheckResolution's provider replay rule).
        var reference = FormattableString.Invariant($"resolution:{r.Dispatch:N}:{r.Version}:");
        return await db.ScalarAsync("""
            SELECT EXISTS(SELECT FROM orchestration.scheduled_jobs j
                WHERE j.job_id=$1 AND j.dispatch_id=$2 AND j.governed AND j.state=$3
                  AND EXISTS (SELECT FROM orchestration.clarification_events c WHERE c.job_id=j.job_id
                     AND c.event_kind=$5 AND c.payload #>> '{Inputs,MembershipRevision}' IS NOT NULL
                     AND lower(btrim(c.payload #>> '{Inputs,Authority,Scope,Workspace}'))=ANY($6))
                  AND (EXISTS (SELECT FROM accounting.settlement_events s WHERE s.job_id=j.job_id
                          AND s.event_id=j.dispatch_id AND s.terminal_confirmed AND starts_with(s.evidence_reference,$4))
                    OR j.state=$7 AND j.terminal_confirmed AND j.version=$8+1 AND
                       (j.funding IN ($9,$10) OR personal.required) AND EXISTS (
                          SELECT FROM accounting.settlement_events s WHERE s.job_id=j.job_id AND s.terminal_confirmed
                             AND (s.evidence_reference=$11 OR starts_with(s.evidence_reference,$12) OR
                                  personal.required AND s.evidence_reference IN ($13,$14)))))
                FROM (SELECT coalesce((SELECT d.payload ->> 'PersonalProviderManagedSubscription' = 'true'
                          AND (d.payload #>> '{ProviderDispatch,Funding}')::smallint = $15
                        FROM orchestration.clarification_events d WHERE d.job_id=$1 AND d.event_kind=$16
                        ORDER BY d.job_version DESC LIMIT 1), false) AS required) personal
            """,ct,Uuid(r.Job),Uuid(r.Dispatch),Small((short)r.State),Text(reference),Small((short)ClarificationEventKind.Registered),
            Param(NpgsqlDbType.Array|NpgsqlDbType.Text,ScopeForms(r.Workspace)),Small((short)ScheduledState.Completed),
            Big(r.Version),Small((short)ExecutionFunding.MeteredMonetary),Small((short)ExecutionFunding.PrepaidMonetaryCredit),
            Text(FormattableString.Invariant($"execution:{r.Dispatch:N}")),Text(FormattableString.Invariant($"late-provider:{r.Dispatch:N}:")),
            Text(FormattableString.Invariant($"build-output-limit:{r.Dispatch:N}")),Text(FormattableString.Invariant($"build-not-sent:{r.Dispatch:N}")),
            Small((short)ExecutionFunding.Subscription),Small((short)ClarificationEventKind.Dispatched)) is true;
    }
}
