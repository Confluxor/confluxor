using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IEngineeringContinuationAuthority
{
    public Task<bool> AcknowledgeContinuationAsync(Guid workspace, Guid task, Guid actor, Guid run,
        Guid checkpoint, string policy, Guid request, Func<bool> identityCurrent, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(identityCurrent);
        return TransactAsync(tx => identityCurrent() && tx.MayContinueEngineering(workspace, task, actor, run, checkpoint, policy),
            new MutationDependencies(run), token, acknowledged: (allowed, now) =>
                SecurityEvent(allowed ? SecurityDecision.AuthorityAllowed : SecurityDecision.AuthorityDenied,
                    allowed ? workspace : null, allowed ? task : null, allowed ? run : null, null,
                    allowed ? null : SchedulingReason.PolicyDenied, now, allowed ? run : null) with
                {
                    Governance = new(GovernanceRule.EngineeringContinuation,
                        allowed ? GovernanceOutcome.Allowed : GovernanceOutcome.Denied, request, actor,
                        ArtifactDigest: allowed ? IEngineeringContinuationAuthority.ResourceDigest(task, run, checkpoint) : null,
                        PolicyDigest: allowed ? policy : null)
                    { Workspace = allowed ? workspace : null }
                });
    }
}
