using System.Text;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Workflows;

/// <summary>Builds and revalidates a local candidate commit. No source ref or hosted credential is writable.</summary>
internal sealed class StockDraftArtifacts : IEngineeringReviewStore, IGitReviewBindings
{
    private readonly StockEngineeringCatalog catalog;
    private readonly FileEngineeringCandidateStore store;
    private readonly string objects;

    internal StockDraftArtifacts(StockEngineeringCatalog catalog, FileEngineeringCandidateStore store)
    {
        this.catalog = catalog;
        this.store = store;
        objects = Path.Combine(catalog.OutputDirectory, "git-objects");
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        Directory.CreateDirectory(objects, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (new DirectoryInfo(objects).LinkTarget is not null || File.GetUnixFileMode(objects) !=
            (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute))
            throw new InvalidDataException("Private Git object storage is required.");
    }

    public Task<string> StageAsync(EngineeringCandidate candidate, CancellationToken token) => store.StageAsync(candidate, token);
    public Task<EngineeringCandidate?> ReadAcceptedAsync(SchedulingSnapshot snapshot, Guid run, CancellationToken token) =>
        store.ReadAcceptedAsync(snapshot, run, token);
    public Task<ReviewedBuild?> ReadReviewAsync(EngineeringCandidate candidate, CancellationToken token) =>
        store.ReadReviewAsync(candidate, token);

    public async Task<string> StageReviewAsync(ReviewedBuild build, CancellationToken token)
    {
        if (catalog.DraftTarget is not null)
        {
            var head = await MaterializeAsync(build, token) ?? throw new InvalidDataException("Candidate commit proof incomplete.");
            var path = HeadPath(build);
            // Store only immutable bytes; concurrent/repeated stages must agree before scheduler acceptance.
            await store.WriteImmutableAsync(path, Encoding.ASCII.GetBytes(head), token);
        }
        return await store.StageReviewAsync(build, token);
    }

    private string HeadPath(ReviewedBuild build) => Path.Combine(catalog.OutputDirectory,
        $"{build.Candidate.Run:N}-{build.Candidate.DiffDigest}.head");

    public async Task<GitReviewBinding?> VerifyAsync(Guid workspace, Guid reviewer, ReviewedBuild build, CancellationToken token)
    {
        if (workspace != catalog.Workspace || catalog.DraftTarget is not { } target ||
            !target.Reviewers.Contains(reviewer) || !build.Candidate.BaseRevisions.TryGetValue(catalog.RepositoryKey, out var revision))
            return null;
        var info = new FileInfo(HeadPath(build));
        if (!info.Exists || info.LinkTarget is not null || info.Length != revision.Length) return null;
        var head = await File.ReadAllTextAsync(info.FullName, token);
        if (!head.All(char.IsAsciiHexDigit)) return null;
        using var time = CancellationTokenSource.CreateLinkedTokenSource(token);
        time.CancelAfter(TimeSpan.FromSeconds(15));
        using var git = await IsolatedGitRepository.OpenAsync(catalog.GitExecutable, catalog.BareRepository, revision.Length, time.Token);
        if (await git.SourceRefAsync("refs/heads/" + target.TargetBranch, time.Token) != revision ||
            (await git.RunWithInputAsync(default, objects, time.Token, "rev-list", "--parents", "-1", head))?.TrimEnd() != head + " " + revision)
            return null;
        var raw = await git.RunWithInputAsync(default, objects, time.Token, "diff-tree", "--raw", "--no-abbrev", "--no-renames",
            "--no-ext-diff", "--no-textconv", "--ignore-submodules=none", "-r", "-t", "-z", revision, head, "--");
        return raw is not null && LocalGitReviewBindings.Matches(raw, build.ReadChanges(), revision.Length)
            ? new(catalog.RepositoryKey, target.RepositoryId, target.Repository, target.TargetBranch, revision, head) : null;
    }

    private async Task<string?> MaterializeAsync(ReviewedBuild build, CancellationToken token)
    {
        if (build.Candidate.BaseRevisions.Count != 1 || !build.Candidate.BaseRevisions.TryGetValue(catalog.RepositoryKey, out var revision))
            return null;
        using var time = CancellationTokenSource.CreateLinkedTokenSource(token);
        time.CancelAfter(TimeSpan.FromSeconds(15));
        using var git = await IsolatedGitRepository.OpenAsync(catalog.GitExecutable, catalog.BareRepository, revision.Length, time.Token);
        if (!await git.SourceIsBareAsync(time.Token) ||
            await git.SourceRefAsync("refs/heads/" + catalog.DraftTarget!.TargetBranch, time.Token) != revision ||
            await git.RunWithInputAsync(default, objects, time.Token, "read-tree", revision) is null) return null;
        foreach (var change in build.ReadChanges())
        {
            if (change is not { Before.Encoding: "utf-8", After.Encoding: "utf-8" }) return null;
            var oid = (await git.RunWithInputAsync(Encoding.UTF8.GetBytes(change.After.Content), objects,
                time.Token, "hash-object", "-w", "--stdin"))?.TrimEnd();
            if (oid?.Length != revision.Length || !oid.All(char.IsAsciiHexDigit) ||
                await git.RunWithInputAsync(default, objects, time.Token, "update-index", "--cacheinfo",
                    "100644", oid, change.Path) is null) return null;
        }
        var tree = (await git.RunWithInputAsync(default, objects, time.Token, "write-tree"))?.TrimEnd();
        if (tree?.Length != revision.Length || !tree.All(char.IsAsciiHexDigit)) return null;
        var head = (await git.RunWithInputAsync(default, objects, time.Token, "commit-tree", tree,
            "-p", revision, "-m", $"Reviewed candidate {build.Candidate.Run:N}"))?.TrimEnd();
        return head?.Length == revision.Length && head.All(char.IsAsciiHexDigit) ? head : null;
    }
}
