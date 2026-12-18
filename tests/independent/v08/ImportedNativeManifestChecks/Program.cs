using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core.Workflows;

var binding = new GitReviewBinding("fixture", "1", "fixture/repo", "main", new string('a', 40), new string('b', 40));
var manifest = new DraftReviewManifest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "issue-revision",
    binding, "diff", "report", "policy", "t04-candidate:fixture", ["engine"]);
var legacy = JsonSerializer.SerializeToUtf8Bytes(new
{
    Version = 1,
    Action = "approve-draft-publication",
    manifest.Workspace,
    manifest.Task,
    manifest.Run,
    manifest.Reviewer,
    manifest.TaskRevision,
    binding.RepositoryKey,
    binding.RepositoryId,
    binding.Repository,
    binding.TargetBranch,
    binding.BaseCommit,
    binding.CandidateCommit,
    manifest.DiffDigest,
    manifest.ReportDigest,
    manifest.PolicyDigest,
    manifest.AcceptedEvidence,
    manifest.RequiredChecks
});
Require(manifest.Seal() == Convert.ToHexString(SHA256.HashData(legacy)), "legacy approval digest stays byte compatible");
var imported = manifest with { Git = binding with { CandidateTree = new string('c', 40) } };
Require(imported.Seal() != manifest.Seal(), "tree-bound approval cannot reuse a legacy digest");
var differentTree = imported with { Git = imported.Git with { CandidateTree = new string('d', 40) } };
Require(differentTree.Seal() != imported.Seal(), "approval binds the exact imported candidate tree");
var stored = JsonSerializer.Deserialize<DraftReviewManifest>(JsonSerializer.Serialize(imported));
Require(stored?.Seal() == imported.Seal(), "durable native manifest retains the approved digest");

static void Require(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
    Console.WriteLine($"PASS {description}");
}
