using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Workflows;

/// <summary>Trusted publisher configuration. Supply a repository-scoped service credential at use time.</summary>
public sealed record GitHubPublishTarget(LocalGitReviewTarget ReviewTarget, Func<CancellationToken, Task<string?>> Credential)
{
    // A deployment must control who can mutate the approved branch and draft namespace.
    internal Func<bool>? Current { get; init; }
    internal Func<CancellationToken, Task<string?>>? HttpsBranchCredential { get; init; }
    public bool BranchContinuationApproved { get; init; }
}

public sealed class GitHubDraftPublisher : IEffectCheckedDraftPublisher, IDraftPublicationLookup, IEngineeringExecutionRecovery, IDisposable
{
    private readonly Dictionary<(Guid, string), GitHubPublishTarget> targets;
    private readonly HttpClient http;
    private readonly ICreateDraftBranch branches;

    public GitHubDraftPublisher(string gitExecutable, IEnumerable<GitHubPublishTarget> targets)
        : this(targets, new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false },
            new GitCreateDraftBranch(gitExecutable)) { }

    // Transport injection for trusted host composition and offline conformance fixtures.
    public GitHubDraftPublisher(IEnumerable<GitHubPublishTarget> targets, HttpMessageHandler transport, ICreateDraftBranch branches)
    {
        this.targets = targets.ToDictionary(t => (t.ReviewTarget.Workspace, t.ReviewTarget.RepositoryKey));
        this.branches = branches;
        http = new(transport) { BaseAddress = new("https://api.github.com/"), Timeout = TimeSpan.FromSeconds(30),
            MaxResponseContentBufferSize = 1024 * 1024 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Orchestrix/1.0");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public void Dispose() => http.Dispose();

    public Task<bool> ReconcileExecutionAsync(CancellationToken token)
    {
        if (branches is not GitCreateDraftBranch) return Task.FromResult(true);
        return Task.FromResult(targets.Values.Select(target => target.ReviewTarget.ScratchDirectory).Distinct()
            .All(path => GitScratchScope.Reconcile(path, token)));
    }

    public Task<DraftPublishResult> LookupAsync(DraftPublicationIntent intent, Func<CancellationToken, Task<bool>> stillAuthorized,
        CancellationToken token) => PublishAsync(intent, stillAuthorized, _ => Task.FromResult(false), token, reconcileOnly: true);

    public Task<DraftPublishResult> PublishAsync(DraftPublicationIntent intent,
        Func<CancellationToken, Task<bool>> stillApproved, Func<CancellationToken, Task<bool>> claimCreate,
        CancellationToken token, bool reconcileOnly = false) =>
        PublishCoreAsync(intent, stillApproved, null, claimCreate, token, reconcileOnly, false, null);

    public Task<DraftPublishResult> ContinueAsync(DraftPublicationIntent intent, bool hasClaim,
        IReadOnlySet<DraftContinuationStage> stages, Func<CancellationToken, Task<bool>> stillApproved,
        Func<CancellationToken, Task<bool>> claimBranch,
        Func<DraftContinuationStage, CancellationToken, Task<bool>> advance, CancellationToken token) =>
        ContinueWithEffectChecksAsync(intent, hasClaim, stages, stillApproved, null, claimBranch, advance, token);

    public Task<DraftPublishResult> ContinueWithEffectChecksAsync(DraftPublicationIntent intent, bool hasClaim,
        IReadOnlySet<DraftContinuationStage> stages, Func<CancellationToken, Task<bool>> stillApproved,
        Func<CancellationToken, Task<bool>>? verifyEffect, Func<CancellationToken, Task<bool>> claimBranch,
        Func<DraftContinuationStage, CancellationToken, Task<bool>> advance, CancellationToken token) =>
        PublishCoreAsync(intent, stillApproved, verifyEffect, claimBranch, token,
            hasClaim && (!stages.Contains(DraftContinuationStage.BranchIntent) ||
                stages.Contains(DraftContinuationStage.DraftIntent)), hasClaim, advance);

    private async Task<DraftPublishResult> PublishCoreAsync(DraftPublicationIntent intent,
        Func<CancellationToken, Task<bool>> stillApproved, Func<CancellationToken, Task<bool>>? verifyEffect,
        Func<CancellationToken, Task<bool>> claimCreate,
        CancellationToken token, bool reconcileOnly, bool hasClaim,
        Func<DraftContinuationStage, CancellationToken, Task<bool>>? advance)
    {
        var m = intent.Manifest;
        var git = m.Git;
        if (m.Seal() != intent.Digest || !targets.TryGetValue((m.Workspace, git.RepositoryKey), out var configured))
            return new(DraftPublishState.Conflict);
        var target = configured.ReviewTarget;
        if (!target.Reviewers.Contains(m.Reviewer) || target.Repository != git.Repository ||
            target.RepositoryId != git.RepositoryId || target.TargetBranch != git.TargetBranch ||
            !GitCreateDraftBranch.ValidRepository(git.Repository)) return new(DraftPublishState.Conflict);
        if (!reconcileOnly && branches is GitCreateDraftBranch && !GitCreateDraftBranch.Supports(target))
            return new(DraftPublishState.Unavailable);

        var branch = "orchestrix/draft/" + intent.Digest.ToLowerInvariant();
        if (branch == git.TargetBranch) return new(DraftPublishState.Conflict);
        var root = "repos/" + git.Repository;
        var owner = git.Repository.Split('/')[0];
        var marker = "<!-- orchestrix-draft:" + intent.Digest + " -->";
        try
        {
            token.ThrowIfCancellationRequested();
            if (!await stillApproved(token) || configured.Current?.Invoke() == false) return new(DraftPublishState.Conflict);
            var credential = await configured.Credential(token);
            if (string.IsNullOrWhiteSpace(credential)) return new(DraftPublishState.Unavailable);
            if (!await stillApproved(token) || !await CurrentTarget()) return new(DraftPublishState.Conflict);
            var prior = await FindPull();
            if (prior is not null) return prior;

            if (reconcileOnly || hasClaim && !configured.BranchContinuationApproved)
                return new(DraftPublishState.Retry);

            var remote = await Ref(branch);
            if (remote is not null && remote != git.CandidateCommit)
                return new(DraftPublishState.Conflict);
            if (!await CurrentTarget() || !await stillApproved(token)) return new(DraftPublishState.Conflict);

            // An existing claim permits observing the branch. It cannot authorize a second push.
            if (hasClaim && remote is null || !hasClaim && advance is not null && remote is not null)
                return new(DraftPublishState.Retry);
            if (!hasClaim && !await claimCreate(token)) return new(DraftPublishState.Retry);
            // A claim can outlive its actor's permission. Refuse a known withdrawal before starting another outbound read.
            if (!await stillApproved(token) || configured.Current?.Invoke() == false || !await CurrentTarget())
                return new(DraftPublishState.Conflict);
            remote = await Ref(branch);
            if (!hasClaim && advance is not null && remote is not null)
                return new(DraftPublishState.Retry);
            if (remote is null)
            {
                if (hasClaim) return new(DraftPublishState.Retry);
                if (!await CurrentTarget() || !await stillApproved(token)) return new(DraftPublishState.Conflict);
                var branchCredential = target.Transport == GitBranchTransport.Ssh ? string.Empty :
                    configured.HttpsBranchCredential is { } select ? await select(token) : credential;
                if (target.Transport != GitBranchTransport.Ssh && string.IsNullOrWhiteSpace(branchCredential) ||
                    configured.Current?.Invoke() == false || !await stillApproved(token)) return new(DraftPublishState.Retry);
                if (branches is GitCreateDraftBranch gitBranch)
                    await gitBranch.CreateAuthorizedAsync(target, intent, branch, branchCredential!,
                        async ct => await (verifyEffect ?? stillApproved)(ct) && (configured.Current?.Invoke() ?? true), token);
                else
                {
                    if (verifyEffect is not null && (!await verifyEffect(token) || configured.Current?.Invoke() == false))
                        return new(DraftPublishState.Retry);
                    await branches.CreateAsync(target, intent, branch, branchCredential!, token);
                }
                if (advance is not null && !await advance(DraftContinuationStage.BranchAcknowledged, token))
                    return new(DraftPublishState.Retry);
                remote = await Ref(branch);
                if (remote is null) return new(DraftPublishState.Retry);
            }
            if (remote != git.CandidateCommit || !await CurrentTarget() || !await stillApproved(token))
                return new(DraftPublishState.Conflict);

            prior = await FindPull();
            if (prior is not null) return prior;
            if (await Ref(branch) != git.CandidateCommit || !await CurrentTarget() || !await stillApproved(token))
                return new(DraftPublishState.Conflict);
            if (advance is not null)
            {
                if (!await advance(DraftContinuationStage.BranchReconciled, token) ||
                    !await advance(DraftContinuationStage.DraftIntent, token)) return new(DraftPublishState.Retry);
                if (await Ref(branch) != git.CandidateCommit || !await CurrentTarget() || !await stillApproved(token))
                    return new(DraftPublishState.Conflict);
            }
            using var response = await Send(HttpMethod.Post, root + "/pulls", new GitHubDraftRequest(
                $"Orchestrix draft for run {m.Run:D}", branch, git.TargetBranch,
                $"Approved draft for run {m.Run:D}.\n\n{marker}", true, false));
            if (response.StatusCode == HttpStatusCode.Created)
                return ValidatePull(await Parse(response), newlyCreated: true);
            // Another caller may have won the create, or GitHub may already have accepted the request.
            var observed = await FindPull();
            return observed ?? new(response.StatusCode == HttpStatusCode.UnprocessableEntity
                ? DraftPublishState.Conflict : DraftPublishState.Retry);

            async Task<bool> CurrentTarget()
            {
                using var response = await Send(HttpMethod.Get, root);
                response.EnsureSuccessStatusCode();
                var repo = await Parse(response);
                return Id(repo) == git.RepositoryId && repo.GetProperty("full_name").GetString() == git.Repository &&
                    await Ref(git.TargetBranch) == git.BaseCommit;
            }

            async Task<string?> Ref(string name)
            {
                var path = string.Join("/", name.Split('/').Select(Uri.EscapeDataString));
                using var response = await Send(HttpMethod.Get, root + "/git/ref/heads/" + path);
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                response.EnsureSuccessStatusCode();
                var reference = await Parse(response);
                var obj = reference.GetProperty("object");
                if (reference.GetProperty("ref").GetString() != "refs/heads/" + name ||
                    obj.GetProperty("type").GetString() != "commit") throw new JsonException();
                return obj.GetProperty("sha").GetString() ?? throw new JsonException();
            }

            async Task<DraftPublishResult?> FindPull()
            {
                using var response = await Send(HttpMethod.Get, root + "/pulls?state=all&per_page=2&head=" +
                    Uri.EscapeDataString(owner + ":" + branch));
                response.EnsureSuccessStatusCode();
                var rows = await Parse(response);
                return rows.GetArrayLength() switch
                {
                    0 => null,
                    1 => ValidatePull(rows[0]),
                    _ => new(DraftPublishState.Conflict)
                };
            }

            DraftPublishResult ValidatePull(JsonElement pr, bool newlyCreated = false)
            {
                var head = pr.GetProperty("head");
                var basis = pr.GetProperty("base");
                var number = pr.GetProperty("number").GetInt32();
                var id = pr.GetProperty("id").GetInt64();
                var state = pr.GetProperty("state").GetString();
                if (number <= 0 || id <= 0 || Id(head.GetProperty("repo")) != git.RepositoryId ||
                    Id(basis.GetProperty("repo")) != git.RepositoryId || head.GetProperty("ref").GetString() != branch ||
                    head.GetProperty("sha").GetString() != git.CandidateCommit || basis.GetProperty("ref").GetString() != git.TargetBranch ||
                    basis.GetProperty("sha").GetString() != git.BaseCommit ||
                    pr.GetProperty("body").GetString()?.Split('\n').Contains(marker, StringComparer.Ordinal) != true ||
                    state is not ("open" or "closed") ||
                    (newlyCreated && (state != "open" || !pr.GetProperty("draft").GetBoolean())))
                    return new(DraftPublishState.Conflict);
                var status = state == "closed" ? "closed" : pr.GetProperty("draft").GetBoolean() ? "draft" : "ready";
                return new(DraftPublishState.Published, new(id, number, $"https://github.com/{git.Repository}/pull/{number}", status));
            }

            async Task<HttpResponseMessage> Send(HttpMethod method, string path, GitHubDraftRequest? body = null)
            {
                var authorize = method == HttpMethod.Post ? verifyEffect ?? stillApproved : stillApproved;
                if (configured.Current?.Invoke() == false || !await authorize(token) || configured.Current?.Invoke() == false)
                    throw new IOException("Publication authority changed before the repository operation.");
                using var request = new HttpRequestMessage(method, path);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
                if (body is not null) request.Content = JsonContent.Create(body, GitHubDraftJsonContext.Default.GitHubDraftRequest);
                return await http.SendAsync(request, token);
            }
            async Task<JsonElement> Parse(HttpResponseMessage response) =>
                await response.Content.ReadFromJsonAsync(GitHubDraftJsonContext.Default.JsonElement, cancellationToken: token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new(DraftPublishState.Retry); }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or KeyNotFoundException
            or InvalidOperationException or FormatException or System.ComponentModel.Win32Exception)
        {
            return new(DraftPublishState.Retry);
        }
    }

    private static string Id(JsonElement element) => element.GetProperty("id").GetInt64().ToString(CultureInfo.InvariantCulture);
}

internal sealed record GitHubDraftRequest(string title, string head, string @base, string body,
    bool draft, bool maintainer_can_modify);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(GitHubDraftRequest))]
[JsonSerializable(typeof(JsonElement))]
internal partial class GitHubDraftJsonContext : JsonSerializerContext;
