using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Workflows;

/// <summary>Trusted publisher configuration. Supply a repository-scoped service credential at use time.</summary>
public sealed record GitHubPublishTarget(LocalGitReviewTarget ReviewTarget, Func<CancellationToken, Task<string?>> Credential)
{
    // A deployment must control who can mutate the approved branch and draft namespace.
    internal Func<bool>? Current { get; init; }
    internal Func<CancellationToken, Task<string?>>? HttpsBranchCredential { get; init; }
    internal GitHubDraftBranchSource? BranchSource { get; init; }
    // The outstanding risks of exactly the approved candidate; null when they cannot be proven.
    internal Func<DraftPublicationIntent, CancellationToken, Task<ImmutableArray<string>?>>? OutstandingRisks { get; init; }
    public bool BranchContinuationApproved { get; init; }
}

/// <summary>Hold one verified bare source until the supplied branch operation returns.</summary>
internal delegate Task<bool> GitHubDraftBranchSource(DraftPublicationIntent intent,
    Func<CancellationToken, Task<bool>> stillAuthorized, Func<string, CancellationToken, Task<bool>> use,
    CancellationToken token);

/// <summary>Trusted transport seam for a writer that checks authorization at launch.</summary>
internal interface IEffectCheckedDraftBranchWriter : ICreateDraftBranch
{
    Task CreateAuthorizedAsync(LocalGitReviewTarget target, DraftPublicationIntent intent, string branch,
        string credential, Func<CancellationToken, Task<bool>> authorizeLaunch, CancellationToken token);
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
        : this(targets, transport, branches, new("https://api.github.com/")) { }

