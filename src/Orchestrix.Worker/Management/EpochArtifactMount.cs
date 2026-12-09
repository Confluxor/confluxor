namespace Orchestrix.Worker.Management;

/// <summary>Selects one immutable backend version from the same approved epoch as the running Worker.</summary>
internal static class EpochArtifactMount
{
    internal static string? Identity(CredentialEpochFence? epoch) =>
        Resolve(epoch, "oidc", "IDENTITY_FILE", "IDENTITY_VERSIONS", "identity.json");

    internal static string? DatabaseTrust(CredentialEpochFence? epoch) =>
        Resolve(epoch, "postgres-trust", "DB_CA_FILE", "DB_CA_VERSIONS", "roots.pem");

    private static string? Resolve(CredentialEpochFence? epoch, string backend, string fileOption, string versionsOption, string leaf)
    {
        var file = Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_" + fileOption);
        var versions = Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_" + versionsOption);
        if (versions == null) return file;
        if (file != null) throw new InvalidOperationException("Select one backend credential source.");
        return Path.Combine(DirectoryFor(epoch,backend,versions),leaf);
    }

    internal static string DirectoryFor(CredentialEpochFence? epoch, string backend, string root)
    {
        if (epoch == null || !Path.IsPathFullyQualified(root) ||
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) != root)
            throw new InvalidOperationException("A canonical version directory and active credential epoch are required.");
        return Path.Combine(root, epoch.ArtifactPin(backend));
    }
}
