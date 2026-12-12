using System.Text;
using Confluxor.Core.Workflows;

namespace Confluxor.Worker.Workflows;

internal sealed partial class StockDraftArtifacts
{
    internal sealed record MaterializedDraft(string Commit, string Tree, string BareRepository);

    // Caller holds the acquired repository lease and binds the reviewed source
    // artifact to its Git commit. The candidate never mutates a source ref.
    internal static async Task<MaterializedDraft?> MaterializeRemoteAsync(GitAcquiredCommit acquired, ReviewedBuild build,
        string repositoryKey, string baselineDigest, Func<CancellationToken, Task<bool>> current, CancellationToken token)
    {
        var revision = acquired.Commit;
        if (!ValidBuild(build, revision) || !IsOid(revision, revision.Length) || !IsOid(acquired.Tree, revision.Length) ||
            !IsOid(baselineDigest, 64) ||
            !build.Candidate.BaseRevisions.TryGetValue(repositoryKey, out var observed) || observed != baselineDigest ||
            build.Candidate.Checks.IsDefaultOrEmpty || build.Candidate.Checks.Any(check => check.Outcome != EngineeringCheckOutcome.Passed) ||
            !build.HasBoundDiff())
            return null;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        try
        {
            var changes = build.ReadChanges();
            if (changes.Count is < 1 or > 32 || !changes.All(change => GeneratedBuildPolicy.IsWorkspacePath(change.Path)) ||
                !await current(ct) ||
                await RunAsync(default, "rev-parse", "--verify", "--end-of-options", revision + "^{tree}") != acquired.Tree + "\n")
                return null;

            // Complete tree names are needed only for creation. A source
            // outside the captured selection can still collide with that path.
            var creations = changes.Where(change => change.Before is null).Select(change => change.Path).ToArray();
            if (creations.Length > 0 &&
                (await RunAsync(default, "ls-tree", "-r", "-t", "-z", "--full-tree", revision) is not { } listing ||
                    !ContainsNoCreationConflict(listing, creations)))
                return null;

            // Prove every reviewed preimage against the fetched commit before staging.
            foreach (var change in changes)
            {
                if (!await current(ct)) return null;
                if (change.Before is { } before && (before.Encoding != "utf-8" ||
                    await acquired.Repository.ReadOrdinaryTextBlobAsync(revision, change.Path, 0, 1024 * 1024, ct) is not { } blob ||
                    blob.Text != before.Content))
                    return null;
                if (change.After is { } after && (after.Encoding != "utf-8" || Encoding.UTF8.GetByteCount(after.Content) > 1024 * 1024))
                    return null;
            }

            if (await RunAsync(default, "read-tree", revision) is null) return null;
            var index = new StringBuilder();
            foreach (var change in changes)
            {
                if (change.After is null) index.Append("0 ").Append('0', revision.Length);
                else
                {
                    var oid = (await RunAsync(Encoding.UTF8.GetBytes(change.After.Content), "hash-object", "-w", "--stdin"))?.TrimEnd();
                    if (!IsOid(oid, revision.Length)) return null;
                    index.Append("100644 ").Append(oid);
                }
                index.Append('\t').Append(change.Path).Append('\0');
            }
            if (await RunAsync(Encoding.ASCII.GetBytes(index.ToString()), "update-index", "-z", "--index-info") is null ||
                await WriteReviewedCommitAsync(build.Candidate.Run, revision, RunAsync) is not { } commit ||
                !await MatchesReviewedCommitAsync(commit.Head, revision, changes, RunAsync) || !await current(ct))
                return null;
            return new(commit.Head, commit.Tree, acquired.Repository.Start().WorkingDirectory);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }

        Task<string?> RunAsync(ReadOnlyMemory<byte> input, params string[] arguments)
        {
            var start = acquired.Repository.Start(["-c", "core.hooksPath=/dev/null", "-c", "commit.gpgSign=false", ..arguments]);
            start.Environment.Remove("GIT_ALTERNATE_OBJECT_DIRECTORIES");
            start.Environment["GIT_LITERAL_PATHSPECS"] = "1";
            start.Environment["GIT_AUTHOR_NAME"] = start.Environment["GIT_COMMITTER_NAME"] = "Confluxor";
            start.Environment["GIT_AUTHOR_EMAIL"] = start.Environment["GIT_COMMITTER_EMAIL"] = "candidate@localhost";
            start.Environment["GIT_AUTHOR_DATE"] = start.Environment["GIT_COMMITTER_DATE"] = "2000-01-01T00:00:00Z";
            return acquired.Repository.RunStartAsync(start, input, ct, current);
        }
    }

    private static bool ContainsNoCreationConflict(string listing, string[] creations)
    {
        if (listing.Length > 0 && !listing.EndsWith('\0')) return false;
        var existing = new Dictionary<string, (string Spelling, bool Directory)>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in listing.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = entry.IndexOf('\t');
            if (tab <= 0 || tab == entry.Length - 1) return false;
            var path = entry[(tab + 1)..];
            if (!existing.TryAdd(path, (path, entry.StartsWith("040000 tree ", StringComparison.Ordinal))))
                existing[path] = ("", false);
        }

        foreach (var path in creations)
        {
            if (existing.ContainsKey(path)) return false;
            for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
            {
                var parent = path[..slash];
                if (existing.TryGetValue(parent, out var directory) && (!directory.Directory || directory.Spelling != parent))
                    return false;
            }
        }
        return true;
    }

    private static bool IsOid(string? value, int length) =>
        value?.Length == length && value.All(char.IsAsciiHexDigitLower);
}
