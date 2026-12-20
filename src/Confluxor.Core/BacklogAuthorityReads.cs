using System.Collections.Immutable;
using Confluxor.Core.Workflows;

namespace Confluxor.Core.Scheduling;

public interface IBacklogAuthorityReader
{
    Task<StepInputAuthority?> ReadBacklogAuthorityAsync(Guid workspace, Guid task, Guid requester, CancellationToken token);
}

public sealed partial class SchedulingTransaction
{
    public static StepInputAuthority? ResolveBacklogAuthority(Guid workspace, Guid taskId, Guid requester,
        WorkSourceState source, ImmutableArray<WorkspaceMembership> members, DateTimeOffset now,
        EngineeringRunIntent? intent = null) => ResolveBacklogAuthority(workspace, taskId, requester, source, members, now,
            intent, committedDispatch: false);

    public static StepInputAuthority? ResolveAdmittedBuildSourceAuthority(EngineeringRunIntent intent,
        WorkSourceState source, ImmutableArray<WorkspaceMembership> members, DateTimeOffset now) =>
        intent is { Imported: true, Policy.BuildPolicy: not null, TaskContentRevision: not null }
            ? ResolveBacklogAuthority(intent.Workspace, intent.Task, intent.Principal, source, members, now, intent,
                committedDispatch: true)
            : null;

    // A diagnostic never grants dispatch authority. Only current owners or delegates
    // of visible source content can distinguish staleness from a changed revision.
    public static BuildReasonCode? DiagnoseImportedBuildSource(Guid workspace, Guid task, Guid requester,
        WorkSourceState source, ImmutableArray<WorkspaceMembership> members, DateTimeOffset now,
        string expectedRevision, string? pinnedContent)
    {
        if (ResolveBacklogAuthority(workspace, task, requester, source, members, now,
                intent: null, committedDispatch: true) is not { } authority) return null;
        var currentContent = source.Tasks[0].Issue.ContentRevision;
        var matches = pinnedContent is not null ? pinnedContent == currentContent :
            expectedRevision == authority.Scope.Revision || expectedRevision == currentContent;
        if (!matches) return BuildReasonCode.SourceChanged;
        var checkpoint = source.Checkpoint;
        return checkpoint.Cursor is not null || checkpoint.FreshUntil is not { } until || until <= now
            ? BuildReasonCode.AuthorityRenewalPending : null;
    }

    private static StepInputAuthority? ResolveBacklogAuthority(Guid workspace, Guid taskId, Guid requester,
        WorkSourceState source, ImmutableArray<WorkspaceMembership> members, DateTimeOffset now,
        EngineeringRunIntent? intent, bool committedDispatch)
    {
        if (source.Registration.Key.Workspace != workspace || source.Tasks is not [var task] ||
            task.Id != taskId || task.Source != source.Registration.Key) return null;
        var item = Project(source, task, now, id => source.Enabled && source.Registration.Readers.Contains(id) &&
            members.Any(m => m.Workspace == workspace && m.Principal == id && m.Status == MembershipStatus.Active),
            requireFresh: !committedDispatch);
        return ResolveProjectedBacklogAuthority(workspace, taskId, requester, item, intent);
    }

    private static StepInputAuthority? ResolveProjectedBacklogAuthority(Guid workspace, Guid taskId, Guid requester,
        BacklogItem? item, EngineeringRunIntent? intent)
    {
        if (intent is { Imported: true, Policy.BuildPolicy: not null, TaskContentRevision: { } content })
            return item is not null && intent.Workspace == workspace && intent.Task == taskId && intent.Principal == requester &&
                intent.Policy.WorkSource == item.Source &&
                item.Issue?.ContentRevision == content && OwnerAuthority(workspace, taskId, requester, item) is { } current
                    ? current with { Scope = current.Scope with { Revision = intent.TaskRevision } } : null;
        return intent?.AcceptedProjection is { } projection
            ? intent.Principal == requester && item is not null && projection.Matches(intent, item) ? intent.DirectAuthority() : null
            : OwnerAuthority(workspace, taskId, requester, item);
    }

    private static StepInputAuthority? OwnerAuthority(Guid workspace, Guid taskId, Guid requester, BacklogItem? item)
    {
        if (item is not { Owner: { } owner } || (requester != owner && requester != item.Delegate)) return null;
        return new(new(workspace.ToString("D"), taskId.ToString("D"), item.Revision), requester, owner,
            item.Delegate is { } delegated ? [delegated] : []);
    }
}

public sealed partial class DurableScheduling
{
    internal Task<StepInputAuthority?> ReadBacklogAuthorityAsync(Guid workspace, Guid task, Guid requester, CancellationToken token) =>
        storage is IBacklogAuthorityReader reader ? reader.ReadBacklogAuthorityAsync(workspace, task, requester, token) :
            storage.TransactAsync(tx => tx.ResolveBacklogAuthority(workspace, task, requester), token);
}
