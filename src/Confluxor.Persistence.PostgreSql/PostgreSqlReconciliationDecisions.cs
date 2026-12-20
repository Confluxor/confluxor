using Confluxor.Core.Observability;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;

namespace Confluxor.Persistence.PostgreSql;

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
        var dependencies = new MutationDependencies(decision.Job, Dispatch: decision.Dispatch,
                Settlement: decision.SettlementLookupId,
                WakeWaiters: decision.Phase == ReconciliationPhase.Settlement);
        try
        {
            if (decision.Phase == ReconciliationPhase.CaseDisclosure)
                return await ReadReconciliationCasesAsync(decision, currentIdentity, token);
            return await TransactAsync(tx => decision.Evaluate(tx, currentIdentity(), receipt), dependencies, token,
                operation: decision.ProviderSettlement(),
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
        for (var attempt = 0; attempt < 3; ++attempt)
        {
            var observed = await ReadReconciliationSnapshotAsync(connection,decision.Workspace,decision.Actor,
                decision.After,decision.Limit,currentIdentity,ct);
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            var member = await CurrentMembershipAsync(db, decision.Workspace, decision.Actor, ct);
            var result = new ReconciliationDecisionResult(new(SchedulingStatus.NotFound));
            if (currentIdentity() && observed.Rows.HasValue && member is {Role:WorkspaceRole.Administrator, Status:MembershipStatus.Active})
            {
                // Includes new matching cases entering a previously discovered page.
                if (await SchedulingRevisionAsync(db,ct) != observed.Version) continue;
                result = new(new(SchedulingStatus.Applied),member.Revision,observed.Rows);
            }
            var now = await DirectoryClockAsync(db,ct);
            await AppendOperationalEventsAsync(db,[decision.Evidence(result,now)],ct);
            if (result.Cases.HasValue && !currentIdentity()) throw new ReconciliationIdentityWithdrawn();
            committing();
            await transaction.CommitAsync(ct);
            return result;
        }
        throw new OperationalQueryCapacityException();
    }, token);

    private sealed class ReconciliationIdentityWithdrawn : Exception;
}
