namespace Orchestrix.Core.Scheduling;

/// <summary>The private projection assembled for one authenticated recipient. The persistence
/// boundary compares it with current authority again when handing bytes to the HTTP server.</summary>
public abstract record WorkspaceProjection
{
    private WorkspaceProjection() { }
    public sealed record Directory(Guid After, int MaximumRows, WorkspaceDirectoryDisclosure Page) : WorkspaceProjection;
    public sealed record Settings(WorkspaceSettingsView View) : WorkspaceProjection;
    public sealed record BootstrapStatus(PersonalWorkspaceStatus Status, Guid AuthorityReceipt) : WorkspaceProjection;
    public sealed record BootstrapClaim(PersonalWorkspaceClaim Claim, Guid AuthorityReceipt) : WorkspaceProjection;
}

public interface IWorkspaceResponseDelivery
{
    Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> currentIdentity, Func<CancellationToken,Task> beginWrite, CancellationToken token);
}
