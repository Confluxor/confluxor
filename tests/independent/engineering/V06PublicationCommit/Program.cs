using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.Management;
using Orchestrix.Worker.Workflows;
using Orchestrix.Worker.WorkSources;

if (args is not [var path, var state] || !Path.IsPathFullyQualified(path) || !Path.IsPathFullyQualified(state))
    return 2;

using var document = JsonDocument.Parse(File.ReadAllBytes(path));
var settings = document.RootElement;
var config = settings.GetProperty("draftTarget");
var target = new LocalGitReviewTarget(settings.GetProperty("workspace").GetGuid(), settings.GetProperty("repository").GetString()!,
    config.GetProperty("repositoryId").GetString()!, config.GetProperty("repository").GetString()!,
    config.GetProperty("targetBranch").GetString()!, settings.GetProperty("bareRepository").GetString()!,
    config.GetProperty("reviewers").EnumerateArray().Select(value => value.GetGuid()).ToImmutableHashSet());
var baseCommit = settings.GetProperty("baseRevision").GetString()!;
// Load the protected synthetic recipient without running its entry point or modifying its fixture.
var fixture = Assembly.Load("SyntheticPilot").GetType("SyntheticDraftTransport", true)!;
using var remote = (HttpMessageHandler)Activator.CreateInstance(fixture, target,
    baseCommit, state, settings.GetProperty("jsonCheckExpected").GetString()!)!;
using var sourceTransport = new HttpClient(remote, disposeHandler: false);
var repository = target.Repository.Split('/');
var source = new GitHubIssueSource(sourceTransport, new AuthenticationHeaderValue("Bearer", "fixture-read-only"),
    TimeProvider.System, repository[0], repository[1], target.RepositoryId);
var registration = new WorkSourceRegistration(new(target.Workspace, settings.GetProperty("connection").GetGuid(),
    settings.GetProperty("container").GetString()!), "{\"Kind\":\"github\"}", TimeSpan.FromHours(1), target.Reviewers.ToImmutableArray());
Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_WORK_SOURCES", null);
return await ManagementHost.RunAsync(workSources: [new(registration, source)], rehearsalPublisher: () =>
{
    var endpoint = new ConfirmingDraftEndpoint(remote, (ICreateDraftBranch)remote, state, target, baseCommit);
    return new GitHubDraftPublisher([new(target, _ => Task.FromResult<string?>("fixture-publication"))], endpoint, endpoint);
});

sealed class ConfirmingDraftEndpoint(HttpMessageHandler fixture, ICreateDraftBranch branch, string state, LocalGitReviewTarget target, string baseCommit)
    : HttpMessageHandler, ICreateDraftBranch
{
    private readonly HttpMessageInvoker synthetic = new(fixture, disposeHandler: false);
    private readonly string calls = Path.Combine(state, "mutation-attempts");

    public Task CreateAsync(LocalGitReviewTarget target, string commit, string name, string credential, CancellationToken token)
    {
        File.AppendAllText(calls, "branch\n");
        return branch.CreateAsync(target, commit, name, credential, token);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.Method != HttpMethod.Post || request.RequestUri?.AbsolutePath != "/repos/" + target.Repository + "/pulls")
            return await synthetic.SendAsync(request, token);

        using var intent = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(token));
        var proposed = intent.RootElement;
        var head = proposed.GetProperty("head").GetString()!;
        var basis = proposed.GetProperty("base").GetString();
        var body = proposed.GetProperty("body").GetString();
        if (basis != target.TargetBranch || !proposed.GetProperty("draft").GetBoolean())
            throw new InvalidOperationException("Unexpected synthetic draft intent.");
        File.AppendAllText(calls, "draft\n");
        try
        {
            return await synthetic.SendAsync(request, token);
        }
        catch (HttpRequestException error) when (error.Message == "Synthetic acknowledgement lost.")
        {
            var owner = target.Repository.Split('/')[0];
            var lookupUri = new Uri(request.RequestUri, request.RequestUri.AbsolutePath +
                "?state=all&per_page=2&head=" + Uri.EscapeDataString(owner + ":" + head));
            using var lookup = new HttpRequestMessage(HttpMethod.Get, lookupUri);
            lookup.Headers.Authorization = request.Headers.Authorization;
            using var response = await synthetic.SendAsync(lookup, token);
            response.EnsureSuccessStatusCode();
            using var payload = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
            var confirmed = payload.RootElement.EnumerateArray().Single();
            using var branchRecord = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(state, "branch.json"), token));
            var branch = branchRecord.RootElement;
            var confirmedHead = confirmed.GetProperty("head");
            var confirmedBase = confirmed.GetProperty("base");
            var repositoryId = long.Parse(target.RepositoryId, System.Globalization.CultureInfo.InvariantCulture);
            if (branch.GetProperty("Name").GetString() != head ||
                confirmedHead.GetProperty("ref").GetString() != head ||
                confirmedHead.GetProperty("sha").GetString() != branch.GetProperty("Commit").GetString() ||
                confirmedBase.GetProperty("ref").GetString() != basis ||
                confirmedBase.GetProperty("sha").GetString() != baseCommit ||
                confirmedHead.GetProperty("repo").GetProperty("id").GetInt64() != repositoryId ||
                confirmedBase.GetProperty("repo").GetProperty("id").GetInt64() != repositoryId ||
                confirmed.GetProperty("body").GetString() != body ||
                confirmed.GetProperty("state").GetString() != "open" ||
                !confirmed.GetProperty("draft").GetBoolean() ||
                confirmed.GetProperty("id").GetInt64() <= 0 || confirmed.GetProperty("number").GetInt32() <= 0)
                throw new InvalidOperationException("Synthetic lookup did not confirm the exact draft.");
            return new(HttpStatusCode.Created)
            {
                Content = new StringContent(confirmed.GetRawText(), System.Text.Encoding.UTF8, "application/json")
            };
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) synthetic.Dispose();
        base.Dispose(disposing);
    }
}
