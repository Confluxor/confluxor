using System.Security.Cryptography;
using Orchestrix.Worker.Management;
using Orchestrix.Worker.Workflows;

if (OperatingSystem.IsWindows())
    throw new PlatformNotSupportedException("Run this fixture with a POSIX temporary directory.");

var temporary = Directory.CreateTempSubdirectory("orchestrix-credential-check-");
try
{
    var epochPath = Path.Combine(temporary.FullName, "epoch.json");
    var identity = "synthetic public identity configuration"u8.ToArray();
    var leaf = "synthetic certificate bytes"u8.ToArray();
    var oidcPin = Convert.ToHexStringLower(SHA256.HashData(identity));
    var tlsPin = Convert.ToHexStringLower(SHA256.HashData(leaf));
    File.WriteAllText(epochPath, $$$"""
        {"version":1,"phase":"active","generation":1,"artifacts":{"oidc":"{{{oidcPin}}}","management-tls":"{{{tlsPin}}}"}}
        """);
    var epoch = new CredentialEpochFence(epochPath, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(epochPath))));
    var path = Path.Combine(temporary.FullName, "identity.json");
    File.WriteAllBytes(path, identity);
    using var approved = epoch.OpenApprovedPublicArtifact("oidc", path, 1024);
    File.WriteAllBytes(path, leaf);
    using var captured = new MemoryStream();
    approved.CopyTo(captured);
    Require(captured.ToArray().SequenceEqual(identity), "only the identity bytes checked against the epoch reach the loader");
    Refuse(() => epoch.OpenApprovedPublicArtifact("oidc", path, 1024).Dispose(), "changed identity config");
    epoch.RequireArtifact("management-tls", leaf);
    Refuse(() => epoch.RequireArtifact("management-tls", identity), "wrong listener leaf");
    var previous = File.ReadAllBytes(epochPath);
    File.WriteAllText(epochPath, """{"version":1,"phase":"fenced","generation":2}""");
    Refuse(() => epoch.RequireArtifact("management-tls", leaf), "withdrawn epoch");
    File.WriteAllBytes(epochPath, previous);
    Require(!epoch.Current(), "old process stays fenced after exact artifact replay");

    var target = new LocalGitReviewTarget(Guid.NewGuid(), "repo", "42", "synthetic/repo", "main", temporary.FullName, []);
    Require(GitCreateDraftBranch.Supports(target), "classical Git HTTPS remains selectable");
    var pin = "sha256//" + Convert.ToBase64String(SHA256.HashData(leaf));
    Require(GitCreateDraftBranch.Supports(target with { HttpsPublicKeyPin = pin }), "one canonical HTTPS key pin is accepted");
    Require(!GitCreateDraftBranch.Supports(target with { HttpsPublicKeyPin = "file-or-multiple-pins" }), "noncanonical pin is denied");
    var git = new GitCreateDraftBranch("/unavailable/git");
    await RefuseGit(target with { RequireHybridTransport = true }, "strict Git HTTPS");
    await RefuseGit(target with { Transport = GitBranchTransport.Ssh }, "Git SSH");

    Console.WriteLine("Credential and Git boundaries: 10 passed, 0 failed, 0 skipped.");

    async Task RefuseGit(LocalGitReviewTarget selected, string label)
    {
        try
        {
            await git.CreateAsync(selected, new string('a', 40), "orchestrix/draft/" + new string('a', 64),
                "synthetic credential", default);
        }
        catch (InvalidOperationException error) when (error.Message.StartsWith("The selected Git transport", StringComparison.Ordinal))
        {
            Console.WriteLine("PASS " + label);
            return;
        }
        throw new InvalidOperationException(label);
    }
}
finally { temporary.Delete(recursive: true); }

static void Require(bool value, string label)
{
    if (!value) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
}

static void Refuse(Action action, string label)
{
    try { action(); }
    catch (InvalidOperationException)
    {
        Console.WriteLine("PASS " + label);
        return;
    }
    throw new InvalidOperationException(label);
}
