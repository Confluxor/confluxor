using System.Text;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

namespace Orchestrix.Worker.Workflows;

/// <summary>Builds and revalidates a local candidate commit. No source ref or hosted credential is writable.</summary>
internal sealed class StockDraftArtifacts : IEngineeringReviewStore, IGitReviewBindings
{
    private readonly StockEngineeringCatalog catalog;
    private readonly FileEngineeringCandidateStore store;
    private readonly string objects;

    internal string ObjectDirectory => objects;

    internal StockDraftArtifacts(StockEngineeringCatalog catalog, FileEngineeringCandidateStore store)
    {
        this.catalog = catalog;
        this.store = store;
        if (OperatingSystem.IsWindows())
        {
            objects = WindowsManagementStorage.EnsurePrivateChildDirectory(catalog.OutputDirectory, "git-objects");
            return;
        }
        objects = Path.Combine(catalog.OutputDirectory, "git-objects");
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
            await store.WriteImmutableAsync(path, Encoding.ASCII.GetBytes(head), build.Candidate.Run, "stage-candidate-head", token);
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
        if (!ValidBuild(build, revision) || !PrivateObjects()) return null;
        var bytes = await store.ReadArtifactAsync(HeadPath(build), revision.Length, revision.Length, token);
        if (bytes is null) return null;
        var head = Encoding.ASCII.GetString(bytes);
        if (!head.All(char.IsAsciiHexDigit)) return null;
        var changes = build.ReadChanges();
        using var time = CancellationTokenSource.CreateLinkedTokenSource(token);
        time.CancelAfter(TimeSpan.FromSeconds(15));
        using var privateObjects = HoldWindowsObjects(time.Token);
        using var git = await IsolatedGitRepository.OpenAsync(catalog.GitExecutable, catalog.BareRepository,
            revision.Length, time.Token, new(workspace, build.Candidate.Run, "verify-candidate", build.Candidate.DiffDigest),
            catalog.OutputDirectory);
        if (await git.SourceRefAsync("refs/heads/" + target.TargetBranch, time.Token) != revision ||
            (await git.RunWithInputAsync(default, objects, time.Token, "rev-list", "--parents", "-1", head))?.TrimEnd() != head + " " + revision)
            return null;
        var raw = await git.RunWithInputAsync(default, objects, time.Token, "diff-tree", "--raw", "--no-abbrev", "--no-renames",
            "--no-ext-diff", "--no-textconv", "--ignore-submodules=none", "-r", "-t", "-z", revision, head, "--");
        return raw is not null && LocalGitReviewBindings.Matches(raw, changes, revision.Length)
            ? new(catalog.RepositoryKey, target.RepositoryId, target.Repository, target.TargetBranch, revision, head) : null;
    }

    private static bool ValidBuild(ReviewedBuild build, string revision) =>
        build.Candidate.BaseRevisions.Count == 1 && revision.Length is 40 or 64 && revision.All(char.IsAsciiHexDigit) &&
        build.Candidate.DiffDigest is { Length: 64 } digest && digest.All(char.IsAsciiHexDigit);

    private bool PrivateObjects() => store.PrivateDirectory() && (OperatingSystem.IsWindows() ||
        new DirectoryInfo(objects) is { Exists: true, LinkTarget: null } &&
        File.GetUnixFileMode(objects) == (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));

    private IDisposable? HoldWindowsObjects(CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var directory = WindowsManagementStorage.HoldPrivateDirectory(objects);
        try
        {
            WindowsManagementStorage.VerifyPrivateTree(objects, token);
            return directory;
        }
        catch { directory.Dispose(); throw; }
    }

    private async Task<string?> MaterializeAsync(ReviewedBuild build, CancellationToken token)
    {
        if (!build.Candidate.BaseRevisions.TryGetValue(catalog.RepositoryKey, out var revision) ||
            !ValidBuild(build, revision) || !PrivateObjects())
            return null;
        var changes = build.ReadChanges();
        using var time = CancellationTokenSource.CreateLinkedTokenSource(token);
        time.CancelAfter(TimeSpan.FromSeconds(15));
        using var privateObjects = HoldWindowsObjects(time.Token);
        using var git = await IsolatedGitRepository.OpenAsync(catalog.GitExecutable, catalog.BareRepository,
            revision.Length, time.Token, new(catalog.Workspace, build.Candidate.Run, "materialize-candidate", build.Candidate.DiffDigest),
            catalog.OutputDirectory);
        if (!await git.SourceIsBareAsync(time.Token) ||
            await git.SourceRefAsync("refs/heads/" + catalog.DraftTarget!.TargetBranch, time.Token) != revision ||
            await git.RunWithInputAsync(default, objects, time.Token, "read-tree", revision) is null) return null;
        foreach (var change in changes)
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
        if (head?.Length != revision.Length || !head.All(char.IsAsciiHexDigit)) return null;
        if (!OperatingSystem.IsWindows())
        {
            // Object files are flushed by Git. Commit their fan-out directory entries
            // before publishing the immutable head that makes those objects reusable.
            foreach (var prefix in Directory.EnumerateDirectories(objects, "??"))
            {
                time.Token.ThrowIfCancellationRequested();
                if (Path.GetFileName(prefix) is not { Length: 2 } name || !name.All(char.IsAsciiHexDigit))
                    throw new IOException("Unexpected Git object fan-out.");
                using var leaf = PosixPrivateStorage.OpenDirectory(prefix, requirePrivate: false);
                PosixPrivateStorage.Sync(leaf);
            }
            using var root = PosixPrivateStorage.OpenDirectory(objects);
            PosixPrivateStorage.Sync(root);
        }
        return head;
    }
}
