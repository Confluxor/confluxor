namespace Orchestrix.Core.Scheduling;

public sealed record TeamWorkspaceCommand(Guid Operation, long ExpectedRevision, string ExpectedGrantRevision, string DisplayName)
{
    public bool Valid => Operation != Guid.Empty && ExpectedRevision >= 0 &&
        WorkspaceNamePolicy.IsDigest(ExpectedGrantRevision) && PersonalWorkspaceCommand.ValidName(DisplayName);
}

public sealed record TeamWorkspaceReceipt(Guid Operation, Guid Workspace, long Revision);
public sealed record TeamWorkspaceOutcome(int Status, TeamWorkspaceReceipt? Receipt = null);

public interface ITeamWorkspaceCreation
{
    Task<TeamWorkspaceOutcome> CreateTeamWorkspaceAsync(Guid deployment, Guid actor, string grantRevision, TeamWorkspaceCommand command,
        Func<bool> currentAuthority, CancellationToken token);
}
