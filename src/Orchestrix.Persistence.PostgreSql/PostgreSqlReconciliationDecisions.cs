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
        var dependencies = decision.Phase == ReconciliationPhase.CaseDisclosure ? null :
            new MutationDependencies(decision.Job, Dispatch: decision.Dispatch, Settlement: decision.Dispatch,
                WakeWaiters: decision.Phase == ReconciliationPhase.Settlement);
        try
        {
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

    private sealed class ReconciliationIdentityWithdrawn : Exception;
}
