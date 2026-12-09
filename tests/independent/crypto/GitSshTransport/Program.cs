using System.Collections.Immutable;
using System.Security.Cryptography;
using Orchestrix.Worker.Workflows;

if (args.Length != 10) return 2;
var (git, source, oid, scratch, client, helper, identity, hostKey, branch, disposition) =
    (args[0], args[1], args[2], args[3], args[4], args[5], args[6], args[7], args[8], args[9]);
static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
var target = new LocalGitReviewTarget(Guid.NewGuid(), "fixture", "fixture", "fixture/project", "main", source,
    ImmutableHashSet<Guid>.Empty)
{
    ScratchDirectory = scratch, Transport = GitBranchTransport.Ssh, RequireHybridTransport = true,
    SshProfile = new(client, Hash(client), helper, Hash(helper), identity, hostKey)
};
try
{
    await new GitCreateDraftBranch(git).CreateAsync(target, oid, branch, "synthetic-api-token", CancellationToken.None);
    return disposition == "allow" ? 0 : 1;
}
catch (Exception ex) when (ex is IOException or InvalidOperationException)
{
    Console.Error.WriteLine(ex.Message);
    return disposition == "deny" ? 0 : 1;
}
