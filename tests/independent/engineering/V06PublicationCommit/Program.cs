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
// Load the protected synthetic recipient without running its entry point or modifying its fixture.
var fixture = Assembly.Load("SyntheticPilot").GetType("SyntheticDraftTransport", true)!;
using var remote = (HttpMessageHandler)Activator.CreateInstance(fixture, target,
    settings.GetProperty("baseRevision").GetString()!, state, settings.GetProperty("jsonCheckExpected").GetString()!)!;
using var sourceTransport = new HttpClient(remote, disposeHandler: false);
var repository = target.Repository.Split('/');
var source = new GitHubIssueSource(sourceTransport, new AuthenticationHeaderValue("Bearer", "fixture-read-only"),
    TimeProvider.System, repository[0], repository[1], target.RepositoryId);
var registration = new WorkSourceRegistration(new(target.Workspace, settings.GetProperty("connection").GetGuid(),
    settings.GetProperty("container").GetString()!), "{\"Kind\":\"github\"}", TimeSpan.FromHours(1), target.Reviewers.ToImmutableArray());
Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_WORK_SOURCES", null);
return await ManagementHost.RunAsync(workSources: [new(registration, source)], rehearsalPublisher: () =>
{
    var endpoint = new ConfirmingDraftEndpoint(remote, (ICreateDraftBranch)remote, state, target.Repository);
    return new GitHubDraftPublisher([new(target, _ => Task.FromResult<string?>("fixture-publication"))], endpoint, endpoint);
});

sealed class ConfirmingDraftEndpoint(HttpMessageHandler fixture, ICreateDraftBranch branch, string state, string repository)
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
        if (request.Method != HttpMethod.Post || request.RequestUri?.AbsolutePath != "/repos/" + repository + "/pulls")
            return await synthetic.SendAsync(request, token);

        File.AppendAllText(calls, "draft\n");
        try
        {
            return await synthetic.SendAsync(request, token);
        }
        catch (HttpRequestException error) when (error.Message == "Synthetic acknowledgement lost.")
        {
            using var lookup = new HttpRequestMessage(HttpMethod.Get, request.RequestUri);
            lookup.Headers.Authorization = request.Headers.Authorization;
            using var response = await synthetic.SendAsync(lookup, token);
            response.EnsureSuccessStatusCode();
            using var payload = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
            var confirmed = payload.RootElement.EnumerateArray().Single();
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
