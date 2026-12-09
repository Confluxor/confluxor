namespace Orchestrix.Worker.Management;

public sealed partial class ManagementIdentity
{
    internal static ManagementIdentity LoadEpoch(string profile, CredentialEpochFence epoch, string? recoveryRevocations)
    {
        using var approved = epoch.OpenApprovedPublicArtifact("oidc", profile, 256 * 1024);
        var identity = Load(approved, recoveryRevocations);
        identity.credentialEpochCurrent = epoch.Current;
        return identity;
    }
}
