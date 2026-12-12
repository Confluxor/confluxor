using System.Text;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Workflows;

/// <summary>Builds and revalidates a local candidate commit. No source ref or hosted credential is writable.</summary>
internal sealed partial class StockDraftArtifacts : IEngineeringReviewStore, ICurrentDraftReview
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

    private string HeadPath(ReviewedBuild build) => HeadPath(build.Candidate.Run, build.Candidate.DiffDigest);

    private string HeadPath(Guid run, string diff) => Path.Combine(catalog.OutputDirectory, $"{run:N}-{diff}.head");

    public async Task<bool> IsCurrentAsync(DraftReviewManifest manifest, CancellationToken token)
    {
        var git = manifest.Git;
        if (catalog.RemoteDraftsEnabled || manifest.Workspace != catalog.Workspace || catalog.DraftTarget is not { } target ||
            !target.Reviewers.Contains(manifest.Reviewer) || git.RepositoryKey != catalog.RepositoryKey ||
            git.Repository != target.Repository || git.RepositoryId != target.RepositoryId ||
            git.TargetBranch != target.TargetBranch || manifest.DiffDigest is not { Length: 64 } diff ||
            !diff.All(char.IsAsciiHexDigit) || git.BaseCommit.Length is not (40 or 64) ||
            !git.BaseCommit.All(char.IsAsciiHexDigit) || !PrivateObjects()) return false;

        using var privateObjects = HoldWindowsObjects(token);
        var head = await store.ReadArtifactAsync(HeadPath(manifest.Run, diff), git.BaseCommit.Length, git.BaseCommit.Length, token);
        return head is not null && Encoding.ASCII.GetString(head) == git.CandidateCommit &&
            await IsolatedGitRepository.ReadVerifiedSourceRefAsync(catalog.BareRepository,
                "refs/heads/" + target.TargetBranch, token) == git.BaseCommit;
    }

    public async Task<GitReviewBinding?> VerifyAsync(Guid workspace, Guid reviewer, ReviewedBuild build, CancellationToken token)
    {
        if (catalog.RemoteDraftsEnabled || workspace != catalog.Workspace || catalog.DraftTarget is not { } target ||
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
        if (await git.ReadConfiguredSourceRefAsync("refs/heads/" + target.TargetBranch, time.Token) != revision)
            return null;
        return await MatchesReviewedCommitAsync(head, revision, changes, RunAsync)
            ? new(catalog.RepositoryKey, target.RepositoryId, target.Repository, target.TargetBranch, revision, head) : null;

        Task<string?> RunAsync(ReadOnlyMemory<byte> input, params string[] arguments) =>
            git.RunWithInputAsync(input, objects, time.Token, arguments);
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
        if (await WriteReviewedCommitAsync(build.Candidate.Run, revision, RunAsync) is not { } commit) return null;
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
        return commit.Head;

        Task<string?> RunAsync(ReadOnlyMemory<byte> input, params string[] arguments) =>
            git.RunWithInputAsync(input, objects, time.Token, arguments);
    }

    private delegate Task<string?> GitCommand(ReadOnlyMemory<byte> input, params string[] arguments);

    private static async Task<(string Tree, string Head)?> WriteReviewedCommitAsync(Guid run, string revision, GitCommand git)
    {
        var tree = (await git(default, "write-tree"))?.TrimEnd();
        if (tree?.Length != revision.Length || !tree.All(char.IsAsciiHexDigit)) return null;
        var head = (await git(default, "commit-tree", tree, "-p", revision, "-m", $"Reviewed candidate {run:N}"))?.TrimEnd();
        return head?.Length == revision.Length && head.All(char.IsAsciiHexDigit) ? (tree, head) : null;
    }

    private static async Task<bool> MatchesReviewedCommitAsync(string head, string revision,
        IReadOnlyList<ReviewFileChange> changes, GitCommand git)
    {
        var result = await git(default, "diff-tree", "--always", "--format=format:%H%x20%P",
            "--raw", "--no-abbrev", "--no-renames", "--no-ext-diff", "--no-textconv",
            "--ignore-submodules=none", "-r", "-t", "-z", head, "--");
        if (result is null) return false;
        var newline = result.IndexOf('\n');
        var endOfParents = newline < 0 ? result.Length : newline;
        return result[..endOfParents] == head + " " + revision &&
            LocalGitReviewBindings.Matches(newline < 0 ? "" : result[(newline + 1)..], changes, revision.Length);
    }
}
