namespace Orchestrix.Worker.Management;

public sealed partial class ManagementIdentity
{
    private static FileStream OpenDeploymentIdentityFile(string path) => OperatingSystem.IsWindows()
        ? WindowsManagementStorage.OpenPrivateFile(path) : PosixPrivateStorage.OpenDeploymentFile(path);

    internal static ManagementIdentity LoadDeployed(string profile, string? recoveryRevocations)
    {
        using var input = OpenDeploymentIdentityFile(profile);
        return Load(input, recoveryRevocations, OpenDeploymentIdentityFile);
    }

    internal static ManagementIdentity LoadEpoch(string profile, CredentialEpochFence epoch, string? recoveryRevocations)
    {
        using var approved = epoch.OpenApprovedPublicArtifact("oidc", profile, 256 * 1024);
        var identity = Load(approved, recoveryRevocations, OpenDeploymentIdentityFile);
        identity.credentialEpochCurrent = epoch.Current;
        return identity;
    }
}
