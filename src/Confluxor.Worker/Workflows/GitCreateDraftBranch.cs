using Confluxor.Core.Workflows;
using System.Text;

namespace Confluxor.Worker.Workflows;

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
    internal static bool Supports(LocalGitReviewTarget target) =>
        target.Transport == GitBranchTransport.Ssh && target.RequireHybridTransport && target.HttpsPublicKeyPin is null &&
        !OperatingSystem.IsWindows() && target.SshProfile is { } ssh && GitOpenSshTransport.Available(ssh) ||
        target.Transport == GitBranchTransport.Https && !target.RequireHybridTransport && target.SshProfile is null &&
        (target.HttpsPublicKeyPin is null || ValidPublicKeyPin(target.HttpsPublicKeyPin));

    private static bool ValidPublicKeyPin(string value)
    {
        if (!value.StartsWith("sha256//", StringComparison.Ordinal) || value.Length != 52) return false;
        Span<byte> pin = stackalloc byte[32];
        return Convert.TryFromBase64Chars(value.AsSpan(8), pin, out var length) && length == pin.Length &&
            value.AsSpan(8).SequenceEqual(Convert.ToBase64String(pin));
    }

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
            new(target.Workspace, intent.Manifest.Run, "publish-branch", intent.Digest), true, token,
            useCallerDeadline: intent.ExecutionPolicy is not null);

    internal Task CreateAuthorizedAsync(LocalGitReviewTarget target, DraftPublicationIntent intent, string branch,
        string credential, Func<CancellationToken, Task<bool>> authorizeLaunch, CancellationToken token) =>
        CreateAsync(target, intent.Manifest.Git.CandidateCommit, branch, credential,
            new(target.Workspace, intent.Manifest.Run, "publish-branch", intent.Digest), true, token, authorizeLaunch,
            useCallerDeadline: intent.ExecutionPolicy is not null);

    private async Task CreateAsync(LocalGitReviewTarget target, string candidate, string branch, string credential,
        GitOperation operation, bool requireAcknowledgement, CancellationToken token,
        Func<CancellationToken, Task<bool>>? authorizeLaunch = null, bool useCallerDeadline = false)
    {
        if (!Supports(target))
            throw new InvalidOperationException("The selected Git transport cannot establish the required peer and negotiation evidence.");
        const string prefix = "orchestrix/draft/";
        if (!Path.IsPathFullyQualified(gitExecutable) || !Path.IsPathFullyQualified(target.Directory) ||
            !ValidRepository(target.Repository) || candidate.Length is not (40 or 64) || !candidate.All(char.IsAsciiHexDigit) ||
            !branch.StartsWith(prefix, StringComparison.Ordinal) || branch.Length != prefix.Length + 64 ||
            !branch[prefix.Length..].All(char.IsAsciiHexDigit) || branch == target.TargetBranch)
            throw new InvalidOperationException("Invalid publication target.");
        var fixture = target.Fixture;
        if (fixture is not null && (OperatingSystem.IsWindows() || target.Transport != GitBranchTransport.Https ||
            target.HttpsPublicKeyPin is null || GitFetchAuthorizedCommit.LoopbackAddress(fixture.Origin) is null))
            throw new InvalidOperationException("Invalid Git publication fixture transport.");
        var url = fixture is not null ? new Uri(fixture.Origin, target.Repository + ".git").AbsoluteUri :
            target.Transport == GitBranchTransport.Ssh
                ? $"ssh://git@github.com/{target.Repository}.git" : $"https://github.com/{target.Repository}.git";
        var reference = "refs/heads/" + branch;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (!useCallerDeadline) timeout.CancelAfter(TimeSpan.FromSeconds(45));
        using var repository = await IsolatedGitRepository.OpenAsync(gitExecutable, target.Directory, candidate.Length, timeout.Token, operation, target.ScratchDirectory);
        var start = repository.Start("-c", "http.followRedirects=false", "-c", "http.sslVerify=true", "-c", "http.sslVersion=tlsv1.2",
            "-c", "credential.helper=", "-c", "push.followTags=false", "push", "--no-verify", "--recurse-submodules=no",
            "--force-with-lease=" + reference + ":", "--", url, candidate + ":" + reference);
        using var reviewed = IsolatedGitRepository.IncludeReviewedObjects(start, target.ReviewedObjectDirectory, timeout.Token);
        if (!OperatingSystem.IsWindows() && target.SshProfile is { } ssh)
        {
            var log = GitOpenSshTransport.Configure(start, ssh);
            // The scratch owner retires this private file together with the invocation, including on recovery.
            if (await repository.RunStartAsync(start, default, timeout.Token, authorizeLaunch) is null || !GitOpenSshTransport.Confirm(log))
                throw new IOException("Git SSH branch creation was not acknowledged with its negotiated transport evidence.");
            return;
        }
        start.Environment["GIT_ALLOW_PROTOCOL"] = "https";
        if (fixture is not null && !OperatingSystem.IsWindows())
        {
            using var certificate = GitFetchAuthorizedCommit.ReadFixtureCertificate(fixture);
            var localCa = Path.Combine(start.WorkingDirectory, "publication-fixture-ca.pem");
            await File.WriteAllTextAsync(localCa, certificate.ExportCertificatePem(), timeout.Token);
            start.Environment["GIT_SSL_CAINFO"] = localCa;
        }
        start.Environment["GIT_CONFIG_COUNT"] = target.HttpsPublicKeyPin is null ? "1" : "2";
        start.Environment["GIT_CONFIG_KEY_0"] = $"http.{url}.extraHeader";
        start.Environment["GIT_CONFIG_VALUE_0"] = "Authorization: Basic " +
            Convert.ToBase64String(Encoding.UTF8.GetBytes("x-access-token:" + credential));
        if (target.HttpsPublicKeyPin is { } pin)
        {
            start.Environment["GIT_CONFIG_KEY_1"] = $"http.{url}.pinnedPubkey";
            start.Environment["GIT_CONFIG_VALUE_1"] = pin;
        }
        if (await repository.RunStartAsync(start, default, timeout.Token, authorizeLaunch) is null && requireAcknowledgement)
            throw new IOException("Git branch creation was not acknowledged.");
    }
}
