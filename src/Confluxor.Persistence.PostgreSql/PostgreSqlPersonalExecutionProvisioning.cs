using Confluxor.Core.Scheduling;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence
{
    public Task<SchedulingStatus> ProvisionPersonalExecutionAsync(PersonalExecutionProvisioning plan,
        Func<bool> currentApproval, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(currentApproval);
        if (!plan.Valid) return Task.FromResult(SchedulingStatus.Denied);
        return ProvisionExecutionAsync(plan.Apply, currentApproval, Current, token);

        async Task<bool> Current(Session database, CancellationToken cancellation) =>
            (await ReadPersonalFactsAsync(database, plan.Owner, cancellation)).Prior is { } workspace &&
            workspace.Owner == plan.Owner && workspace.Workspace == plan.Workspace;
    }

    public Task<SchedulingStatus> ProvisionManagedExecutionAsync(ManagedExecutionCapacity plan,
        Func<bool> currentApproval, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(currentApproval);
        return plan.Valid
            ? ProvisionExecutionAsync(plan.Apply, currentApproval, null, token)
            : Task.FromResult(SchedulingStatus.Denied);
    }

    private async Task<SchedulingStatus> ProvisionExecutionAsync(Func<SchedulingTransaction, SchedulingStatus> apply,
        Func<bool> currentApproval, Func<Session, CancellationToken, Task<bool>>? currentWorkspace, CancellationToken token)
    {
        if (!currentApproval()) return SchedulingStatus.Denied;
        try
        {
            return await TransactAsync(tx =>
            {
                var result = apply(tx);
                return result is SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied
                    ? result : throw new ExecutionProvisioningRefused(result);
            }, dependencies: null, token,
                mayApply: Current,
                deny: () => SchedulingStatus.Denied,
                checkBeforeCommit: async (database, _, cancellation) =>
                {
                    if (!await Current(database, cancellation))
                        throw new ExecutionProvisioningRefused(SchedulingStatus.Denied);
                });
        }
        catch (ExecutionProvisioningRefused refusal)
        {
            return refusal.Status;
        }

        async Task<bool> Current(Session database, CancellationToken cancellation) =>
            currentApproval() && (currentWorkspace is null || await currentWorkspace(database, cancellation)) &&
            currentApproval();
    }

    private sealed class ExecutionProvisioningRefused(SchedulingStatus status) : Exception
    {
        internal SchedulingStatus Status { get; } = status;
    }
}
