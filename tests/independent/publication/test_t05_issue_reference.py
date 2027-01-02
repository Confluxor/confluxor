"""The draft names the issue its source confirmed, never closes it, and refuses a name it does not understand."""
import pathlib
import shutil
import subprocess
import tempfile
import unittest
from xml.sax.saxutils import escape

ROOT = pathlib.Path(__file__).resolve().parents[3]


class DraftIssueReference(unittest.TestCase):
    def test_draft_refers_to_the_confirmed_issue(self):
        dotnet = shutil.which("dotnet")
        self.assertIsNotNone(dotnet, ".NET 10 SDK is required")
        with tempfile.TemporaryDirectory(prefix="confluxor-t05-issue-reference-") as temporary:
            folder = pathlib.Path(temporary).resolve()
            (folder / "Program.cs").write_text(SOURCE, encoding="utf-8")
            worker = escape(str(ROOT / "src/Confluxor.Worker/Confluxor.Worker.csproj"))
            project = folder / "IssueReference.csproj"
            project.write_text(f'''<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
<ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
<AssemblyName>Confluxor.Workflows.Tests</AssemblyName>
</PropertyGroup><ItemGroup><ProjectReference Include="{worker}" /></ItemGroup></Project>''', encoding="utf-8")
            result = subprocess.run([dotnet, "run", "--project", str(project)], cwd=ROOT,
                                    text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=180)
            print(result.stdout, end="")
            self.assertEqual(result.returncode, 0, result.stdout)
            self.assertIn("Issue reference checks: 16 passed, 0 failed.", result.stdout)


SOURCE = r'''
using System.Collections.Immutable;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

var identity = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
var manifest = new DraftReviewManifest(identity, identity, identity, identity, "revision",
    new("repo", "7", "example/project", "main", new('a', 40), new('b', 40)),
    "diff", "report", "policy", "evidence", ["unit"]);
var intent = new DraftPublicationIntent(manifest, manifest.Seal(), DateTimeOffset.UnixEpoch);
var target = new LocalGitReviewTarget(identity, "repo", "7", "example/project", "main", "/unused", [identity]);
int passed = 0, failed = 0;

await Expect("an issue of the same repository", "example/project#41", "Refs #41\n\n");
await Expect("the same repository in other letter case", "Example/Project#41", "Refs #41\n\n");
await Expect("an issue of another repository", "example/tracker#41", "Refs example/tracker#41\n\n");
await Expect("a repository whose name only starts the same", "example/project-two#41", "Refs example/project-two#41\n\n");
await Expect("work that has no issue", null, "");
await Expect("an issue together with an open finding", "example/project#41", "Refs #41\n\n", "warning: a.py: Fixes #2");
foreach (var name in new[] { "", "#41", "example#41", "example/project", "example/project#", "example/project#0", "example/project#041",
    "example/project#41#42", "example/project#41\n\nFixes #2", "Fixes example/project#2" })
    await Expect("refused: " + name.ReplaceLineEndings("|"), name, null);
Console.WriteLine($"Issue reference checks: {passed} passed, {failed} failed.");
return failed;

async Task Expect(string name, string? confirmed, string? line, params string[] findings)
{
    using var remote = new Remote(intent);
    using var publisher = new GitHubDraftPublisher([new(target, _ => Task.FromResult<string?>("synthetic"))
        { OutstandingRisks = (_, _) => Task.FromResult<ImmutableArray<string>?>([.. findings]) }], remote, remote);
    // The source confirms its issue only while the draft is being published, so it is not known before the claim.
    string? known = null;
    var result = await publisher.PublishAsync(intent with { SourceReference = () => known }, _ => Task.FromResult(true),
        _ => { known = confirmed; return Task.FromResult(true); }, default);
    var expected = line is null ? null : $"Approved draft for run {identity:D}.\n\n{line}" +
        $"{GitHubDraftPublisher.DescribeRisks([.. findings])}<!-- orchestrix-draft:{intent.Digest} -->";
    var valid = (result.State == DraftPublishState.Published) == (line is not null) && remote.Body == expected;
    if (valid) passed++; else failed++;
    Console.WriteLine($"{(valid ? "PASS" : "FAIL")} {name}: {remote.Body?.ReplaceLineEndings("|")}");
}

sealed class Remote(DraftPublicationIntent intent) : HttpMessageHandler, ICreateDraftBranch
{
    public string? Body;
    private readonly string branch = "orchestrix/draft/" + intent.Digest.ToLowerInvariant();
    public Task CreateAsync(LocalGitReviewTarget target, string candidate, string name, string credential, CancellationToken token) =>
        throw new Exception("The fixture branch already exists");
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var git = intent.Manifest.Git;
        var path = request.RequestUri!.AbsolutePath;
        JsonObject Repo() => new() { ["id"] = 7 };
        JsonNode payload;
        var status = HttpStatusCode.OK;
        if (request.Method == HttpMethod.Post)
        {
            Body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!["body"]!.GetValue<string>();
            status = HttpStatusCode.Created;
            payload = new JsonObject { ["id"] = 17, ["number"] = 3, ["state"] = "open", ["draft"] = true, ["body"] = Body,
                ["head"] = new JsonObject { ["repo"] = Repo(), ["ref"] = branch, ["sha"] = git.CandidateCommit },
                ["base"] = new JsonObject { ["repo"] = Repo(), ["ref"] = "main", ["sha"] = git.BaseCommit } };
        }
        else if (path == "/repos/example/project")
            payload = new JsonObject { ["id"] = 7, ["full_name"] = "example/project" };
        else if (path.EndsWith("/pulls")) payload = new JsonArray();
        else
        {
            var name = path.EndsWith("/main") ? "main" : branch;
            payload = new JsonObject { ["ref"] = "refs/heads/" + name, ["object"] = new JsonObject
                { ["type"] = "commit", ["sha"] = name == "main" ? git.BaseCommit : git.CandidateCommit } };
        }
        return new(status) { Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json") };
    }
}
'''

if __name__ == "__main__":
    unittest.main()
