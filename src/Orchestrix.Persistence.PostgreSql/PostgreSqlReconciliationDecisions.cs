using System.Collections.Immutable;
using NpgsqlTypes;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IReconciliationDecisionStore
{
    public async Task<ReconciliationDecisionResult> DecideReconciliationAsync(ReconciliationDecision decision,
        ExecutionRecord? receipt, Func<bool> currentIdentity, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(currentIdentity);
        if (decision.Request == Guid.Empty || decision.Workspace == Guid.Empty || decision.Actor == Guid.Empty ||
            !Enum.IsDefined(decision.Phase) || (decision.Phase == ReconciliationPhase.CaseDisclosure
                ? decision.Limit is < 1 or > 100 || decision.Job != Guid.Empty || decision.Dispatch != Guid.Empty
                : decision.Job == Guid.Empty || decision.Dispatch == Guid.Empty || decision.Version < 1))
            throw new ArgumentException("Invalid reconciliation decision scope.", nameof(decision));
        var dependencies = new MutationDependencies(decision.Job, Dispatch: decision.Dispatch, Settlement: decision.Dispatch,
                WakeWaiters: decision.Phase == ReconciliationPhase.Settlement);
        try
        {
            if (decision.Phase == ReconciliationPhase.CaseDisclosure)
                return await ReadReconciliationCasesAsync(decision, currentIdentity, token);
            return await TransactAsync(tx => decision.Evaluate(tx, currentIdentity(), receipt), dependencies, token,
                acknowledged: decision.Evidence, beforeCommit: result =>
                {
                    if (result.MembershipRevision.HasValue && !currentIdentity()) throw new ReconciliationIdentityWithdrawn();
                });
        }
        catch (ReconciliationIdentityWithdrawn)
        {
            // The attempted change rolled back with its journal entry. Commit just the denial on a clean connection.
            var denial = new ReconciliationDecisionResult(new(SchedulingStatus.NotFound));
            await AppendGovernanceAsync(decision.Evidence(denial, default), token);
            return denial;
        }
    }

    private Task<ReconciliationDecisionResult> ReadReconciliationCasesAsync(ReconciliationDecision decision,
        Func<bool> currentIdentity, CancellationToken token) => UseAsync(async (connection, committing, ct) =>
    {
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
        var db = new Session(connection, transaction);
        bool Admin(WorkspaceMembership? member) => member is { Role: WorkspaceRole.Administrator, Status: MembershipStatus.Active };
        // Discover only the tenant's page before taking the write lock. A withdrawal while this query
        // is pending is observed under ReadCommitted by the second membership read.
        var initial = await CurrentMembershipAsync(db, decision.Workspace, decision.Actor, ct);
        var discovered = currentIdentity() && Admin(initial);
        var candidates = discovered ? await ReadPage(null) : [];
        await CheckSchedulingFormatAsync(db, true, ct);
        var member = await CurrentMembershipAsync(db, decision.Workspace, decision.Actor, ct);
        var result = new ReconciliationDecisionResult(new(SchedulingStatus.NotFound));
        if (discovered && member != null && member == initial && currentIdentity())
        {
            var cases = candidates.IsEmpty ? [] : await ReadPage(candidates.Select(c => c.Job).ToArray());
            result = new(new(SchedulingStatus.Applied), member.Revision, cases);
        }
        var now = (DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
            ?? throw new InvalidOperationException("The database clock is unavailable."));
        await AppendOperationalEventsAsync(db, [decision.Evidence(result, new DateTimeOffset(now))], ct);
        if (result.Cases.HasValue && !currentIdentity()) throw new ReconciliationIdentityWithdrawn();
        committing();
        await transaction.CommitAsync(ct);
        return result;

        async Task<ImmutableArray<ReconciliationCase>> ReadPage(Guid[]? selected)
        {
            var scopeForms = new[] { "D", "N", "B", "P", "X" }.Select(decision.Workspace.ToString).ToArray();
            const string query = """
                SELECT j.job_id,j.dispatch_id,j.version,j.reason FROM orchestration.scheduled_jobs j
                WHERE j.state=$1 AND j.dispatch_id IS NOT NULL AND j.job_id>$2
                  AND EXISTS (SELECT FROM orchestration.clarification_events c WHERE c.job_id=j.job_id
                    AND c.event_kind=$3 AND c.payload #>> '{Inputs,MembershipRevision}' IS NOT NULL
                    AND lower(btrim(c.payload #>> '{Inputs,Authority,Scope,Workspace}'))=ANY($4))
                """;
            const string order = " ORDER BY j.job_id LIMIT $5";
            using var cmd = db.Command(query + (selected == null ? order : " AND j.job_id=ANY($6)" + order),
                Small((short)ScheduledState.ReconciliationRequired), Uuid(decision.After), Small((short)ClarificationEventKind.Registered),
                Param(NpgsqlDbType.Array | NpgsqlDbType.Text, scopeForms), Int(decision.Limit));
            if (selected != null) cmd.Parameters.Add(Ids(selected));
            var rows = ImmutableArray.CreateBuilder<ReconciliationCase>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) rows.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetInt64(2),
                ((SchedulingReason)reader.GetInt16(3)).ToString()));
            return rows.ToImmutable();
        }
    }, token);

    private sealed class ReconciliationIdentityWithdrawn : Exception;
}
