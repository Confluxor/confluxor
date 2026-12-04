"""Synthetic checks for the publication claim fence and draft creation response."""
import pathlib
import shutil
import subprocess
import tempfile
import unittest
from xml.sax.saxutils import escape

ROOT = pathlib.Path(__file__).resolve().parents[3]


class PublicationBoundaries(unittest.TestCase):
    def test_publication_boundaries(self):
        dotnet = shutil.which("dotnet")
        self.assertIsNotNone(dotnet, ".NET 10 SDK is required")
        with tempfile.TemporaryDirectory(prefix="orchestrix-t05-boundaries-") as temporary:
            folder = pathlib.Path(temporary).resolve()
            (folder / "Program.cs").write_text(SOURCE, encoding="utf-8")
            worker = escape(str(ROOT / "src/Orchestrix.Worker/Orchestrix.Worker.csproj"))
            project = folder / "Boundaries.csproj"
            project.write_text(f'''<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
<ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><PublishAot>true</PublishAot>
<JsonSerializerIsReflectionEnabledByDefault>false</JsonSerializerIsReflectionEnabledByDefault>
</PropertyGroup><ItemGroup><ProjectReference Include="{worker}" /></ItemGroup></Project>''', encoding="utf-8")
            result = subprocess.run([dotnet, "run", "--project", str(project)], cwd=ROOT,
                                    text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=180)
            print(result.stdout, end="")
            self.assertEqual(result.returncode, 0, result.stdout)
            self.assertIn("Publication boundary checks: 9 passed, 0 failed, 0 skipped.", result.stdout)


SOURCE = r'''
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

if (JsonSerializer.IsReflectionEnabledByDefault) throw new Exception("Reflection must be disabled");
var identity = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
var manifest = new DraftReviewManifest(identity, identity, identity, identity, "revision",
    new("repo", "7", "example/project", "main", new('a', 40), new('b', 40)),
    "diff", "report", "policy", "evidence", ["unit"]);
var intent = new DraftPublicationIntent(manifest, manifest.Seal(), DateTimeOffset.UnixEpoch);
var target = new LocalGitReviewTarget(identity, "repo", "7", "example/project", "main", "/unused", [identity]);
var checks = 0;
foreach (var change in new[] { "base", "candidate", "repository", "authority" })
{
    using var remote = new Remote(intent);
    using var publisher = Publisher(remote);
    var claims = 0;
    var result = await publisher.PublishAsync(intent, _ => Task.FromResult(remote.Approved), _ =>
    {
        claims++;
        switch (change)
        {
            case "base": remote.Base = new('c', 40); break;
            case "candidate": remote.Candidate = new('c', 40); break;
            case "repository": remote.RepositoryId = 8; break;
            case "authority": remote.Approved = false; break;
        }
        return Task.FromResult(true);
    }, default);
    Check(result.State == DraftPublishState.Conflict && result.PullRequest is null && claims == 1 && remote.Posts == 0,
        "claim wait rechecks " + change);
}
foreach (var state in new[] { "open-draft", "open-ready", "closed" })
{
    using var remote = new Remote(intent) { ReturnedState = state };
    using var publisher = Publisher(remote);
    var result = await publisher.PublishAsync(intent, _ => Task.FromResult(true), _ => Task.FromResult(true), default);
    Check(remote.Posts == 1 && (state == "open-draft"
        ? result.State == DraftPublishState.Published && result.PullRequest is { Status: "draft" }
        : result.State == DraftPublishState.Conflict && result.PullRequest is null), "201 requires open draft: " + state);
}
using (var remote = new Remote(intent) { ReturnedState = "closed", Visible = true })
using (var publisher = Publisher(remote))
{
    var result = await publisher.PublishAsync(intent, _ => Task.FromResult(true),
        _ => throw new Exception("Reconciliation cannot claim another create"), default, reconcileOnly: true);
    Check(remote.Posts == 0 && result.State == DraftPublishState.Published && result.PullRequest is { Status: "closed" },
        "closed draft is reconciled without mutation");
}
using (var remote = new Remote(intent))
using (var publisher = Publisher(remote))
{
    var result = await publisher.PublishAsync(intent, _ => Task.FromResult(true),
        _ => throw new Exception("Missing PR must not reset the claim"), default, reconcileOnly: true);
    Check(remote.Posts == 0 && result.State == DraftPublishState.Retry && result.PullRequest is null,
        "claim without external PR stays unresolved without mutation");
}
Console.WriteLine($"Publication boundary checks: {checks} passed, 0 failed, 0 skipped.");
GitHubDraftPublisher Publisher(Remote remote) => new([new(target, _ => Task.FromResult<string?>("synthetic"))], remote, remote);
void Check(bool valid, string name)
{
    if (!valid) throw new Exception(name);
    checks++;
    Console.WriteLine("PASS " + name);
}

sealed class Remote(DraftPublicationIntent intent) : HttpMessageHandler, ICreateDraftBranch
{
    public bool Approved = true, Visible;
    public string Base = intent.Manifest.Git.BaseCommit;
    public string Candidate = intent.Manifest.Git.CandidateCommit;
    public int RepositoryId = 7, Posts;
    public string ReturnedState = "open-draft";
    private readonly string branch = "orchestrix/draft/" + intent.Digest.ToLowerInvariant();
    public Task CreateAsync(LocalGitReviewTarget target, string candidate, string name, string credential, CancellationToken token) =>
        throw new Exception("Fixture branch already exists; transport must not write it");
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (request.RequestUri!.Host != "api.github.com" || request.Headers.Authorization?.Parameter != "synthetic")
            throw new Exception("Unexpected destination or credential");
        JsonNode payload;
        var status = HttpStatusCode.OK;
        if (request.Method == HttpMethod.Post)
        {
            if (request.RequestUri.AbsolutePath != "/repos/example/project/pulls") throw new Exception("Unexpected mutation");
            Posts++;
            status = HttpStatusCode.Created;
            payload = Pull();
        }
        else if (request.RequestUri.AbsolutePath == "/repos/example/project")
            payload = new JsonObject { ["id"] = RepositoryId, ["full_name"] = "example/project" };
        else if (request.RequestUri.AbsolutePath.EndsWith("/pulls"))
            payload = Visible ? new JsonArray(Pull()) : new JsonArray();
        else
        {
            var name = request.RequestUri.AbsolutePath.EndsWith("/main") ? "main" : branch;
            payload = new JsonObject { ["ref"] = "refs/heads/" + name,
                ["object"] = new JsonObject { ["type"] = "commit", ["sha"] = name == "main" ? Base : Candidate } };
        }
        return Task.FromResult(new HttpResponseMessage(status)
            { Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json") });
    }
    private JsonObject Pull() => new()
    {
        ["id"] = 17, ["number"] = 3, ["state"] = ReturnedState == "closed" ? "closed" : "open",
        ["draft"] = ReturnedState == "open-draft",
        ["head"] = new JsonObject { ["repo"] = new JsonObject { ["id"] = 7 }, ["ref"] = branch, ["sha"] = intent.Manifest.Git.CandidateCommit },
        ["base"] = new JsonObject { ["repo"] = new JsonObject { ["id"] = 7 }, ["ref"] = "main", ["sha"] = intent.Manifest.Git.BaseCommit },
        ["body"] = "<!-- orchestrix-draft:" + intent.Digest + " -->"
    };
}
'''

if __name__ == "__main__":
    unittest.main()
