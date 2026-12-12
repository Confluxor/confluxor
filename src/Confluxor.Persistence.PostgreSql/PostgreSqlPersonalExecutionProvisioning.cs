using Confluxor.Core.Scheduling;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence
{
    public async Task<SchedulingStatus> ProvisionPersonalExecutionAsync(PersonalExecutionProvisioning plan,
        Func<bool> currentApproval, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(currentApproval);
        if (!plan.Valid || !currentApproval()) return SchedulingStatus.Denied;
        try
        {
            return await TransactAsync(tx =>
            {
                var result = plan.Apply(tx);
                return result is SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied
                    ? result : throw new PersonalExecutionProvisioningRefused(result);
            }, dependencies: null, token,
                mayApply: Current,
                deny: () => SchedulingStatus.Denied,
                checkBeforeCommit: async (database, _, cancellation) =>
                {
                    if (!await Current(database, cancellation))
                        throw new PersonalExecutionProvisioningRefused(SchedulingStatus.Denied);
                });
        }
        catch (PersonalExecutionProvisioningRefused refusal)
        {
            return refusal.Status;
        }

        async Task<bool> Current(Session database, CancellationToken cancellation) =>
            currentApproval() && (await ReadPersonalFactsAsync(database, plan.Owner, cancellation)).Prior is { } workspace &&
            workspace.Owner == plan.Owner && workspace.Workspace == plan.Workspace && currentApproval();
    }

    private sealed class PersonalExecutionProvisioningRefused(SchedulingStatus status) : Exception
    {
        internal SchedulingStatus Status { get; } = status;
    }
}
