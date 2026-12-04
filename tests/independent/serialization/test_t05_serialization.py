"""Independent T05 wire compatibility checks. No protected runner changes.

The --reference mode is an isolated historical reflection oracle. Normal verification
uses fixed historical JSON vectors with reflection serialization disabled. This is
JIT execution with the SDK AOT analyzers, not a native AOT publication test.
"""
import pathlib
import shutil
import subprocess
import sys
import tempfile
import unittest
from xml.sax.saxutils import escape

ROOT = pathlib.Path(__file__).resolve().parents[3]


def run_fixture(arguments=()):
    dotnet = shutil.which("dotnet")
    if dotnet is None:
        raise RuntimeError(".NET 10 SDK is required")
    with tempfile.TemporaryDirectory(prefix="orchestrix-t05-serialization-") as directory:
        directory = pathlib.Path(directory).resolve()
        source = directory / "Compatibility.cs"
        source.write_text("\n".join(line for line in SOURCE.splitlines()
            if not line.startswith(("#!", "#:"))), encoding="utf-8")
        project = pathlib.Path(directory) / "Compatibility.csproj"
        worker = escape(str(ROOT / "src/Orchestrix.Worker/Orchestrix.Worker.csproj"))
        project.write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
<ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
<PublishAot>true</PublishAot><JsonSerializerIsReflectionEnabledByDefault>false</JsonSerializerIsReflectionEnabledByDefault>
</PropertyGroup><ItemGroup><ProjectReference Include="{worker}" /></ItemGroup></Project>""", encoding="utf-8")
        return subprocess.run([dotnet, "run", "--project", str(project), "--",
            *(arguments or [str(pathlib.Path(directory) / "vectors")])],
            cwd=ROOT, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)



class SerializationCompatibility(unittest.TestCase):
    def test_historical_wire_contracts(self):
        result = run_fixture()
        print(result.stdout, end="")
        self.assertEqual(result.returncode, 0, result.stdout)
        self.assertIn("Tests passed: 26; failed: 0; skipped: 0", result.stdout)


SOURCE = r'''
#!/usr/bin/env dotnet
#:project __WORKER_PROJECT__
#:property JsonSerializerIsReflectionEnabledByDefault=false

using System.Collections.Immutable;
using System.Reflection;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;
using Orchestrix.Persistence.PostgreSql;

// Only --reference uses explicit reflection metadata, in an isolated historical oracle process.
// Production and the verification process retain reflection-disabled defaults.
var reference = args.Contains("--reference");
var folder = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal)) ?? Path.Combine(Path.GetTempPath(), "t05-vectors-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
var id = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
const string special = "quote\" slash\\ <>&+' é 😀\n\t";
var m = new DraftReviewManifest(id, Guid.Empty, id, id, special,
    new(special, "7", "example/project", "main", new('a', 40), new('b', 40)),
    "diff", "report", "policy", special, ["z", "A", special]);
var c = new EngineeringCandidate(id, special, ImmutableDictionary<string, string>.Empty.Add("repo", "base"),
    ["z.cs", special], "diff", [new("z", null), new("a", 1), new("A", 0), new("A", 2)], [special, "risk"]);
var intent = new DraftPublicationIntent(m, "digest", new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
var action = new EngineeringWorkflowAction(WorkflowMode.Build, special, ExecutionMode.PureInference,
    Set("z", "A"), [new(ManagedToolOperation.ReadRepositoryText, special)], Set("z", "A"), 32, true, false)
    { BuildInputDigest = "digest", Egress = Set(special) };
var step = new EngineeringWorkflowStep(new(1, special, "build", WorkflowMode.Build, [], []),
    Set("z", "A"), action.Tools, Set(special), [ToolIsolationGuarantee.BlocksAllToolExecution], 64, 1.25m, Set("z", "A"))
    { AllowedEgress = Set(special) };
object Manifest(DraftReviewManifest value) => new {
    Version = 1, Action = "approve-draft-publication", value.Workspace, value.Task, value.Run, value.Reviewer,
    value.TaskRevision, value.Git.RepositoryKey, value.Git.RepositoryId, value.Git.Repository, value.Git.TargetBranch,
    value.Git.BaseCommit, value.Git.CandidateCommit, value.DiffDigest, value.ReportDigest, value.PolicyDigest,
    value.AcceptedEvidence, value.RequiredChecks };
object Report(EngineeringCandidate value) => new { value.ChangedFiles,
    Checks = value.Checks.OrderBy(check => check.Name, StringComparer.Ordinal), value.OutstandingRisks };
object Policy() => new {
    Version = 1, step.Inputs.FormatVersion, step.Inputs.DefinitionRevision, step.Inputs.Step, step.Inputs.Mode,
    Repositories = step.Repositories.Order(StringComparer.Ordinal),
    Tools = step.Tools.OrderBy(t => t.Operation).ThenBy(t => t.Path, StringComparer.Ordinal),
    InferenceRecipients = step.InferenceRecipients.Order(StringComparer.Ordinal), Isolation = step.Isolation.Order(),
    Egress = step.AllowedEgress.Order(StringComparer.Ordinal), step.MaximumOutputTokens, step.MaximumAllowanceUsd,
    Checks = step.RequiredChecks.Order(StringComparer.Ordinal), Action = new {
        action.Mode, action.Provider, action.ExecutionMode, action.OutputTokens, action.Edits, action.Publishes,
        action.BuildInputDigest, Repositories = action.Repositories.Order(StringComparer.Ordinal),
        Tools = action.Tools.OrderBy(t => t.Operation).ThenBy(t => t.Path, StringComparer.Ordinal),
        Checks = action.Checks.Order(StringComparer.Ordinal), Egress = action.Egress.Order(StringComparer.Ordinal) } };
var scheduling = new object[] { intent, new DraftPublicationEvent("digest", new(7, 3, "https://example.invalid", "draft")),
    new DraftPublicationEvent("digest", null),
    ImmutableArray.Create(new ResourceQuantity(new(ResourceKind.OutputTokens), 1.25m)),
    ImmutableArray.Create(new ResourceObservation(new(ResourceKind.OutputTokens), null)),
    new MemberCreditEvent(id, id, id, new(id, MemberCreditChange.TopUp, 1.25m, special), intent.ApprovedAt),
    new WorkSourceState(new(new(id, id, special), special, TimeSpan.FromMinutes(1), [id]), new(), [], [], []),
    new ClarificationEvent(id, id, 1, ClarificationEventKind.Opened, intent.ApprovedAt, null,
        new(step.Inputs, new(new("workspace", "task", special), id, id, []), special, []), []) };
if (reference)
{
    var options = new JsonSerializerOptions { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
    Save("manifest", Manifest(m)); Save("report", Report(c)); Save("policy", Policy()); Save("candidate", c);
    Save("empty-manifest", Manifest(m with { RequiredChecks = [] }));
    Save("empty-report", Report(c with { ChangedFiles = [], Checks = [], OutstandingRisks = [] }));
    for (var i = 0; i < scheduling.Length; i++) Save("persisted-" + i, scheduling[i]);
    return;
    void Save(string name, object value) => File.WriteAllBytes(Path.Combine(folder, name + ".json"),
        JsonSerializer.SerializeToUtf8Bytes(value, value.GetType(), options));
}
foreach (var (name, json) in HistoricalVectors.Json)
    File.WriteAllText(Path.Combine(folder, name + ".json"), json, new UTF8Encoding(false));
if (JsonSerializer.IsReflectionEnabledByDefault) throw new Exception("Reflection default unexpectedly enabled");
var count = 0;
Check(Hash(Expected("manifest")) == "6343D5295A92E60E3888B1C0C115BBE56BDEDED83DBDE3BC68252A4014C3204E", "fixed historical manifest vector");
Check(Hash(Expected("report")) == "4E6BF2CC11476B23D0F8FD7FB34C447ECCF8B79548BFBE01BF42ACBD6D636815", "fixed historical report vector");
void Check(bool ok, string label) { if (!ok) throw new Exception(label); count++; Console.WriteLine("PASS " + label); }
byte[] Expected(string name) => File.ReadAllBytes(Path.Combine(folder, name + ".json"));
string Hash(byte[] value) => Convert.ToHexString(SHA256.HashData(value));
var core = typeof(DraftReviewManifest).Assembly;
var workflow = Context(Type.GetType("Orchestrix.Core.Workflows.WorkflowJsonContext, Orchestrix.Core")!);
// Decode historical bytes into the actual production DTO and re-encode with its generated metadata.
void Bytes(string name, JsonTypeInfo info)
{
    var expected = Expected(name);
    var value = JsonSerializer.Deserialize(expected, info);
    Check(JsonSerializer.SerializeToUtf8Bytes(value, info).SequenceEqual(expected), name + " exact bytes");
}
Bytes("manifest", workflow.GetTypeInfo(Type.GetType("Orchestrix.Core.Workflows.DraftManifestV1, Orchestrix.Core")!)!);
Bytes("report", workflow.GetTypeInfo(Type.GetType("Orchestrix.Core.Workflows.DraftReportV1, Orchestrix.Core")!)!);
Bytes("policy", workflow.GetTypeInfo(Type.GetType("Orchestrix.Core.Workflows.WorkflowPolicyV1, Orchestrix.Core")!)!);
Check(m.Seal() == Hash(Expected("manifest")), "manifest SHA256 " + m.Seal());
Check(m with { RequiredChecks = [] } is var empty && empty.Seal() == Hash(Expected("empty-manifest")), "empty manifest digest");
var report = typeof(DraftReviewManifest).GetMethod("Report", BindingFlags.Static | BindingFlags.NonPublic)!;
Check((string)report.Invoke(null, [c])! == Hash(Expected("report")), "report SHA256 " + Hash(Expected("report")));
Check(new ReviewedBuild(c, ReadOnlyMemory<byte>.Empty).ReportDigest ==
    "4E6BF2CC11476B23D0F8FD7FB34C447ECCF8B79548BFBE01BF42ACBD6D636815", "public review report digest preserves fixed v1 vector");
Check((string)report.Invoke(null, [c with { ChangedFiles = [], Checks = [], OutstandingRisks = [] }])! ==
    Hash(Expected("empty-report")), "empty report digest");
Check((string)typeof(EngineeringWorkflowStep).GetMethod("Bind", BindingFlags.Instance | BindingFlags.NonPublic)!
    .Invoke(step, [action])! == Hash(Expected("policy")), "policy digest");
var persisted = (JsonSerializerContext)typeof(PostgreSqlOrchestrationPersistence)
    .GetField("SchedulingTypes", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
for (var i = 0; i < scheduling.Length; i++) Bytes("persisted-" + i, persisted.GetTypeInfo(scheduling[i].GetType())!);
Check(persisted.Options.MaxDepth == 8 && persisted.Options.UnmappedMemberHandling == JsonUnmappedMemberHandling.Disallow,
    "persisted strict options retained");
try { JsonSerializer.Deserialize("{\"Unknown\":1}", persisted.GetTypeInfo(typeof(DraftPublicationIntent))!);
    throw new Exception("unknown member accepted"); } catch (JsonException) { count++; Console.WriteLine("PASS unknown member rejected"); }
var candidateContext = Context(Type.GetType("Orchestrix.Worker.Workflows.CandidateJsonContext, Orchestrix.Worker")!);
Bytes("candidate", candidateContext.GetTypeInfo(typeof(EngineeringCandidate))!);
if (!OperatingSystem.IsWindows() && (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()))
{
    var path = Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : Path.GetTempPath(), "t05-json-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    try {
        var store = new FileEngineeringCandidateStore(path);
        var referenceKey = await store.StageAsync(c, default);
        Check(referenceKey == "t04-candidate:" + Hash(Expected("candidate")), "candidate reference preserved");
        Check(File.ReadAllBytes(Path.Combine(path, referenceKey[14..] + ".json")).SequenceEqual(Expected("candidate")),
            "candidate staged bytes");
        var snapshot = new SchedulingSnapshot([], [new(new(id, "fixture", "task", null, "ref", "v1",
            ExecutionFunding.Local, [], intent.ApprovedAt), ScheduledState.Completed, intent.ApprovedAt, null, 1, 1)], [],
            [new(new(id, id, true, [], referenceKey), intent.ApprovedAt)]);
        var restored = await store.ReadAcceptedAsync(snapshot, id, default);
        Check(restored?.Run == c.Run && restored.TaskRevision == c.TaskRevision && restored.Checks.SequenceEqual(c.Checks),
            "candidate accepted readback");
    } finally { Directory.Delete(path, true); }
}
var publishedManifest = m with { Git = m.Git with { RepositoryKey = "repo" } };
var publication = new DraftPublicationIntent(publishedManifest, publishedManifest.Seal(), intent.ApprovedAt);
var remote = new SerializationRemote(publication);
using (var publisher = new GitHubDraftPublisher([new(new(id, "repo", "7", "example/project", "main", "/unused", [id]),
    _ => Task.FromResult<string?>("synthetic"))], remote, remote))
{
    var result = await publisher.PublishAsync(publication, _ => Task.FromResult(true), _ => Task.FromResult(true), default);
    Check(result.State == DraftPublishState.Published && result.PullRequest?.Id == 17 && remote.Posts == 1,
        "publisher typed request and response without reflection");
}
Console.WriteLine($"Tests passed: {count}; failed: 0; skipped: 0");
static ImmutableHashSet<string> Set(params string[] values) => values.ToImmutableHashSet(StringComparer.Ordinal);
static JsonSerializerContext Context([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type type) =>
    (JsonSerializerContext)type.GetProperty("Default")!.GetValue(null)!;

sealed class SerializationRemote(DraftPublicationIntent intent) : HttpMessageHandler, ICreateDraftBranch
{
    public int Posts;
    private readonly string branch = "orchestrix/draft/" + intent.Digest.ToLowerInvariant();
    public Task CreateAsync(LocalGitReviewTarget target, string candidate, string name, string credential, CancellationToken token) =>
        throw new Exception("Existing fixture branch must not be pushed");
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri!.Host != "api.github.com" || request.Headers.Authorization?.Parameter != "synthetic")
            throw new Exception("Credential boundary changed");
        var git = intent.Manifest.Git;
        JsonNode result;
        var status = HttpStatusCode.OK;
        JsonObject Repo() => new() { ["id"] = 7 };
        if (request.Method == HttpMethod.Post)
        {
            Posts++;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var root = body.RootElement;
            if (root.EnumerateObject().Count() != 6 || root.GetProperty("title").GetString() != $"Orchestrix draft for run {intent.Manifest.Run:D}" ||
                root.GetProperty("head").GetString() != branch || root.GetProperty("base").GetString() != "main" ||
                root.GetProperty("body").GetString() != $"Approved draft for run {intent.Manifest.Run:D}.\n\n<!-- orchestrix-draft:{intent.Digest} -->" ||
                !root.GetProperty("draft").GetBoolean() || root.GetProperty("maintainer_can_modify").GetBoolean())
                throw new Exception("Request contract changed");
            result = new JsonObject { ["id"] = 17, ["number"] = 3, ["state"] = "open", ["draft"] = true,
                ["head"] = new JsonObject { ["repo"] = Repo(), ["ref"] = branch, ["sha"] = git.CandidateCommit },
                ["base"] = new JsonObject { ["repo"] = Repo(), ["ref"] = "main", ["sha"] = git.BaseCommit },
                ["body"] = "<!-- orchestrix-draft:" + intent.Digest + " -->" };
            status = HttpStatusCode.Created;
        }
        else if (request.RequestUri.AbsolutePath.EndsWith("/pulls")) result = new JsonArray();
        else if (request.RequestUri.AbsolutePath == "/repos/example/project")
            result = new JsonObject { ["id"] = 7, ["full_name"] = "example/project" };
        else
        {
            var name = request.RequestUri.AbsolutePath.EndsWith("/main") ? "main" : branch;
            result = new JsonObject { ["ref"] = "refs/heads/" + name,
                ["object"] = new JsonObject { ["type"] = "commit", ["sha"] = name == "main" ? git.BaseCommit : git.CandidateCommit } };
        }
        return new(status) { Content = new StringContent(result.ToJsonString(), Encoding.UTF8, "application/json") };
    }
}

static class HistoricalVectors
{
    internal static readonly Dictionary<string, string> Json = new()
    {
        ["candidate"] = """
{"Run":"01234567-89ab-cdef-0123-456789abcdef","TaskRevision":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t","BaseRevisions":{"repo":"base"},"ChangedFiles":["z.cs","quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t"],"DiffDigest":"diff","Checks":[{"Name":"z","ExitCode":null,"Outcome":2},{"Name":"a","ExitCode":1,"Outcome":1},{"Name":"A","ExitCode":0,"Outcome":0},{"Name":"A","ExitCode":2,"Outcome":1}],"OutstandingRisks":["quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t","risk"]}
""",
        ["empty-manifest"] = """
{"Version":1,"Action":"approve-draft-publication","Workspace":"01234567-89ab-cdef-0123-456789abcdef","Task":"00000000-0000-0000-0000-000000000000","Run":"01234567-89ab-cdef-0123-456789abcdef","Reviewer":"01234567-89ab-cdef-0123-456789abcdef","TaskRevision":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t","RepositoryKey":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t","RepositoryId":"7","Repository":"example/project","TargetBranch":"main","BaseCommit":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","CandidateCommit":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","DiffDigest":"diff","ReportDigest":"report","PolicyDigest":"policy","AcceptedEvidence":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t","RequiredChecks":[]}
""",
        ["empty-report"] = """
{"ChangedFiles":[],"Checks":[],"OutstandingRisks":[]}
""",
        ["manifest"] = """
{"Version":1,"Action":"approve-draft-publication","Workspace":"01234567-89ab-cdef-0123-456789abcdef","Task":"00000000-0000-0000-0000-000000000000","Run":"01234567-89ab-cdef-0123-456789abcdef","Reviewer":"01234567-89ab-cdef-0123-456789abcdef","TaskRevision":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t","RepositoryKey":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t","RepositoryId":"7","Repository":"example/project","TargetBranch":"main","BaseCommit":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","CandidateCommit":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","DiffDigest":"diff","ReportDigest":"report","PolicyDigest":"policy","AcceptedEvidence":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t","RequiredChecks":["z","A","quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t"]}
""",
        ["persisted-0"] = """
{"Manifest":{"Workspace":"01234567-89ab-cdef-0123-456789abcdef","Task":"00000000-0000-0000-0000-000000000000","Run":"01234567-89ab-cdef-0123-456789abcdef","Reviewer":"01234567-89ab-cdef-0123-456789abcdef","TaskRevision":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t","Git":{"RepositoryKey":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t","RepositoryId":"7","Repository":"example/project","TargetBranch":"main","BaseCommit":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","CandidateCommit":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"},"DiffDigest":"diff","ReportDigest":"report","PolicyDigest":"policy","AcceptedEvidence":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t","RequiredChecks":["z","A","quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t"]},"Digest":"digest","ApprovedAt":"2026-01-02T03:04:05+00:00"}
""",
        ["persisted-1"] = """
{"Digest":"digest","Receipt":{"Id":7,"Number":3,"Url":"https://example.invalid","Status":"draft"}}
""",
        ["persisted-2"] = """
{"Digest":"digest","Receipt":null}
""",
        ["persisted-3"] = """
[{"Resource":{"Kind":5,"Currency":null,"QuotaWindow":null},"Amount":1.25}]
""",
        ["persisted-4"] = """
[{"Resource":{"Kind":5,"Currency":null,"QuotaWindow":null},"Amount":null}]
""",
        ["persisted-5"] = """
{"Workspace":"01234567-89ab-cdef-0123-456789abcdef","Member":"01234567-89ab-cdef-0123-456789abcdef","Actor":"01234567-89ab-cdef-0123-456789abcdef","Command":{"Operation":"01234567-89ab-cdef-0123-456789abcdef","Change":1,"Usd":1.25,"Reason":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t"},"RecordedAt":"2026-01-02T03:04:05+00:00"}
""",
        ["persisted-6"] = """
{"Registration":{"Key":{"Workspace":"01234567-89ab-cdef-0123-456789abcdef","Connection":"01234567-89ab-cdef-0123-456789abcdef","Container":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t"},"Binding":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t","Freshness":"00:01:00","Readers":["01234567-89ab-cdef-0123-456789abcdef"]},"Checkpoint":{"Version":0,"Cycle":0,"Cursor":null,"StartedAt":null,"FreshUntil":null,"RetryAt":null,"Availability":1,"Watermark":null,"ScanSince":null},"Tasks":[],"Mappings":[],"History":[],"MappingVersion":0,"Enabled":true}
""",
        ["persisted-7"] = """
{"Id":"01234567-89ab-cdef-0123-456789abcdef","JobId":"01234567-89ab-cdef-0123-456789abcdef","Version":1,"Kind":0,"RecordedAt":"2026-01-02T03:04:05+00:00","Actor":null,"Inputs":{"Definition":{"FormatVersion":1,"DefinitionRevision":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t","Step":"build","Mode":1,"Boundaries":[],"Requirements":[]},"Authority":{"Scope":{"Workspace":"workspace","Task":"task","Revision":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t"},"Requester":"01234567-89ab-cdef-0123-456789abcdef","Owner":"01234567-89ab-cdef-0123-456789abcdef","Delegates":[]},"Checkpoint":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t","Evidence":[],"UsageQuote":null,"MembershipRevision":null,"EngineeringPolicyDigest":null},"Gaps":[],"ReplacementRevision":null}
""",
        ["policy"] = """
{"Version":1,"FormatVersion":1,"DefinitionRevision":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t","Step":"build","Mode":1,"Repositories":["A","z"],"Tools":[{"Operation":1,"Path":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t"}],"InferenceRecipients":["quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t"],"Isolation":[2],"Egress":["quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t"],"MaximumOutputTokens":64,"MaximumAllowanceUsd":1.25,"Checks":["A","z"],"Action":{"Mode":1,"Provider":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t","ExecutionMode":1,"OutputTokens":32,"Edits":true,"Publishes":false,"BuildInputDigest":"digest","Repositories":["A","z"],"Tools":[{"Operation":1,"Path":"quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t"}],"Checks":["A","z"],"Egress":["quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t"]}}
""",
        ["report"] = """
{"ChangedFiles":["z.cs","quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t"],"Checks":[{"Name":"A","ExitCode":0,"Outcome":0},{"Name":"A","ExitCode":2,"Outcome":1},{"Name":"a","ExitCode":1,"Outcome":1},{"Name":"z","ExitCode":null,"Outcome":2}],"OutstandingRisks":["quote\u0022 slash\\ \u003C\u003E\u0026\u002B\u0027 \u00E9 \uD83D\uDE00\n\t","risk"]}
""",
    };
}
'''

if __name__ == '__main__':
    if len(sys.argv) == 3 and sys.argv[1] == '--reference':
        result = run_fixture(['--reference', str(pathlib.Path(sys.argv[2]).resolve())])
        print(result.stdout, end='')
        sys.exit(result.returncode)
    unittest.main()
