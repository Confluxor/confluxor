using System.Collections.Immutable;
using System.Net;
using System.Text;
using System.Text.Json;
using Orchestrix.Worker.Management;
using Orchestrix.Worker.Workflows;

if (args is not [var path, var state] || !Path.IsPathFullyQualified(path) || !Path.IsPathFullyQualified(state))
    return 2;
using var document = JsonDocument.Parse(File.ReadAllBytes(path));
var settings = document.RootElement;
var config = settings.GetProperty("draftTarget");
var target = new LocalGitReviewTarget(settings.GetProperty("workspace").GetGuid(), settings.GetProperty("repository").GetString()!,
    config.GetProperty("repositoryId").GetString()!, config.GetProperty("repository").GetString()!,
    config.GetProperty("targetBranch").GetString()!, settings.GetProperty("bareRepository").GetString()!,
    config.GetProperty("reviewers").EnumerateArray().Select(value => value.GetGuid()).ToImmutableHashSet());
var remote = new SyntheticDraftTransport(target, settings.GetProperty("baseRevision").GetString()!, state);
return await ManagementHost.RunAsync(rehearsalPublisher: () =>
    new GitHubDraftPublisher([new(target, _ => Task.FromResult<string?>("fixture-only"))], remote, remote));

sealed class SyntheticDraftTransport(LocalGitReviewTarget target, string baseCommit, string state)
    : HttpMessageHandler, ICreateDraftBranch
{
    private string BranchFile => Path.Combine(state, "branch.json");
    private string PullFile => Path.Combine(state, "pull.json");

    private sealed record Branch(string Name, string Commit);

    public Task CreateAsync(LocalGitReviewTarget selected, string commit, string name, string credential, CancellationToken token)
    {
        if (selected != target || credential != "fixture-only" || !name.StartsWith("orchestrix/draft/") ||
            commit.Length != 40 || !commit.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException("Unqualified synthetic branch.");
        WriteOnce(BranchFile, new Branch(name, commit));
        return Task.CompletedTask;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var uri = request.RequestUri!;
        var path = "/repos/" + target.Repository;
        if (uri.Host != "api.github.com" || request.Headers.Authorization?.Parameter != "fixture-only")
            throw new InvalidOperationException("Unexpected synthetic recipient.");
        var branch = File.Exists(BranchFile) ? JsonSerializer.Deserialize<Branch>(await File.ReadAllBytesAsync(BranchFile, token)) : null;
        var current = uri.AbsolutePath;
        var id = long.Parse(target.RepositoryId, System.Globalization.CultureInfo.InvariantCulture);
        if (current == path + "/pulls" && request.Method == HttpMethod.Post && branch is not null)
        {
            using var post = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(token));
            var body = post.RootElement;
            if (!body.GetProperty("draft").GetBoolean() || body.GetProperty("head").GetString() != branch.Name ||
                body.GetProperty("base").GetString() != target.TargetBranch)
                throw new InvalidOperationException("Unexpected draft effect.");
            WriteOnce(PullFile, new[] { new
            {
                id = 17, number = 3, state = "open", draft = true,
                head = new { repo = new { id }, @ref = branch.Name, sha = branch.Commit },
                @base = new { repo = new { id }, @ref = target.TargetBranch, sha = baseCommit },
                body = body.GetProperty("body").GetString(),
            } });
            throw new HttpRequestException("Synthetic acknowledgement lost.");
        }
        if (request.Method != HttpMethod.Get) throw new InvalidOperationException("Unexpected synthetic method.");
        if (current == path) return Reply(new { id, full_name = target.Repository });
        if (current == path + "/pulls")
            return new(HttpStatusCode.OK) { Content = new StringContent(
                File.Exists(PullFile) ? await File.ReadAllTextAsync(PullFile, token) : "[]", Encoding.UTF8, "application/json") };
        var prefix = path + "/git/ref/heads/";
        if (!current.StartsWith(prefix, StringComparison.Ordinal)) throw new InvalidOperationException("Unexpected synthetic path.");
        var name = current[prefix.Length..];
        var commit = name == target.TargetBranch ? baseCommit : name == branch?.Name ? branch.Commit : null;
        return commit is null ? new(HttpStatusCode.NotFound) :
            Reply(new { @ref = "refs/heads/" + name, @object = new { type = "commit", sha = commit } });
    }

    private static void WriteOnce<T>(string path, T value)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, value);
        stream.Flush(flushToDisk: true);
    }

    private static HttpResponseMessage Reply<T>(T value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}
