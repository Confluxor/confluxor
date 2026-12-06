using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Observability;
using Orchestrix.Persistence.PostgreSql;

internal static class SecurityDecisionTests
{
    internal static Task ClassifiesReplaysAndKeepsUntrustedScopePrivate()
    {
        var now = DateTimeOffset.UnixEpoch;
        var id = Guid.NewGuid();
        var evidence = new SettlementEvidence(Guid.NewGuid(), id, true, [], "private-evidence-reference");
        var command = new SchedulingMutation.Reconcile(evidence);
        foreach (var (status, expected) in new[] {
            (SchedulingStatus.Conflict, SecurityDecision.ConflictingEvidence),
            (SchedulingStatus.AlreadyApplied, SecurityDecision.FinancialReplay) })
        {
            var result = PostgreSqlOrchestrationPersistence.DeniedTransition(command, new(status, SchedulingReason.Replay),
                SchedulingSnapshot.Empty, now);
            if (result is not { Kind: "security-decision", Job: null, Workspace: null, SourceId: null } ||
                result.State != (int)expected || result.ToString().Contains(evidence.EvidenceReference))
                throw new InvalidOperationException("Unexpected security event classification or disclosure.");
        }
        if (PostgreSqlOrchestrationPersistence.DeniedTransition(command, new(SchedulingStatus.Applied),
            SchedulingSnapshot.Empty, now) is not null) throw new InvalidOperationException("Spurious denial.");
        return Task.CompletedTask;
    }
}
