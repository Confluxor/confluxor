using Orchestrix.Core.Workflows;
using System.Text;

namespace Orchestrix.Worker.Workflows;

public interface ICreateDraftBranch
{
    Task CreateAsync(LocalGitReviewTarget target, string candidate, string branch, string credential, CancellationToken token);

    Task CreateAsync(LocalGitReviewTarget target, DraftPublicationIntent intent, string branch,
        string credential, CancellationToken token) =>
        CreateAsync(target, intent.Manifest.Git.CandidateCommit, branch, credential, token);
}

/// <summary>Transfer the pinned Git objects and create a ref only if the destination ref is absent.</summary>
public sealed class GitCreateDraftBranch(string gitExecutable) : ICreateDraftBranch
{
    internal static bool ValidRepository(string name)
    {
        var parts = name.Split('/');
        return parts.Length == 2 && parts.All(p => p.Length is > 0 and <= 100 && p is not ("." or "..") &&
            p.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_'));
    }

    public Task CreateAsync(LocalGitReviewTarget target, string candidate, string branch, string credential,
        CancellationToken token) =>
        CreateAsync(target, candidate, branch, credential, new(target.Workspace, Guid.Empty, "publish-branch", candidate), false, token);

    public Task CreateAsync(LocalGitReviewTarget target, DraftPublicationIntent intent, string branch,
        string credential, CancellationToken token) =>
        CreateAsync(target, intent.Manifest.Git.CandidateCommit, branch, credential,
            new(target.Workspace, intent.Manifest.Run, "publish-branch", intent.Digest), true, token);

    private async Task CreateAsync(LocalGitReviewTarget target, string candidate, string branch, string credential,
        GitOperation operation, bool requireAcknowledgement, CancellationToken token)
    {
        const string prefix = "orchestrix/draft/";
        if (!Path.IsPathFullyQualified(gitExecutable) || !Path.IsPathFullyQualified(target.Directory) ||
            !ValidRepository(target.Repository) || candidate.Length is not (40 or 64) || !candidate.All(char.IsAsciiHexDigit) ||
            !branch.StartsWith(prefix, StringComparison.Ordinal) || branch.Length != prefix.Length + 64 ||
            !branch[prefix.Length..].All(char.IsAsciiHexDigit) || branch == target.TargetBranch)
            throw new InvalidOperationException("Invalid publication target.");
        var url = $"https://github.com/{target.Repository}.git";
        var reference = "refs/heads/" + branch;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        using var repository = await IsolatedGitRepository.OpenAsync(gitExecutable, target.Directory, candidate.Length, timeout.Token, operation, target.ScratchDirectory);
        var start = repository.Start("-c", "http.followRedirects=false", "-c", "http.sslVerify=true",
            "-c", "credential.helper=", "-c", "push.followTags=false", "push", "--no-verify", "--recurse-submodules=no",
            "--force-with-lease=" + reference + ":", "--", url, candidate + ":" + reference);
        start.Environment["GIT_ALLOW_PROTOCOL"] = "https";
        start.Environment["GIT_CONFIG_COUNT"] = "1";
        start.Environment["GIT_CONFIG_KEY_0"] = $"http.{url}.extraHeader";
        start.Environment["GIT_CONFIG_VALUE_0"] = "Authorization: Basic " +
            Convert.ToBase64String(Encoding.UTF8.GetBytes("x-access-token:" + credential));
        if (await repository.RunStartAsync(start, default, timeout.Token) is null && requireAcknowledgement)
            throw new IOException("Git branch creation was not acknowledged.");
    }
}
