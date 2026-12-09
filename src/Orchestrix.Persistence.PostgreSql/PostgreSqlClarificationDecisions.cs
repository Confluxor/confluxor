using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IClarificationDecisionStore
{
    public async Task<SchedulingResult> DecideClarificationAsync(ClarificationDecision decision,Func<bool> currentIdentity,
        Func<Guid,bool> verifiedUser,CancellationToken token)
    {
        if (decision.Request==Guid.Empty || decision.Job==Guid.Empty || decision.Actor==Guid.Empty ||
            decision.CommandDigest.Length!=64 || !decision.CommandDigest.All(char.IsAsciiHexDigitLower))
            throw new ArgumentException("Invalid clarification decision.",nameof(decision));
        await AppendGovernanceAsync(decision.Intent(),token);
        try
        {
            // An answer can readmission-probe against all capacity, holds, rate history and funding.
            // Supersession can cancel a dispatched job and wake capacity waiters.
            var dependencies=decision.Change is ClarificationChange.Assignment ? new MutationDependencies(decision.Job) : null;
            DateTimeOffset? sourceUntil=null;
            ScheduledStepInputs? resumed=null;
            return await TransactAsync(tx=>
            {
                var result=decision.Apply(tx,currentIdentity,verifiedUser);
                if (result.Status is SchedulingStatus.Applied or SchedulingStatus.Deferred)
                {
                    var after=tx.Snapshot;
                    if (Guid.TryParse(decision.Scope.Task,out var task))
                        sourceUntil=after.WorkSources.SingleOrDefault(s=>s.Tasks.Any(t=>t.Id==task))?.Checkpoint.FreshUntil;
                    if (decision.Change is ClarificationChange.Answer && result.Job?.State==ScheduledState.Queued)
                        resumed=after.Clarifications.LastOrDefault(item=>item.JobId==decision.Job)?.Inputs;
                }
                return result;
            },dependencies,token,acknowledged:decision.Evidence,checkBeforeCommit: async (db,result,ct)=>
            {
                if(result.Status is SchedulingStatus.Denied or SchedulingStatus.NotFound) return;
                var now=await DirectoryClockAsync(db,ct);
                if (sourceUntil<=now || resumed!=null && !resumed.Evaluate(WorkflowBoundary.Resume,now).Covered ||
                    !decision.Current(currentIdentity,verifiedUser)) throw new ClarificationIdentityWithdrawn();
            });
        }
        catch (ClarificationIdentityWithdrawn)
        {
            var denial=new SchedulingResult(SchedulingStatus.Denied,SchedulingReason.PolicyDenied);
            await AppendGovernanceAsync(decision.Evidence(denial,default),token);
            return denial;
        }
    }

    private sealed class ClarificationIdentityWithdrawn : Exception;
}
