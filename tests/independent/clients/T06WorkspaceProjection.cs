using Orchestrix.Core.Scheduling;

internal static class T06WorkspaceProjection
{
    // The fixture stores hold their scheduler lock from this check through the response write.
    internal static SchedulingStatus Validate(SchedulingTransaction transaction, Guid actor, WorkspaceProjection projection,
        long schedulerVersion) => projection switch
    {
        WorkspaceProjection.SchedulerResource resource => ValidateResource(transaction, actor, resource, schedulerVersion),
        WorkspaceProjection.Finance finance => ValidateFinance(transaction, actor, finance, schedulerVersion),
        _ => SchedulingStatus.Denied
    };

    private static SchedulingStatus ValidateResource(SchedulingTransaction transaction, Guid actor,
        WorkspaceProjection.SchedulerResource resource, long schedulerVersion)
    {
        var (workspace, admin) = resource switch
        {
            WorkspaceProjection.SchedulerResource.BacklogPage page => (page.Workspace, false),
            WorkspaceProjection.SchedulerResource.Runs runs => (runs.Workspace, false),
            WorkspaceProjection.SchedulerResource.Questions questions => (questions.Workspace, false),
            WorkspaceProjection.SchedulerResource.Sources sources => (sources.Workspace, true),
            WorkspaceProjection.SchedulerResource.Mappings mappings => (mappings.Key.Workspace, true),
            _ => (Guid.Empty, false)
        };
        if (workspace == Guid.Empty || !resource.WithinValidity(DateTimeOffset.UtcNow, TimeSpan.Zero) ||
            transaction.FindMembership(workspace, actor) is not { Status: MembershipStatus.Active } member ||
            admin && member.Role != WorkspaceRole.Administrator)
            return SchedulingStatus.Denied;

        return resource.SchedulerVersion == schedulerVersion ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
    }

    private static SchedulingStatus ValidateFinance(SchedulingTransaction transaction, Guid actor,
        WorkspaceProjection.Finance finance, long schedulerVersion)
    {
        if (transaction.FindMembership(finance.Workspace, actor) is not { Status: MembershipStatus.Active } member)
            return SchedulingStatus.Denied;

        switch (finance)
        {
            case WorkspaceProjection.Finance.Balance balance:
                if ((balance.Named ? member.Role != WorkspaceRole.Administrator : balance.Principal != actor) ||
                    transaction.FindMembership(finance.Workspace, balance.Principal) is null)
                    return SchedulingStatus.Denied;
                break;
            case WorkspaceProjection.Finance.CreditReceipt credit:
                if (member.Role != WorkspaceRole.Administrator || credit.Entry.Actor != actor ||
                    !transaction.IsActiveMember(finance.Workspace, credit.Entry.Member) ||
                    credit.PreviousVersion < 0 || credit.PreviousVersion >= credit.Version ||
                    !credit.Replayed && credit.PreviousVersion != credit.Version - 1)
                    return SchedulingStatus.Denied;
                var ledger = transaction.Snapshot.MemberCreditEvents.Where(
                    entry => entry.Workspace == finance.Workspace && entry.Member == credit.Entry.Member).ToArray();
                if (ledger.LongLength != credit.Version || ledger[credit.PreviousVersion] != credit.Entry)
                    return SchedulingStatus.Conflict;
                break;
            default:
                return SchedulingStatus.Denied;
        }

        return finance.SchedulerVersion == schedulerVersion ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
    }
}
