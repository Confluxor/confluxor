using System.Collections.Immutable;

namespace Orchestrix.Core.Scheduling;

public sealed record WorkspaceGovernanceBinding(Guid Rule, int PolicyVersion, string PolicyDigest, DateTimeOffset? BaselineUntil)
{
    public bool Current(DateTimeOffset now) => BaselineUntil is null || BaselineUntil > now;
}

public sealed record WorkspaceGovernanceGrant(WorkspaceProviderDelegation Authority, WorkspaceGovernanceBinding Binding);
public sealed record WorkspaceGovernanceEntry(long Revision, string Transition, int Severity, DateTimeOffset RecordedAtUtc);
public sealed record WorkspaceGovernanceEvidence(WorkspaceGovernanceGrant Grant, ImmutableArray<WorkspaceGovernanceEntry> Entries);
public sealed record WorkspaceGovernanceAdministration(WorkspaceGovernanceBinding Binding, WorkspaceGovernanceGrant? Grant);
public sealed record WorkspaceGovernanceChange(WorkspaceProviderDelegationRequest Authority, int PolicyVersion, string PolicyDigest);
public sealed record WorkspaceGovernanceChangeResult(int Status, WorkspaceGovernanceGrant? Grant = null);

public interface IWorkspaceGovernanceDelegations
{
    Task<WorkspaceGovernanceAdministration?> ReadGovernanceDelegationAsync(Guid workspace, Guid actor, Guid principal, Guid rule,
        Func<bool> current, CancellationToken token);
    Task<WorkspaceGovernanceChangeResult> ChangeGovernanceDelegationAsync(Guid deployment, Guid workspace, Guid actor, Guid principal,
        Guid rule, Guid activation, string activationRevision, DateTimeOffset? outerExpiry, WorkspaceGovernanceChange change,
        Func<bool> current, CancellationToken token);
    Task<WorkspaceGovernanceEvidence?> ReadGovernanceEvidenceAsync(Guid workspace, Guid principal, Guid rule, int policyVersion,
        Func<WorkspaceGovernanceGrant, bool> current, CancellationToken token);
}
