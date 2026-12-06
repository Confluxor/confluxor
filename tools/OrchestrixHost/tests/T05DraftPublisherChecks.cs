#!/usr/bin/env dotnet
#:project ../../../src/Orchestrix.Worker/Orchestrix.Worker.csproj

using System.Net;
using System.Text.Json.Nodes;
using System.Text.Json;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

var git = new GitReviewBinding("test", "7", "example/project", "main", new('a', 40), new('b', 40));
var manifest = new DraftReviewManifest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "1",
    git, "diff", "report", "policy", "evidence", ["build"]);
var intent = new DraftPublicationIntent(manifest, manifest.Seal(), DateTimeOffset.UtcNow);
var target = new LocalGitReviewTarget(manifest.Workspace, git.RepositoryKey, git.RepositoryId, git.Repository,
    git.TargetBranch, "/unused", [manifest.Reviewer]);
var remote = new FixtureRemote(intent);
using var publisher = new GitHubDraftPublisher([new(target, _ => Task.FromResult<string?>("synthetic"))], remote, remote);
var claims = 0;
Task<DraftPublishResult> Run(CancellationToken token = default) => publisher.PublishAsync(intent,
    _ => Task.FromResult(true), _ => Task.FromResult(Interlocked.CompareExchange(ref claims, 1, 0) == 0), token);
void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }

var stale = await publisher.PublishAsync(intent with { Digest = new('0', 64) },
    _ => Task.FromResult(true), _ => Task.FromResult(true), default);
Check(stale.State == DraftPublishState.Conflict && remote.Requests == 0, "stale seal reached GitHub");
var other = manifest with { Workspace = Guid.NewGuid() };
var denied = await publisher.PublishAsync(new(other, other.Seal(), intent.ApprovedAt),
    _ => Task.FromResult(true), _ => Task.FromResult(true), default);
Check(denied.State == DraftPublishState.Conflict && remote.Requests == 0, "cross-workspace access");

using (var withdrawn = new GitHubDraftPublisher([new(target,
    _ => throw new Exception("Revoked approval requested a credential"))], remote, remote))
{
    var result = await withdrawn.PublishAsync(intent, _ => Task.FromResult(false),
        _ => throw new Exception("Revoked approval attempted a claim"), default);
    Check(result.State == DraftPublishState.Conflict && remote.Requests == 0, "revocation must precede disclosure");
}
var authorityReads = 0;
var changed = await publisher.PublishAsync(intent, _ => Task.FromResult(++authorityReads == 1),
    _ => throw new Exception("A changed approval claimed a draft"), default);
Check(changed.State == DraftPublishState.Conflict && remote.Requests == 0, "authority must survive credential resolution");

remote.BranchSha = git.BaseCommit;
Check((await Run()).State == DraftPublishState.Conflict && claims == 0, "foreign branch accepted");
remote.BranchSha = null;
using (var cancelled = new CancellationTokenSource())
{
    cancelled.Cancel();
    try { await Run(cancelled.Token); throw new Exception("expected cancellation"); }
    catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
}
Check(remote.Branches == 0 && claims == 0, "cancelled request made a change");
var winner = Run();
await remote.PostStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
try
{
    Check((await Run()).State == DraftPublishState.Retry, "second worker issued another create");
}
finally { remote.ReleasePost.TrySetResult(); }
Check((await winner).State == DraftPublishState.Retry, "lost response classified as success");
Check((await Run()).State == DraftPublishState.Retry && remote.Posts == 1, "blind retry after uncertain create");
remote.BranchSha = null;
var uncertain = await publisher.PublishAsync(intent, _ => Task.FromResult(true),
    _ => throw new Exception("reconciliation claimed a second attempt"), default, reconcileOnly: true);
Check(uncertain.State == DraftPublishState.Retry && remote.Branches == 1, "reconciliation recreated a branch");
remote.Visible = true;
var recovered = await Run();
Check(recovered.PullRequest is { Id: 17, Number: 3, Status: "closed" } && remote.Posts == 1 &&
    remote.Branches == 1, "closed PR was duplicated or lost");
