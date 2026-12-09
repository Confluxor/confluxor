namespace Orchestrix.Core.Scheduling;

public sealed record WorkspaceProviderDelegation(Guid Deployment, Guid Workspace, Guid Principal, Guid Actor, long Revision,
    Guid Operation, Guid Activation, long IssuerMembershipRevision, long RecipientMembershipRevision, bool Active, DateTimeOffset? ExpiresAt);

public sealed record WorkspaceProviderDelegationRequest(Guid Operation, long ExpectedRevision, string ExpectedGrantRevision,
    bool Active, DateTimeOffset? ExpiresAt)
{
    public bool Valid => Operation != Guid.Empty && ExpectedRevision is >= 0 and < long.MaxValue &&
        WorkspaceNamePolicy.IsDigest(ExpectedGrantRevision) &&
        (ExpiresAt is null || Active && ExpiresAt.Value.Offset == TimeSpan.Zero && ExpiresAt.Value.Ticks % 10 == 0);
}

public sealed record WorkspaceProviderDelegationOutcome(int Status, WorkspaceProviderDelegation? Grant = null);
public sealed record DelegatedProviderPolicy(WorkspaceProviderDelegation Grant, WorkspaceProviderPolicy? Policy);

public interface IWorkspaceProviderDelegations
{
    Task<WorkspaceProviderDelegationOutcome> ReadProviderDelegationAsync(Guid workspace, Guid actor, Guid principal,
        Func<bool> current, CancellationToken token);
    Task<WorkspaceProviderDelegationOutcome> ChangeProviderDelegationAsync(Guid deployment, Guid workspace, Guid actor, Guid principal,
        Guid activation, string activeGrantRevision, DateTimeOffset? outerExpiry, WorkspaceProviderDelegationRequest command,
        Func<bool> current, CancellationToken token);
    Task<DelegatedProviderPolicy?> ReadDelegatedProviderPolicyAsync(Guid workspace, Guid principal,
        Func<WorkspaceProviderDelegation, bool> current, CancellationToken token);
}
