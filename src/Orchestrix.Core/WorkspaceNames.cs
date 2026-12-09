namespace Orchestrix.Core.Scheduling;

public sealed record WorkspaceNameEnrollment(Guid Workspace, string Ownership, string? DisplayName);
public sealed record WorkspaceNameCommand(Guid Operation, long ExpectedRevision, string ExpectedPolicy, string DisplayName);
public sealed record WorkspaceNameReceipt(Guid Operation, Guid Workspace, long Revision);
public sealed record WorkspaceNameOutcome(int Status, WorkspaceNameReceipt? Receipt = null);

public sealed record RecordedWorkspaceName(Guid Actor, long Revision, string DisplayName, string Policy);

public static class WorkspaceNames
{
    public static WorkspaceNameOutcome Admit(WorkspaceSettingsView current, Guid actor, WorkspaceNameCommand command,
        RecordedWorkspaceName? prior)
    {
        if (current.Ownership != "managed" || current.PolicyRevision != command.ExpectedPolicy)
            return new(409);
        if (prior != null)
            return prior.Actor == actor && prior.Revision == command.ExpectedRevision + 1 &&
                prior.DisplayName == command.DisplayName && prior.Policy == command.ExpectedPolicy
                ? new(200, new(command.Operation, current.Workspace, prior.Revision)) : new(409);
        return current.Revision == command.ExpectedRevision
            ? new(201, new(command.Operation, current.Workspace, current.Revision + 1)) : new(409);
    }
}

public interface IWorkspaceNameAdministration
{
    bool CurrentNameAuthority();
    Task<WorkspaceNameOutcome> RenameWorkspaceAsync(Guid workspace, Guid actor, WorkspaceNameCommand command,
        Func<bool> currentIdentity, CancellationToken token);
}

public sealed class WorkspaceNamePolicy
{
    private readonly IReadOnlyDictionary<Guid, WorkspaceNameEnrollment> entries;
    public Guid Deployment { get; }
    public string Digest { get; }
    private bool PersonalManaged { get; }
    public Func<bool> Current { get; }
    public Func<IDisposable?> Hold { get; }

    public static bool IsDigest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);

    public WorkspaceNamePolicy(Guid deployment, string digest, bool personalManaged, IEnumerable<WorkspaceNameEnrollment> workspaces, Func<bool> current, Func<IDisposable?> hold)
    {
        if (deployment == Guid.Empty || !WorkspaceNamePolicy.IsDigest(digest))
            throw new InvalidDataException("Workspace name policy requires deployment and approved digest.");
        var selected = workspaces.Take(2049).ToArray();
        if (selected.Length > 2048 || selected.Any(e => e == null || e.Workspace == Guid.Empty || e.Ownership is not ("managed" or "declarative") ||
            e.DisplayName != null && !PersonalWorkspaceCommand.ValidName(e.DisplayName)) || selected.DistinctBy(e => e.Workspace).Count() != selected.Length)
            throw new InvalidDataException("Invalid workspace name ownership.");
        entries = selected.ToDictionary(e => e.Workspace);
        (Deployment, Digest, PersonalManaged, Current, Hold) = (deployment, digest, personalManaged, current, hold);
    }

    public WorkspaceNameEnrollment? Find(Guid workspace, bool personal) => entries.GetValueOrDefault(workspace) ??
        (personal && PersonalManaged ? new(workspace, "managed", null) : null);
}
