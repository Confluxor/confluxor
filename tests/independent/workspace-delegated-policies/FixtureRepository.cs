using System.Collections.Immutable;
using Orchestrix.Core.Scheduling;

sealed class Repository(Guid workspace, Guid admin, Guid recipient, WorkspaceGovernanceBinding binding)
    : IWorkspaceProviderPolicies, IWorkspaceGovernanceDelegations, IWorkspaceResponseDelivery
{
    private WorkspaceProviderPolicy? policy;
    private WorkspaceGovernanceGrant? active;
    private WorkspaceGovernanceChange? original;
    internal int RoutingChanges { get; private set; }
    internal bool Live { get; set; } = true;
    internal bool WithdrawDuringHandoff { get; set; }

    public Task<WorkspaceProviderPolicyResult> ReadWorkspaceProviderPolicyAsync(Guid scope, Guid actor,
        Func<bool> current, CancellationToken token) =>
        Task.FromResult<WorkspaceProviderPolicyResult>(scope == workspace && actor == admin && current() ? new(200, policy) : new(404));

    public Task<WorkspaceProviderPolicyResult> SetWorkspaceProviderPolicyAsync(Guid scope, Guid actor, Guid deployment,
        string grantRevision, string installationRevision, ImmutableArray<string> installed, WorkspaceProviderChange change,
        Func<bool> current, CancellationToken token)
    {
        if (scope != workspace || actor != admin || !current()) return Task.FromResult(new WorkspaceProviderPolicyResult(404));
        if (policy?.Operation == change.Operation)
            return Task.FromResult(new WorkspaceProviderPolicyResult(200, policy));
        if ((policy?.Revision ?? 0) != change.ExpectedRevision || change.ExpectedInstallationRevision != installationRevision)
            return Task.FromResult(new WorkspaceProviderPolicyResult(409));
        if (change.RoutingLimit?.ModelRevisionRefs.Any(reference => !change.InstallationModels.Any(model => model.Reference == reference)) == true)
            return Task.FromResult(new WorkspaceProviderPolicyResult(422));
        RoutingChanges++;
        policy = new(scope, change.ExpectedRevision + 1, change.Operation, change.AllowedProviderRefs, installationRevision)
        { RoutingLimit = change.RoutingLimit };
        return Task.FromResult(new WorkspaceProviderPolicyResult(200, policy));
    }

    private bool Allowed(Guid scope, Guid actor, Guid principal, Guid rule) =>
        scope == workspace && actor == admin && principal == recipient && rule == binding.Rule;

    public Task<WorkspaceGovernanceAdministration?> ReadGovernanceDelegationAsync(Guid scope, Guid actor, Guid principal, Guid rule,
        Func<bool> current, CancellationToken token) =>
        Task.FromResult<WorkspaceGovernanceAdministration?>(Allowed(scope, actor, principal, rule) && current() ? new(binding, active) : null);

    public Task<WorkspaceGovernanceChangeResult> ChangeGovernanceDelegationAsync(Guid deployment, Guid scope, Guid actor, Guid principal,
        Guid rule, Guid activation, string activationRevision, DateTimeOffset? outerExpiry, WorkspaceGovernanceChange change,
        Func<bool> current, CancellationToken token)
    {
        if (!Allowed(scope, actor, principal, rule) || !current()) return Task.FromResult(new WorkspaceGovernanceChangeResult(404));
        var command = change.Authority;
        if (command.ExpectedGrantRevision != activationRevision || change.PolicyVersion != binding.PolicyVersion ||
            change.PolicyDigest != binding.PolicyDigest) return Task.FromResult(new WorkspaceGovernanceChangeResult(409));
        if (active?.Authority.Operation == command.Operation)
            return Task.FromResult(change == original ? new WorkspaceGovernanceChangeResult(200, active) : new(409));
        if ((active?.Authority.Revision ?? 0) != command.ExpectedRevision) return Task.FromResult(new WorkspaceGovernanceChangeResult(409));
        original = change;
        active = new(new(deployment, scope, principal, actor, command.ExpectedRevision + 1, command.Operation,
            activation, 1, 2, command.Active, command.ExpiresAt), binding);
        return Task.FromResult(new WorkspaceGovernanceChangeResult(201, active));
    }

    public Task<WorkspaceGovernanceEvidence?> ReadGovernanceEvidenceAsync(Guid scope, Guid principal, Guid rule, int version,
        Func<WorkspaceGovernanceGrant, bool> current, CancellationToken token) =>
        Task.FromResult<WorkspaceGovernanceEvidence?>(scope == workspace && principal == recipient && rule == binding.Rule &&
            version == binding.PolicyVersion && active is { Authority.Active: true } grant && current(grant)
            ? new(grant, [new(1, "Opened", 2, DateTimeOffset.UtcNow)]) : null);

    public async Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> currentIdentity, Func<CancellationToken, Task> beginWrite, CancellationToken token)
    {
        if (projection is WorkspaceProjection.DelegatedGovernanceRead && WithdrawDuringHandoff) Live = false;
        if (!currentIdentity()) return SchedulingStatus.Denied;
        await beginWrite(token);
        return SchedulingStatus.Applied;
    }
}

sealed class SnapshotStore(SchedulingTransaction transaction) : IAtomicSchedulingStorage
{
    internal SchedulingTransaction Transaction => transaction;
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(transaction.Snapshot);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default) =>
        Task.FromResult(transition(transaction));
}