    internal GitHubDraftPublisher(IEnumerable<GitHubPublishTarget> targets, HttpMessageHandler transport,
        ICreateDraftBranch branches, Uri apiOrigin)
    {
        this.targets = targets.ToDictionary(t => (t.ReviewTarget.Workspace, t.ReviewTarget.RepositoryKey));
        this.branches = branches;
        http = new(transport) { BaseAddress = apiOrigin, Timeout = Timeout.InfiniteTimeSpan,
            MaxResponseContentBufferSize = 1024 * 1024 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Confluxor/1.0");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public void Dispose() => http.Dispose();

    /// <summary>Reviewer text is quoted in a code block that it cannot close, so it renders no link, mention or markup.</summary>
    internal static string DescribeRisks(ImmutableArray<string> risks)
    {
        if (risks.IsDefaultOrEmpty) return "";
        const int width = 100;
        var text = new StringBuilder();
        for (var index = 0; index < risks.Length; index++)
        {
            var line = $"{index + 1}.";
            foreach (var word in risks[index].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Length + 1 + word.Length > width && line.Trim().Length > 0)
                {
                    text.Append(line).Append('\n');
                    line = "  ";
                }
                line += " " + word;
            }
            text.Append(line).Append('\n');
        }
        var quoted = text.ToString();
        var fence = "~~~";
        while (quoted.Contains(fence, StringComparison.Ordinal)) fence += "~";
        var opening = risks.Any(risk => risk.StartsWith("error:", StringComparison.Ordinal))
            ? "This candidate passed the required checks, but the independent review found errors that are still open. All open findings:"
            : "The independent review accepted this candidate with these open findings:";
        return $"{opening}\n\n{fence}text\n{quoted}{fence}\n\n";
    }

    /// <summary>Links the draft to its imported issue. A closing keyword would close the issue on merge, so none is used.</summary>
    private static string DescribeSource(string? issue, string repository) => issue is null ? "" :
        $"Refs {(issue.StartsWith(repository + "#", StringComparison.OrdinalIgnoreCase) ? issue[repository.Length..] : issue)}\n\n";

    private static bool ValidIssue(string issue) => issue.Split('#') is [var repository, var number] &&
        GitCreateDraftBranch.ValidRepository(repository) &&
        number is [>= '1' and <= '9', ..] && number.All(char.IsAsciiDigit);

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
        PublishCoreAsync(intent, stillApproved, null, claimCreate, token, reconcileOnly, false, false, null);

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
                stages.Contains(DraftContinuationStage.DraftIntent)), hasClaim,
            mayCreateMissingBranch: intent.ExecutionPolicy is not null && branches is GitCreateDraftBranch &&
                stages.Contains(DraftContinuationStage.BranchIntent) &&
                !stages.Contains(DraftContinuationStage.BranchAcknowledged) &&
                !stages.Contains(DraftContinuationStage.BranchReconciled),
            advance);

    private async Task<DraftPublishResult> PublishCoreAsync(DraftPublicationIntent intent,
        Func<CancellationToken, Task<bool>> stillApproved, Func<CancellationToken, Task<bool>>? verifyEffect,
        Func<CancellationToken, Task<bool>> claimCreate,
        CancellationToken token, bool reconcileOnly, bool hasClaim, bool mayCreateMissingBranch,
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
        if (!reconcileOnly && (branches is GitCreateDraftBranch && !GitCreateDraftBranch.Supports(target) ||
            configured.BranchSource is not null &&
            (verifyEffect is null || advance is null || !GitCreateDraftBranch.Supports(target) ||
             branches is not (GitCreateDraftBranch or IEffectCheckedDraftBranchWriter) ||
             target.Transport == GitBranchTransport.Https &&
                (configured.HttpsBranchCredential is null || target.HttpsPublicKeyPin is null))))
            return new(DraftPublishState.Unavailable);

        var branch = "orchestrix/draft/" + intent.Digest.ToLowerInvariant();
        if (branch == git.TargetBranch) return new(DraftPublishState.Conflict);
        var root = "repos/" + git.Repository;
        var owner = git.Repository.Split('/')[0];
        // New tree-bound manifests use the same canonical digest spelling in
        // the branch and marker. Legacy claims keep their original marker.
        var markerDigest = git.CandidateTree is null ? intent.Digest : intent.Digest.ToLowerInvariant();
        var marker = "<!-- orchestrix-draft:" + markerDigest + " -->";
        var caller = token;
        var policy = intent.ExecutionPolicy;
        var baseAdvanced = false;
        string? observedBase = null;
        using var branchBudget = policy is not null && !reconcileOnly ? CancellationTokenSource.CreateLinkedTokenSource(caller) : null;
        using var draftBudget = policy is not null ? CancellationTokenSource.CreateLinkedTokenSource(caller) : null;
        if (branchBudget is not null)
        {
            branchBudget.CancelAfter(TimeSpan.FromSeconds(policy!.Stage(BuildStage.PushBranch).StartToCloseSeconds));
            token = branchBudget.Token;
        }
        else UseDraftBudget();

        try
        {
            token.ThrowIfCancellationRequested();
            if (!await stillApproved(token) || configured.Current?.Invoke() == false) return new(DraftPublishState.Conflict);
            var credential = await configured.Credential(token);
            if (string.IsNullOrWhiteSpace(credential)) return new(DraftPublishState.Unavailable);
            if (!await stillApproved(token) ||
                !(reconcileOnly && configured.BranchSource is not null ? await CurrentRepository() : await CurrentTarget()))
                return Conflict();
            var prior = await FindPull();
            if (prior is not null) return prior;

            if (reconcileOnly || hasClaim && !configured.BranchContinuationApproved)
                return new(DraftPublishState.Retry);

            // The draft must state the findings that its approval covers, so nothing is created without them.
            var risks = ImmutableArray<string>.Empty;
            if (configured.OutstandingRisks is { } readRisks)
            {
                if (await readRisks(intent, token) is not { } read) return new(DraftPublishState.Unavailable);
                risks = read;
            }
            var remote = await Ref(branch);
            if (remote is not null && remote != git.CandidateCommit)
                return new(DraftPublishState.Conflict);
            if (!await CurrentTarget() || !await stillApproved(token)) return Conflict();

            // A typed Build may resume a branch intent before acknowledgement.
            // The native writer atomically creates only a missing ref at the approved SHA.
            if (hasClaim && remote is null && !mayCreateMissingBranch || !hasClaim && advance is not null && remote is not null)
                return new(DraftPublishState.Retry);
            if (!hasClaim && !await claimCreate(token)) return new(DraftPublishState.Retry);
            // A claim can outlive its actor's permission. Refuse a known withdrawal before starting another outbound read.
            if (!await stillApproved(token) || configured.Current?.Invoke() == false || !await CurrentTarget())
                return Conflict();
            remote = await Ref(branch);
            if (!hasClaim && advance is not null && remote is not null)
                return new(DraftPublishState.Retry);
            if (remote is null)
            {
                if (hasClaim && !mayCreateMissingBranch) return new(DraftPublishState.Retry);
                if (!await CurrentTarget() || !await stillApproved(token)) return Conflict();
                if (configured.BranchSource is { } lease)
                {
                    if (!await PushLeasedBranch(lease)) return baseAdvanced ? Conflict() : new(DraftPublishState.Retry);
                }
                else
                {
                    var branchCredential = target.Transport == GitBranchTransport.Ssh ? string.Empty :
                        configured.HttpsBranchCredential is { } select ? await select(token) : credential;
                    if (target.Transport != GitBranchTransport.Ssh && string.IsNullOrWhiteSpace(branchCredential) ||
                        configured.Current?.Invoke() == false || !await stillApproved(token)) return new(DraftPublishState.Retry);
                    if (branches is GitCreateDraftBranch or IEffectCheckedDraftBranchWriter)
                        await PushAuthorizedAsync(target, branchCredential!,
                            async ct => await (verifyEffect ?? stillApproved)(ct) && (configured.Current?.Invoke() ?? true), token);
                    else
                    {
                        if (verifyEffect is not null && (!await verifyEffect(token) || configured.Current?.Invoke() == false))
                            return new(DraftPublishState.Retry);
                        await branches.CreateAsync(target, intent, branch, branchCredential!, token);
                    }
                }
                if (advance is not null && !await advance(DraftContinuationStage.BranchAcknowledged, token))
                    return new(DraftPublishState.Retry);
                remote = await Ref(branch);
                if (remote is null) return new(DraftPublishState.Retry);
            }
            if (remote != git.CandidateCommit || !await CurrentTarget() || !await stillApproved(token))
                return Conflict();

            prior = await FindPull();
            if (prior is not null) return prior;
            if (await Ref(branch) != git.CandidateCommit || !await CurrentTarget() || !await stillApproved(token))
                return Conflict();
            if (advance is not null)
            {
                if (!await advance(DraftContinuationStage.BranchReconciled, token)) return new(DraftPublishState.Retry);
                UseDraftBudget();
                if (!await advance(DraftContinuationStage.DraftIntent, token)) return new(DraftPublishState.Retry);
                if (await Ref(branch) != git.CandidateCommit || !await CurrentTarget() || !await stillApproved(token))
                    return Conflict();
            }
            // The name goes into the draft as plain text, so nothing but a repository and a number may pass.
            var issue = intent.SourceReference?.Invoke();
            if (issue is not null && !ValidIssue(issue)) return Conflict();
            using var response = await Send(HttpMethod.Post, root + "/pulls", new GitHubDraftRequest(
                $"Confluxor draft for run {m.Run:D}", branch, git.TargetBranch,
                $"Approved draft for run {m.Run:D}.\n\n{DescribeSource(issue, git.Repository)}{DescribeRisks(risks)}{marker}", true, false));
            if (response.StatusCode == HttpStatusCode.Created)
                return ValidatePull(await Parse(response), newlyCreated: true);
            // Another caller may have won the create, or GitHub may already have accepted the request.
            var observed = await FindPull();
            return observed ?? new(response.StatusCode == HttpStatusCode.UnprocessableEntity
                ? DraftPublishState.Conflict : DraftPublishState.Retry);

            async Task<bool> PushLeasedBranch(GitHubDraftBranchSource lease)
            {
                var active = 1;
                var invoked = 0;
                var acknowledged = 0;
                try
                {
                    return await LeaseCurrent(token) && await lease(intent, LeaseCurrent, Use, token) &&
                        Volatile.Read(ref acknowledged) == 1;
                }
                finally { Volatile.Write(ref active, 0); }

                async Task<bool> LeaseCurrent(CancellationToken ct) =>
                    Volatile.Read(ref active) == 1 && !token.IsCancellationRequested && !ct.IsCancellationRequested &&
                    configured.Current?.Invoke() != false && await stillApproved(ct) &&
                    !token.IsCancellationRequested && !ct.IsCancellationRequested && configured.Current?.Invoke() != false;

                async Task<bool> Use(string source, CancellationToken leaseToken)
                {
                    if (Interlocked.CompareExchange(ref invoked, 1, 0) != 0 || !Path.IsPathFullyQualified(source) ||
                        source.Any(char.IsControl) || Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)) != source)
                        return false;
                    using var boundary = OperatingSystem.IsWindows() ? (IDisposable)WindowsManagementStorage.HoldPrivateDirectory(source) :
                        PosixPrivateStorage.OpenDirectory(source);
                    using var effect = CancellationTokenSource.CreateLinkedTokenSource(token, leaseToken);
                    var ct = effect.Token;
                    if (!await LeaseCurrent(ct) || !await CurrentTarget(ct)) return false;
                    var branchCredential = target.Transport == GitBranchTransport.Ssh ? string.Empty :
                        await configured.HttpsBranchCredential!(ct);
                    if (target.Transport != GitBranchTransport.Ssh && string.IsNullOrWhiteSpace(branchCredential) || !await LeaseCurrent(ct))
                        return false;
                    var leasedTarget = target with { Directory = source, ReviewedObjectDirectory = null };
                    var launchAttempted = 0;
                    var launchAuthorized = false;
                    await PushAuthorizedAsync(leasedTarget, branchCredential!, AtLaunch, ct);
                    if (!launchAuthorized) return false;
                    Volatile.Write(ref acknowledged, 1);
                    return true;

                    async Task<bool> AtLaunch(CancellationToken launchToken)
                    {
                        if (Interlocked.CompareExchange(ref launchAttempted, 1, 0) != 0) return false;
                        launchAuthorized = await LeaseCurrent(launchToken) && await verifyEffect!(launchToken) &&
                            await CurrentTarget(launchToken) && await LeaseCurrent(launchToken);
                        return launchAuthorized;
                    }
                }
            }

            Task PushAuthorizedAsync(LocalGitReviewTarget source, string branchCredential,
                Func<CancellationToken, Task<bool>> authorizeLaunch, CancellationToken ct) => branches switch
            {
                GitCreateDraftBranch gitBranch => gitBranch.CreateAuthorizedAsync(source, intent, branch, branchCredential, authorizeLaunch, ct),
                IEffectCheckedDraftBranchWriter effectChecked =>
                    effectChecked.CreateAuthorizedAsync(source, intent, branch, branchCredential, authorizeLaunch, ct),
                _ => throw new InvalidOperationException("The Git writer cannot verify current launch authority.")
            };

            async Task<bool> CurrentTarget(CancellationToken? effectToken = null)
            {
                if (!await CurrentRepository(effectToken)) return false;
                var tip = await Ref(git.TargetBranch, effectToken);
                if (tip == git.BaseCommit) return true;
                if (tip is not null && (tip.Length != git.BaseCommit.Length || !tip.All(char.IsAsciiHexDigitLower)))
                    throw new JsonException("The repository returned an invalid target commit.");
                baseAdvanced = true;
                observedBase = tip;
                return false;
            }

            async Task<bool> CurrentRepository(CancellationToken? effectToken = null)
            {
                using var response = await Send(HttpMethod.Get, root, effectToken: effectToken);
                response.EnsureSuccessStatusCode();
                var repo = await Parse(response, effectToken);
                return Id(repo) == git.RepositoryId && repo.GetProperty("full_name").GetString() == git.Repository;
            }

            async Task<string?> Ref(string name, CancellationToken? effectToken = null)
            {
                var path = string.Join("/", name.Split('/').Select(Uri.EscapeDataString));
                using var response = await Send(HttpMethod.Get, root + "/git/ref/heads/" + path, effectToken: effectToken);
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                response.EnsureSuccessStatusCode();
                var reference = await Parse(response, effectToken);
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

            async Task<HttpResponseMessage> Send(HttpMethod method, string path, GitHubDraftRequest? body = null,
                CancellationToken? effectToken = null)
            {
                var ct = effectToken ?? token;
                var authorize = method == HttpMethod.Post ? verifyEffect ?? stillApproved : stillApproved;
                if (configured.Current?.Invoke() == false || !await authorize(ct) || configured.Current?.Invoke() == false)
                    throw new IOException("Publication authority changed before the repository operation.");
                using var request = new HttpRequestMessage(method, path);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
                if (body is not null)
                {
                    request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body, GitHubDraftJsonContext.Default.GitHubDraftRequest));
                    request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                }
                using var legacyTimeout = policy is null ? CancellationTokenSource.CreateLinkedTokenSource(ct) : null;
                legacyTimeout?.CancelAfter(TimeSpan.FromSeconds(30));
                return await http.SendAsync(request, legacyTimeout?.Token ?? ct);
            }
            async Task<JsonElement> Parse(HttpResponseMessage response, CancellationToken? effectToken = null) =>
                await response.Content.ReadFromJsonAsync(GitHubDraftJsonContext.Default.JsonElement, cancellationToken: effectToken ?? token);
        }
        catch (OperationCanceledException) when (!caller.IsCancellationRequested) { return new(DraftPublishState.Retry); }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or KeyNotFoundException
            or InvalidOperationException or FormatException or System.ComponentModel.Win32Exception)
        {
            return baseAdvanced ? Conflict() : new(DraftPublishState.Retry);
        }

        DraftPublishResult Conflict() => new(DraftPublishState.Conflict)
        {
            BuildReason = policy is not null && baseAdvanced ? BuildReasonCode.BaseAdvanced : null,
            ObservedBaseCommit = policy is not null && baseAdvanced ? observedBase : null
        };

        void UseDraftBudget()
        {
            if (draftBudget is null) return;
            draftBudget.CancelAfter(TimeSpan.FromSeconds(policy!.Stage(BuildStage.CreateDraft).StartToCloseSeconds));
            token = draftBudget.Token;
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
