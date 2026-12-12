using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Confluxor.Core.Workflows;

namespace Confluxor.Worker.Workflows;

/// <summary>All fields come from trusted composition. Directory is a private, engine-managed bare mirror.</summary>
public sealed record LocalGitReviewTarget(Guid Workspace, string RepositoryKey, string RepositoryId,
    string Repository, string TargetBranch, string Directory, ImmutableHashSet<Guid> Reviewers)
{
    internal GitAcquisitionLoopback? Fixture { get; init; }
    internal string? ReviewedObjectDirectory { get; init; }
    public string? ScratchDirectory { get; init; }
    public GitBranchTransport Transport { get; init; } = GitBranchTransport.Https;
    public bool RequireHybridTransport { get; init; }
    public GitOpenSshProfile? SshProfile { get; init; }
    public string? HttpsPublicKeyPin { get; init; }
}

public enum GitBranchTransport { Https, Ssh }

public sealed class LocalGitReviewBindings(string gitExecutable, IEnumerable<LocalGitReviewTarget> targets) : IGitReviewBindings
{
    private readonly Dictionary<(Guid, string), LocalGitReviewTarget> catalog =
        targets.ToDictionary(t => (t.Workspace, t.RepositoryKey));

    public async Task<GitReviewBinding?> VerifyAsync(Guid workspace, Guid reviewer, ReviewedBuild build, CancellationToken token)
    {
        var candidate = build.Candidate;
        if (candidate.BaseRevisions.Count != 1 || candidate.ChangedFiles.IsDefaultOrEmpty ||
            !Path.IsPathFullyQualified(gitExecutable)) return null;
        var (key, revision) = candidate.BaseRevisions.Single();
        if (!catalog.TryGetValue((workspace, key), out var target) || !target.Reviewers.Contains(reviewer) ||
            !Path.IsPathFullyQualified(target.Directory) || string.IsNullOrWhiteSpace(target.RepositoryId) ||
            string.IsNullOrWhiteSpace(target.Repository) || string.IsNullOrWhiteSpace(target.TargetBranch)) return null;

        var baseRef = "refs/heads/" + target.TargetBranch;
        var candidateRef = "refs/orchestrix/candidates/" + candidate.Run.ToString("N");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            if (!Oid(revision)) return null;
            using var repository = await IsolatedGitRepository.OpenAsync(gitExecutable, target.Directory, revision.Length, timeout.Token,
                new(workspace, candidate.Run, "inspect-review", candidate.DiffDigest), target.ScratchDirectory);
            if (!await repository.SourceIsBareAsync(timeout.Token)) return null;
            var baseId = await repository.SourceRefAsync(baseRef, timeout.Token);
            var head = await repository.SourceRefAsync(candidateRef, timeout.Token);
            if (!Oid(baseId) || !Oid(head) || head!.Length != baseId!.Length ||
                !baseId.Equals(revision, StringComparison.OrdinalIgnoreCase)) return null;
            if ((await repository.RunAsync(timeout.Token, "rev-list", "--parents", "-1", head))?.TrimEnd() != head + " " + baseId) return null;

            var raw = await repository.RunAsync(timeout.Token, "diff-tree", "--raw", "--no-abbrev", "--no-renames", "--no-ext-diff",
                "--no-textconv", "--ignore-submodules=none", "-r", "-t", "-z", baseId, head, "--");
            if (raw is null || !Matches(raw, build.ReadChanges(), head.Length)) return null;

            return new(key, target.RepositoryId, target.Repository, target.TargetBranch, baseId, head);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { return null; }

    }

    private static bool Oid(string? value) => value is { Length: 40 or 64 } && value.All(char.IsAsciiHexDigit);

    internal static bool Matches(string raw, IReadOnlyList<ReviewFileChange> changes, int oidLength)
    {
        var expected = changes.ToDictionary(c => c.Path, StringComparer.Ordinal);
        var directories = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in changes)
            for (int slash = change.Path.IndexOf('/'); slash >= 0; slash = change.Path.IndexOf('/', slash + 1))
                directories.Add(change.Path[..slash]);
        var fields = raw.Split('\0');
        if (fields.Length % 2 != 1 || fields[^1] != "") return false;
        for (var i = 0; i < fields.Length - 1; i += 2)
        {
            var header = fields[i].Split(' ');
            var path = fields[i + 1];
            if (header.Length != 5 || !header[0].StartsWith(':')) return false;
            var oldMode = header[0][1..];
            var newMode = header[1];
            if (oldMode == "040000" || newMode == "040000")
            {
                if (!directories.Contains(path) || oldMode is not ("040000" or "000000") ||
                    newMode is not ("040000" or "000000")) return false;
                continue;
            }
            if (!expected.Remove(path, out var change)) return false;
            var expectedMode = oldMode == "100755" ? "100755" : "100644";
            if (oldMode != (change.Before is null ? "000000" : expectedMode) ||
                newMode != (change.After is null ? "000000" : expectedMode) ||
                header[2] != Blob(change.Before, oidLength) || header[3] != Blob(change.After, oidLength)) return false;
        }
        return expected.Count == 0;
    }

    private static string Blob(ReviewFileVersion? file, int oidLength)
    {
        if (file is null) return new string('0', oidLength);
        var bytes = file.Encoding == "utf-8" ? Encoding.UTF8.GetBytes(file.Content) : Convert.FromBase64String(file.Content);
        using var hash = IncrementalHash.CreateHash(oidLength == 40 ? HashAlgorithmName.SHA1 : HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.ASCII.GetBytes(FormattableString.Invariant($"blob {bytes.Length}\0")));
        hash.AppendData(bytes);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
