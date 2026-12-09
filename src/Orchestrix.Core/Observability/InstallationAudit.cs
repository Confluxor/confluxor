namespace Orchestrix.Core.Observability;

/// <summary>Recent retained decisions expressly attributed to the installation. Workspace events have a distinct scope.</summary>
public sealed record InstallationAuditEvent(Guid Request, GovernanceRule Rule, GovernanceOutcome Outcome,
    DateTimeOffset ObservedAtUtc, string? PolicyDigest, string? ArtifactDigest);

public interface IInstallationAuditReader
{
    Task<IReadOnlyList<InstallationAuditEvent>> ReadInstallationAuditAsync(Guid deployment, int maximumRows, CancellationToken token);
}
