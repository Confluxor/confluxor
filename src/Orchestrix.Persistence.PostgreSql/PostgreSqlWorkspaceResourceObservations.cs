using System.Data;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IWorkspaceResourceObservations, IWorkspaceBacklogChanges
{
    public Task<WorkspaceResourceObservation<T>> ObserveWorkspaceResourceAsync<T>(
        Func<SchedulingTransaction, WorkspaceResourceValue<T>?> project, CancellationToken token) =>
        UseAsync(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var db = new Session(connection, transaction);
            await db.ExecuteAsync("SET TRANSACTION READ ONLY", ct);
            await CheckSchedulingFormatAsync(db, false, ct);
            var version = await SchedulingRevisionAsync(db, ct);
            var snapshot = await LoadSchedulingAsync(db, ct);
            // The projection and its revision come from one MVCC snapshot. The database clock
            // controls work-source expiry on both sides of the delivery boundary.
            var observed = project(new SchedulingTransaction(snapshot, await DirectoryClockAsync(db, ct)));
            return new WorkspaceResourceObservation<T>(version, observed);
        }, token);

    private static async Task<SchedulingStatus> ValidateSchedulerResourceAsync(Session db, Guid actor,
        WorkspaceProjection.SchedulerResource resource, CancellationToken ct)
    {
        // The calling transaction already holds the scheduler writer lock. Every change to
        // these projections, including membership and source mappings, advances this revision.
        var workspace = resource switch
        {
            WorkspaceProjection.SchedulerResource.Clarification question when question.RequireMembership =>
                Guid.TryParse(question.Scope.Workspace, out var id) ? id : Guid.Empty,
            WorkspaceProjection.SchedulerResource.BacklogPage page => page.Workspace,
            WorkspaceProjection.SchedulerResource.BacklogTask task => task.Workspace,
            WorkspaceProjection.SchedulerResource.Runs runs => runs.Workspace,
            WorkspaceProjection.SchedulerResource.Questions questions => questions.Workspace,
            WorkspaceProjection.SchedulerResource.Sources sources => sources.Workspace,
            WorkspaceProjection.SchedulerResource.Mappings mappings => mappings.Key.Workspace,
            WorkspaceProjection.SchedulerResource.Source source => source.Key.Workspace,
            _ => (Guid?)null
        };
        if (workspace is { } bound &&
            (bound == Guid.Empty || await CurrentMembershipAsync(db, bound, actor, ct) is not { Status: MembershipStatus.Active } member ||
                resource is (WorkspaceProjection.SchedulerResource.Source or WorkspaceProjection.SchedulerResource.Sources or
                    WorkspaceProjection.SchedulerResource.Mappings) && member.Role != WorkspaceRole.Administrator))
            return SchedulingStatus.Denied;

        return await SchedulingRevisionAsync(db, ct) == resource.SchedulerVersion
            ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
    }

    public async Task<SchedulingStatus> ApplyBacklogChangeAsync(Func<SchedulingTransaction, SchedulingStatus> change,
        Func<bool> currentAuthority, CancellationToken token)
    {
        try
        {
            return await TransactAsync(tx => currentAuthority() ? change(tx) : SchedulingStatus.Denied, null, token,
                beforeCommit: status =>
                {
                    if (status is SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied && !currentAuthority())
                        throw new BacklogAuthorityWithdrawn();
                });
        }
        catch (BacklogAuthorityWithdrawn)
        {
            // The caller records the refused attempt. Any pending mutation and transition audit rolled back.
            return SchedulingStatus.Denied;
        }
    }

    private sealed class BacklogAuthorityWithdrawn : Exception;
}