Console.WriteLine("PASS draft publication scope, branch collision, cancellation, concurrent creation, lost response and closed PR recovery.");

using (var interrupted = new CancellationTokenSource())
{
    var pending = new FixtureRemote(intent);
    using var worker = new GitHubDraftPublisher([new(target, _ => Task.FromResult<string?>("synthetic"))], pending, pending);
    var create = worker.PublishAsync(intent, _ => Task.FromResult(true), _ => Task.FromResult(true), interrupted.Token);
    await pending.PostStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    interrupted.Cancel();
    try { await create; throw new Exception("in-flight create ignored cancellation"); }
    catch (OperationCanceledException) when (interrupted.IsCancellationRequested) { }
    pending.Visible = true;
    var replay = await worker.PublishAsync(intent, _ => Task.FromResult(true),
        _ => throw new Exception("cancelled POST repeated"), default, reconcileOnly: true);
    Check(replay.State == DraftPublishState.Published && pending.Posts == 1, "cancelled POST was not reconciled");
}

if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
    foreach (var format in new[] { "sha1", "sha256" }) await VerifyGitTransport(format);

async Task VerifyGitTransport(string format)
{
    var directory = Directory.CreateTempSubdirectory("orchestrix-git-publish-");
    try
    {
        var working = Path.Combine(directory.FullName, "source \"quoted\":objects");
        var bare = Path.Combine(directory.FullName, "remote.git");
        var redirected = Path.Combine(directory.FullName, "redirected.git");
        var gitPath = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(dir => Path.Combine(dir, "git")).First(File.Exists);
        string Git(params string[] args)
        {
            var start = new System.Diagnostics.ProcessStartInfo(gitPath) { RedirectStandardOutput = true };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var child = System.Diagnostics.Process.Start(start)!;
            var output = child.StandardOutput.ReadToEnd().Trim();
            child.WaitForExit();
            if (child.ExitCode != 0) throw new Exception("Git fixture failed: " + args[0]);
            return output;
        }
        Git("init", "-q", "-b", "main", "--object-format=" + format, working);
        void Commit(string label) => Git("-C", working, "-c", "user.name=fixture", "-c", "user.email=test@example.invalid",
            "commit", "--allow-empty", "-qm", label);
        Commit("base");
        var basis = Git("-C", working, "rev-parse", "HEAD");
        Git("clone", "--quiet", "--bare", working, bare);
        Git("clone", "--quiet", "--bare", working, redirected);
        // Workload/source repository configuration must not select the publisher destination.
        Git("-C", working, "config", "url." + new Uri(redirected).AbsoluteUri + ".pushInsteadOf",
            "https://github.com/example/project.git");
        Commit("candidate");
        var candidate = Git("-C", working, "rev-parse", "HEAD");
        var name = "orchestrix/draft/" + intent.Digest.ToLowerInvariant();
        var reference = "refs/heads/" + name;
        var wrapper = Path.Combine(directory.FullName, "git-test");
        // Redirect the synthetic target into this private fixture. Preserve the publisher's push arguments.
        string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";
        await File.WriteAllTextAsync(wrapper, "#!/bin/sh\nexport GIT_ALLOW_PROTOCOL=file\nexec " + Quote(gitPath) +
            " -c " + Quote("url." + new Uri(bare).AbsoluteUri + ".insteadOf=https://github.com/example/project.git") +
            " \"$@\"\n");
        File.SetUnixFileMode(wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var transport = new GitCreateDraftBranch(wrapper);
        var local = target with { Directory = Path.Combine(working, ".git") };
        await transport.CreateAsync(local, candidate, name, "synthetic", default);
        Check(Git("--git-dir", bare, "rev-parse", reference) == candidate, "candidate transfer failed");
        Check(Git("--git-dir", redirected, "for-each-ref", "--format=%(refname)", "refs/heads") == "refs/heads/main",
            "repository configuration redirected publication");
        Git("--git-dir", bare, "update-ref", reference, basis, candidate);
        await transport.CreateAsync(local, candidate, name, "synthetic", default);
        Check(Git("--git-dir", bare, "rev-parse", reference) == basis, "existing remote ref overwritten");
        Check(Git("--git-dir", bare, "rev-parse", "refs/heads/main") == basis, "base branch changed");
        // A private object database must never expand its grant through nested alternate stores.
        var alternate = Path.Combine(local.Directory, "objects", "info", "alternates");
        File.WriteAllText(alternate, Path.Combine(redirected, "objects") + "\n");
        try { await transport.CreateAsync(local, candidate, name, "synthetic", default); throw new Exception("indirect Git objects accepted"); }
        catch (IOException) { }
        Check(Git("--git-dir", bare, "rev-parse", reference) == basis, "object-store denial changed the destination");
        Console.WriteLine($"PASS {format} exact Git object transfer, source configuration isolation and rejection of an existing fast-forwardable ref.");
    }
    finally { directory.Delete(true); }
}

sealed class FixtureRemote(DraftPublicationIntent intent) : HttpMessageHandler, ICreateDraftBranch
{
    public string? BranchSha;
    public bool Visible;
    public int Branches, Posts, Requests;
    public TaskCompletionSource PostStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ReleasePost { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string branch = "orchestrix/draft/" + intent.Digest.ToLowerInvariant();

    public Task CreateAsync(LocalGitReviewTarget target, string candidate, string name, string credential, CancellationToken token)
    {
        if (BranchSha != null || name != branch || candidate != intent.Manifest.Git.CandidateCommit || credential != "synthetic")
            throw new Exception("invalid push");
        Branches++;
        BranchSha = candidate;
        return Task.CompletedTask;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Requests++;
        var git = intent.Manifest.Git;
        var path = request.RequestUri!.AbsolutePath;
        if (request.RequestUri.Host != "api.github.com" || request.Headers.Authorization?.Parameter != "synthetic")
            throw new Exception("unexpected destination or credential");
        if (request.Method == HttpMethod.Post)
        {
            if (path != "/repos/example/project/pulls") throw new Exception("unexpected mutation");
            using var document = await JsonDocument.ParseAsync(await request.Content!.ReadAsStreamAsync(token), cancellationToken: token);
            var body = document.RootElement;
            if (!body.GetProperty("draft").GetBoolean() || body.GetProperty("head").GetString() != branch ||
                body.GetProperty("base").GetString() != "main") throw new Exception("invalid draft");
            Interlocked.Increment(ref Posts);
            PostStarted.TrySetResult();
            await ReleasePost.Task.WaitAsync(token);
            throw new HttpRequestException("response lost");
        }
        JsonNode payload;
        if (path == "/repos/example/project") payload = new JsonObject { ["id"] = 7, ["full_name"] = git.Repository };
        else if (path.EndsWith("/pulls"))
        {
            if (!request.RequestUri.Query.Contains("state=all")) throw new Exception("closed PRs omitted");
            JsonObject Repo() => new() { ["id"] = 7 };
            payload = Visible ? new JsonArray(new JsonObject { ["id"] = 17, ["number"] = 3, ["state"] = "closed", ["draft"] = false,
                ["head"] = new JsonObject { ["repo"] = Repo(), ["ref"] = branch, ["sha"] = git.CandidateCommit },
                ["base"] = new JsonObject { ["repo"] = Repo(), ["ref"] = "main", ["sha"] = git.BaseCommit },
                ["body"] = "<!-- orchestrix-draft:" + intent.Digest + " -->" }) : new JsonArray();
        }
        else
        {
            const string prefix = "/repos/example/project/git/ref/heads/";
            if (!path.StartsWith(prefix)) throw new Exception("unexpected request");
            var name = path[prefix.Length..];
            var sha = name == "main" ? git.BaseCommit : name == branch ? BranchSha : throw new Exception("unexpected ref");
            if (sha == null) return new(HttpStatusCode.NotFound);
            payload = new JsonObject { ["ref"] = "refs/heads/" + name, ["object"] = new JsonObject { ["type"] = "commit", ["sha"] = sha } };
        }
        return new(HttpStatusCode.OK) { Content = new StringContent(payload.ToJsonString(), System.Text.Encoding.UTF8, "application/json") };
    }
}
