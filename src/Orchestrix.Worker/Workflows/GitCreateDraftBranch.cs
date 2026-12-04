using System.Diagnostics;
using System.Text;

namespace Orchestrix.Worker.Workflows;

public interface ICreateDraftBranch
{
    Task CreateAsync(LocalGitReviewTarget target, string candidate, string branch, string credential, CancellationToken token);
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

    public async Task CreateAsync(LocalGitReviewTarget target, string candidate, string branch, string credential,
        CancellationToken token)
    {
        const string prefix = "orchestrix/draft/";
        if (!Path.IsPathFullyQualified(gitExecutable) || !Path.IsPathFullyQualified(target.Directory) ||
            !ValidRepository(target.Repository) || candidate.Length is not (40 or 64) || !candidate.All(char.IsAsciiHexDigit) ||
            !branch.StartsWith(prefix, StringComparison.Ordinal) || branch.Length != prefix.Length + 64 ||
            !branch[prefix.Length..].All(char.IsAsciiHexDigit) || branch == target.TargetBranch)
            throw new InvalidOperationException("Invalid publication target.");
        var url = $"https://github.com/{target.Repository}.git";
        var reference = "refs/heads/" + branch;
        var start = new ProcessStartInfo(gitExecutable)
        {
            WorkingDirectory = target.Directory, UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, RedirectStandardInput = true
        };
        start.Environment.Clear();
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "https";
        start.Environment["GIT_CONFIG_COUNT"] = "1";
        start.Environment["GIT_CONFIG_KEY_0"] = $"http.{url}.extraHeader";
        start.Environment["GIT_CONFIG_VALUE_0"] = "Authorization: Basic " +
            Convert.ToBase64String(Encoding.UTF8.GetBytes("x-access-token:" + credential));
        foreach (var arg in new[] { "--no-replace-objects", "--git-dir", target.Directory, "-c", "http.followRedirects=false",
            "-c", "credential.helper=", "-c", "push.followTags=false", "push", "--no-verify", "--recurse-submodules=no",
            "--force-with-lease=" + reference + ":", "--", url, candidate + ":" + reference })
            start.ArgumentList.Add(arg);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        using var process = Process.Start(start) ?? throw new IOException("Could not launch the publisher.");
        process.StandardInput.Close();
        try
        {
            await Task.WhenAll(process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token),
                process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, timeout.Token), process.WaitForExitAsync(timeout.Token));
            // A rejection or lost acknowledgement is resolved by inspecting the exact remote ref.
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }
}
