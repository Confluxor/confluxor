namespace Orchestrix.Worker.Management;

/// <summary>Selects one immutable backend version from the same approved epoch as the running Worker.</summary>
internal static class EpochArtifactMount
{
    internal static string? Identity(CredentialEpochFence? epoch) =>
        Resolve(epoch, "oidc", "IDENTITY_FILE", "IDENTITY_VERSIONS", "identity.json");

    internal static string? DatabaseTrust(CredentialEpochFence? epoch) =>
        Resolve(epoch, "postgres-trust", "DB_CA_FILE", "DB_CA_VERSIONS", "roots.pem");

    internal static HybridIngress OpenIngress(int port,string state,CredentialEpochFence? epoch)
    {
        var root = Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INGRESS_ROOT_PEM");
        var peer = Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INGRESS_CLIENT_SHA256");
        var versions = Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INGRESS_VERSIONS");
        if (versions != null)
        {
            if (root != null || peer != null) throw new InvalidOperationException("Select one ingress trust source.");
            var directory = DirectoryFor(epoch,"ingress-trust",versions);
            using var manifest = epoch!.OpenApprovedPublicArtifact("ingress-trust",Path.Combine(directory,"trust.txt"),256);
            using var reader = new StreamReader(manifest,System.Text.Encoding.ASCII,false);
            var fields = reader.ReadToEnd().Split('\n');
            if (fields is not ["orchestrix-ingress-trust-v1", {Length:64}, {Length:64}, ""] ||
                !fields[1].All(char.IsAsciiHexDigitLower) || !fields[2].All(char.IsAsciiHexDigitLower))
                throw new InvalidOperationException("A versioned ingress requires canonical root and peer pins.");
            root = Path.Combine(directory,"root.pem");
            peer = fields[2];
        }
        if (root == null || peer == null) throw new InvalidOperationException("Ingress trust requires both the root and the peer.");
        // HybridIngress recomputes the approved descriptor from the actual chain root and peer pin.
        return new HybridIngress(port,state,root,peer,epoch);
    }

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
