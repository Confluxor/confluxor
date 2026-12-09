using Orchestrix.Core.Scheduling;

namespace Orchestrix.Core.Workflows;

/// <summary>Discloses the recorded external receipt without authorizing any external operation.</summary>
public interface IPublishedDraftReceiptReader
{
    Task<WorkspaceProjection.PublishedReceipt?> ReadPublishedReceiptAsync(Guid workspace, Guid task, Guid reviewer,
        Guid run, string digest, CancellationToken token);
}

public static class PublishedDraftReceipt
{
    public static WorkspaceProjection.PublishedReceipt? Bind(Guid workspace, Guid task, Guid reviewer, Guid run,
        string digest, StepInputAuthority authority, DateTimeOffset expires, ClarificationEvent? checkpoint,
        WorkspaceMembership? member, DraftSchedulingHistory history)
    {
        if (checkpoint is not { Kind: ClarificationEventKind.Dispatched } || checkpoint.JobId != run ||
            member is not { Status: MembershipStatus.Active } || member.Workspace != workspace || member.Principal != reviewer ||
            member.Revision != checkpoint.Inputs.MembershipRevision || authority.Requester != reviewer ||
            authority.Scope.Workspace != workspace.ToString("D") || authority.Scope.Task != task.ToString("D"))
            return null;
        var registered = checkpoint.Inputs.Authority;
        if (registered.Scope != authority.Scope || registered.Requester != reviewer || registered.Owner != authority.Owner ||
            registered.Delegates.IsDefault || authority.Delegates.IsDefault || !registered.Delegates.SequenceEqual(authority.Delegates))
            return null;

        if (history.Intents is not [var intent] || intent.Digest != digest || intent.Manifest.Seal() != digest ||
            intent.Manifest.Workspace != workspace || intent.Manifest.Task != task || intent.Manifest.Run != run ||
            intent.Manifest.Reviewer != reviewer || history.Events.Length != 2 ||
            !history.Events.Any(row => row.Digest == digest && row.Receipt is null) ||
            history.Events.SingleOrDefault(row => row.Digest == digest && row.Receipt is not null)?.Receipt is not { } receipt)
            return null;
        return new(workspace, task, reviewer, run, digest, receipt, expires);
    }
}
