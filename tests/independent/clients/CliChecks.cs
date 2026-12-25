using System.Net;
using System.Text;
using System.Text.Json;
using Confluxor.Cli;

var checks = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception(name); checks++; }
var w = Guid.Parse("11111111-1111-4111-8111-111111111111");
var t = Guid.Parse("22222222-2222-4222-8222-222222222222");
var r = Guid.Parse("33333333-3333-4333-8333-333333333333");
using var handler = new Handler();
using var http = new HttpClient(handler);
using var output = new StringWriter();
var client = new EngineerClient(http, new("https://management.example/"), output);
// Synthetic credential generated at runtime; never printed or checked into fixtures.
var credential = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
client.SignIn(credential);
Check(await client.SelectWorkspaceAsync(w), "workspace membership validation");
Check(await client.ExecuteAsync(["task", "list"], true, true) == 0 && handler.Paths.Last() == $"/api/v1/workspaces/{w}/backlog", "task route");
using (var response = JsonDocument.Parse(output.ToString())) Check(response.RootElement.GetProperty("version").GetInt32() == 1, "stable JSON envelope");
output.GetStringBuilder().Clear();
{
    var owner = Guid.Parse("44444444-4444-4444-8444-444444444444");
    var deputy = Guid.Parse("55555555-5555-4555-8555-555555555555");
    HttpMethod? assignMethod = null; var assignBody = false;
    handler.BeforeResponse = (request, _) => { assignMethod = request.Method; assignBody = request.Content is not null; return Task.CompletedTask; };
    handler.Reply = _ => (204, "");
    var assignmentPath = $"/api/v1/workspaces/{w}/backlog/{t}/assignment";
    Check(await client.ExecuteAsync(["task", "assign", t.ToString(), "21:0", owner.ToString()], true, true) == 0 &&
        handler.Paths.Last() == assignmentPath && handler.LastQuery == $"?revision=21%3A0&owner={owner}" &&
        assignMethod == HttpMethod.Put && !assignBody, "task assignment binds the owner to an exact backlog revision without a body");
    Check(await client.ExecuteAsync(["task", "assign", t.ToString(), "22:3", owner.ToString(), deputy.ToString()], true, true) == 0 &&
        handler.LastQuery == $"?revision=22%3A3&owner={owner}&delegatePrincipal={deputy}", "task assignment with a delegate");
    Check(await client.ExecuteAsync(["task", "assign", t.ToString(), "23:3", "none"], true, true) == 0 &&
        handler.LastQuery == "?revision=23%3A3", "task assignment clear");
    var assignRequests = handler.Paths.Count;
    foreach (var invalid in new[] {
        new[] { "task", "assign", t.ToString(), "21", owner.ToString() },
        ["task", "assign", t.ToString(), "21:0:1", owner.ToString()],
        ["task", "assign", t.ToString(), "-1:0", owner.ToString()],
        ["task", "assign", "not-a-task", "21:0", owner.ToString()],
        ["task", "assign", t.ToString(), "21:0", "owner"],
        ["task", "assign", t.ToString(), "21:0", "none", deputy.ToString()],
        ["task", "assign", t.ToString(), "21:0", owner.ToString(), owner.ToString()],
        ["task", "assign", t.ToString(), "21:0", owner.ToString(), deputy.ToString(), deputy.ToString()],
        ["task", "assign", t.ToString(), "21:0"] })
        Check(await client.ExecuteAsync(invalid, true, true) == 2 && handler.Paths.Count == assignRequests,
            "invalid task assignment sends nothing: " + string.Join(' ', invalid[3..]));
    handler.Reply = _ => (409, "{}");
    Check(await client.ExecuteAsync(["task", "assign", t.ToString(), "21:0", owner.ToString()], true, true) == 4,
        "stale backlog revision is a conflict");
    handler.BeforeResponse = null;
    handler.Reply = _ => (200, "{}");
    output.GetStringBuilder().Clear();
}
var before = handler.Paths.Count;
Check(await client.ExecuteAsync(["candidate", "approve", t.ToString(), r.ToString()], true, true) == 5 && handler.Paths.Count == before, "machine approval has no request");
Check(await client.ExecuteAsync(["run", "start", t.ToString(), r.ToString(), "Build", "--poll", "3"], true, true) == 2 && handler.Paths.Count == before, "mutations not retried");
handler.Reply = _ => (202, "{\"state\":\"WaitingForInput\"}");
Check(await client.ExecuteAsync(["run", "start", t.ToString(), r.ToString(), "Build"], true, true) == 3, "waiting exit");
handler.Reply = _ => (409, "secret payload must not print");
Check(await client.ExecuteAsync(["assist", "continue", t.ToString(), r.ToString()], true, true) == 4 && !output.ToString().Contains("secret payload"), "conflict and redaction");
handler.Reply = _ => (200, "{}");
Check(await client.ExecuteAsync(["run", "show", t.ToString(), r.ToString(), "--poll", "21"], true, true) == 2, "poll limit");
Check(await client.ExecuteAsync(["run", "graph", t.ToString(), r.ToString()], true, true) == 0 &&
    handler.Paths.Last() == $"/api/v1/workspaces/{w}/backlog/{t}/runs/{r}/graph", "workspace-scoped graph");
foreach (var view in new[] { "execution", "financial", "self-financial", "quality", "providers" })
    Check(await client.ExecuteAsync(["observe", view, "2026-11-28", "2026-12-05"], true, true) == 0 &&
        handler.Paths.Last() == $"/api/v1/workspaces/{w}/observability/{view}" &&
        handler.LastQuery == "?from=2026-11-28&until=2026-12-05", "observable dashboard window " + view);
before = handler.Paths.Count;
Check(await client.ExecuteAsync(["observe", "financial", "2025-01-01", "2026-12-05"], true, true) == 2 &&
    handler.Paths.Count == before, "overlarge observability window rejected locally");
Check(await client.ExecuteAsync(["observe", "run", t.ToString(), r.ToString(), "50"], true, true) == 0 &&
    handler.Paths.Last() == $"/api/v1/workspaces/{w}/observability/tasks/{t}/runs/{r}" &&
    handler.LastQuery == "?after=50", "exact run event cursor forwarded");
Check(await client.ExecuteAsync(["observe", "incident", t.ToString()], true, true) == 0 &&
    handler.Paths.Last().EndsWith($"/incidents/{t}/history"), "incident history route");
before = handler.Paths.Count;
Check(await client.ExecuteAsync(["observe", "ack", t.ToString(), "1", "--poll", "2"], true, true) == 2 &&
    handler.Paths.Count == before, "ack cannot poll");
var digest = new string('A',64);
var reportDigest = new string('B',64);
var diffDigest = new string('C',64);
var reviewJson = $$$$"""{"evidence":{"run":"{{{{r}}}}","taskRevision":"v1","diffDigest":"{{{{diffDigest}}}}","baseRevisions":{"repo":"base"}},"reportDigest":"{{{{reportDigest}}}}"}""";
var manifestJson = $$$$"""{"digest":"{{{{digest}}}}","manifest":{"workspace":"{{{{w}}}}","task":"{{{{t}}}}","run":"{{{{r}}}}","taskRevision":"v1","diffDigest":"{{{{diffDigest}}}}","reportDigest":"{{{{reportDigest}}}}","git":{"repositoryKey":"repo","baseCommit":"base"}}}""";
handler.Reply = request => request.Method != HttpMethod.Get ? (202, "{}") :
    (200, request.RequestUri!.AbsolutePath.EndsWith("/review") ? reviewJson : manifestJson);
before = handler.Paths.Count;
Check(await client.ExecuteAsync(["candidate", "approve", t.ToString(), r.ToString()], false, true, _ => Task.FromResult<string?>("yes")) == 4 && handler.Paths.Count == before + 2, "exact digest required");
Check(await client.ExecuteAsync(["candidate", "approve", t.ToString(), r.ToString()], false, true, _ => Task.FromResult<string?>(digest)) == 3 && handler.Paths.Last().EndsWith(digest+"/approve"), "interactive exact approval");
handler.Reply = request => (200, request.RequestUri!.AbsolutePath.EndsWith("/review") ? reviewJson : manifestJson.Replace("v1", "v2"));
before = handler.Paths.Count;
Check(await client.ExecuteAsync(["candidate", "approve", t.ToString(), r.ToString()], false, true, _ => throw new Exception("No stale prompt")) == 4 && handler.Paths.Count == before + 2, "review manifest stale mismatch");
handler.Reply = _ => (200, "{}");
Check(await client.ExecuteAsync(["candidate", "approve", t.ToString(), r.ToString()], false, true, _ => throw new Exception("No incomplete prompt")) == 4, "incomplete binding fails closed");
handler.Reply = _ => (200, "{\"echo\":\""+credential+"\"}");
Check(await client.ExecuteAsync(["balance"], true, true) == 2 && !output.ToString().Contains(credential), "credential never rendered");
handler.Reply = _ => (200, "{\"state\":\"Rejected\"}");
Check(await client.ExecuteAsync(["run", "show", t.ToString(), r.ToString()], true, true) == 2, "failed run nonzero");
handler.Reply = _ => (200, "{\"stale\":true}");
Check(await client.ExecuteAsync(["run", "show", t.ToString(), r.ToString()], true, true) == 4, "stale run conflict");
handler.Reply = _ => (200, "{}");
foreach (var command in new[] { new[] {"run","continue",t.ToString(),r.ToString()}, new[] {"run","history",t.ToString()}, new[] {"run","history",t.ToString(),r.ToString()}, new[] {"questions","list"}, new[] {"balance"}, new[] {"usage","2026-12-01T00:00:00Z","2026-12-04T00:00:00Z"}, new[] {"candidate","show",t.ToString(),r.ToString()}, new[] {"candidate","manifest",t.ToString(),r.ToString()}, new[] {"candidate","publish",t.ToString(),r.ToString(),digest} })
    Check(await client.ExecuteAsync(command, true, true) == 0, "engineer command mapping");
Check(await client.ExecuteAsync(["candidate", "reconcile", t.ToString(), r.ToString(), digest], true, true) == 0 &&
    handler.Paths.Last().EndsWith(digest + "/reconcile"), "recover only the named prior claim");
var answerFile = Path.GetTempFileName();
try
{
    await File.WriteAllTextAsync(answerFile, "{\"version\":1,\"scope\":{\"workspace\":\"" + w + "\",\"task\":\"" + t + "\",\"revision\":\"v1\"},\"values\":{\"expected\":\"synthetic answer\"}}");
    Check(await client.ExecuteAsync(["questions", "answer", r.ToString(), answerFile], true, true) == 0 && handler.Paths.Last().EndsWith("/clarification/answer"), "explicit scoped answer");
    await File.WriteAllTextAsync(answerFile, "{\"version\":1,\"scope\":{\"workspace\":\"" + Guid.NewGuid() + "\"},\"values\":{}}");
    before = handler.Paths.Count;
    Check(await client.ExecuteAsync(["questions", "answer", r.ToString(), answerFile], true, true) == 2 && handler.Paths.Count == before, "answer workspace mismatch denied");
}
finally { File.Delete(answerFile); }
handler.Reply = _ => (401, "");
Check(await client.ExecuteAsync(["balance"], true, true) == 5 && !client.IsSignedIn && client.Workspace == Guid.Empty, "revocation clears session");
client.SignIn(credential); handler.Reply = _ => (200, "{}"); await client.SelectWorkspaceAsync(w);
handler.Reply = _ => (404, "");
Check(!await client.SelectWorkspaceAsync(Guid.NewGuid()) && client.Workspace == Guid.Empty, "failed switch clears previous workspace");
handler.Reply = _ => (200, "{}"); await client.SelectWorkspaceAsync(w);
await client.ExecuteAsync(["logout"], false, true);
Check(!client.IsSignedIn && client.Workspace == Guid.Empty, "logout clears session");
Check(!EngineerClient.ValidOrigin(new("http://management.example/")) && !EngineerClient.ValidOrigin(new("https://user:password@management.example/")), "secure origin required");
client.SignIn(credential); handler.Reply = _ => (200, "{}"); await client.SelectWorkspaceAsync(w);
Check(await client.ExecuteAsync(["task", "list", "--after", t.ToString(), "--limit", "20"], true, true) == 0 && handler.LastQuery.Contains("after=") && handler.LastQuery.Contains("limit=20"), "pagination forwarded");
Check(await client.ExecuteAsync(["questions", "list", "--limit", "101"], true, true) == 2, "pagination bounded");
handler.During = () => client.Logout();
Check(await client.ExecuteAsync(["balance"], true, true) != 0 && !client.IsSignedIn, "logout fences inflight response");
handler.During = null; client.SignIn(credential); await client.SelectWorkspaceAsync(w);
handler.During = () => client.Logout();
Check(!await client.SelectWorkspaceAsync(Guid.NewGuid()) && client.Workspace == Guid.Empty, "selection cannot revive logout");
handler.During = null; client.SignIn(credential); handler.Reply = _ => (200, "{}"); await client.SelectWorkspaceAsync(w);
handler.Reply = _ => (200, "{\"bad\\u001b[31mkey\":[\"value\"],\"empty\\u001bkey\":[]}");
output.GetStringBuilder().Clear();
Check(await client.ExecuteAsync(["balance"], true, false) == 0 && !output.ToString().Contains('\u001b'), "table keys cannot emit terminal controls");
Console.WriteLine($"CLI checks: {checks} passed; 0 failed.");

var beforePublicationChecks = checks;
using (var slowHandler = new Handler())
using (var slowHttp = new HttpClient(slowHandler))
using (var slowOutput = new StringWriter())
{
    var local = new EngineerClient(slowHttp, new("https://127.0.0.1/"), slowOutput, privateLoopback: true);
    local.SignIn(credential);
    Check(await local.SelectWorkspaceAsync(w), "loopback publication checks current workspace membership");
    slowHandler.BeforeResponse = (request, token) =>
        request.RequestUri!.AbsolutePath.EndsWith("/publish", StringComparison.Ordinal) ||
        request.RequestUri.AbsolutePath.EndsWith("/candidate/publication", StringComparison.Ordinal)
            ? Task.Delay(TimeSpan.FromMilliseconds(10_500), token)
            : Task.CompletedTask;
    slowHandler.Reply = _ => (503, "{}");
    Check(await local.ExecuteAsync(["candidate", "publish", t.ToString(), r.ToString(), digest], true, true) != 0 &&
        slowHandler.Paths.Count(path => path.EndsWith("/publish", StringComparison.Ordinal)) == 1,
        "slow publication sends only one exact request");
    using var outcome = JsonDocument.Parse(slowOutput.ToString());
    Check(outcome.RootElement.GetProperty("status").GetString() == "unavailable" &&
        outcome.RootElement.GetProperty("httpStatus").GetInt32() == 503,
        "publication receives the authoritative response after the ordinary loopback header deadline");
    slowOutput.GetStringBuilder().Clear();
    Check(await local.ExecuteAsync(["candidate", "manifest", t.ToString(), r.ToString()], true, true) != 0 &&
        slowHandler.Paths.Count(path => path.EndsWith("/candidate/publication", StringComparison.Ordinal)) == 1,
        "a slow manifest sends only one request");
    using var manifestOutcome = JsonDocument.Parse(slowOutput.ToString());
    Check(manifestOutcome.RootElement.GetProperty("httpStatus").GetInt32() == 503,
        "the manifest that creates the commit is awaited past the ordinary loopback header deadline");
}
Console.WriteLine($"CLI publication deadline checks: {checks - beforePublicationChecks} passed; 0 failed.");

var subscriptionChecks = checks;
const string capsRoute = "/api/v1/platform/provider-configuration/input-limits";
const string routeRef = "chatgpt:preview/fixture";
const string routeEntry = """{"provider":"chatgpt:preview/fixture","maximumWords":1500,"maximumSerializedBytes":8192,"source":"route"}""";
var operation = Guid.NewGuid().ToString("D");
var installation = new string('a', 64);
handler.Reply = _ => (200, $$"""{"version":1,"revision":0,"routes":[{{routeEntry}}]}""");
Check(await client.ExecuteAsync(["platform", "provider-config", "input-limits"], true, true) == 0 &&
    handler.Paths.Last() == capsRoute, "installation subscription limits route");
const int largest = Confluxor.Core.PersonalBuildTechnicalBounds.RequestBytes;
foreach (var (bound, exit) in new[] { (largest, 0), (largest + 1, 2) })
{
    handler.Reply = _ => (200, $$"""{"version":1,"revision":0,"routes":[{"provider":"{{routeRef}}","maximumWords":131072,"maximumSerializedBytes":{{bound}},"source":"route"}]}""");
    Check(await client.ExecuteAsync(["platform", "provider-config", "input-limits"], true, true) == exit,
        $"a route limit of {bound} bytes is {(exit == 0 ? "read" : "refused")}");
}
handler.Reply = _ => (201, $$"""{"version":1,"revision":1,"routes":[{{routeEntry}}]}""");
handler.BeforeResponse = async (request, token) =>
{
    using var requestBody = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
    var row = requestBody.RootElement;
    if (request.Method != HttpMethod.Post || request.RequestUri!.AbsolutePath != capsRoute ||
        row.GetProperty("operation").GetString() != operation || row.GetProperty("expectedRevision").GetInt64() != 0 ||
        row.GetProperty("provider").GetString() != routeRef || row.GetProperty("maximumWords").GetInt32() != 1500 ||
        row.GetProperty("maximumSerializedBytes").GetInt32() != 8192)
        throw new Exception("Installation input-limit request mismatch");
};
Check(await client.ExecuteAsync(["platform", "provider-config", "input-limits", "set", operation, "0", routeRef,
    "1500", "8192"], true, true) == 0, "installation subscription limits exact revision and values");
handler.Reply = _ => (200, $$"""{"version":1,"revision":2,"routes":[{{routeEntry}}]}""");
Check(await client.ExecuteAsync(["platform", "provider-config", "input-limits", "set", operation, "0", routeRef,
    "1500", "8192"], true, true) == 2, "installation mismatched revision refused");
before = handler.Paths.Count;
Check(await client.ExecuteAsync(["platform", "provider-config", "input-limits", "set", operation, "0", routeRef,
    "262145", "8192"], true, true) != 0 && handler.Paths.Count == before, "invalid maximum sends no request");
var clearOverride = true;
handler.Reply = _ => (200, $$"""{"version":1,"workspace":"{{w}}","operation":"{{operation}}","revision":4,"installationRevision":"{{installation}}","allowedProviderRefs":null,"subscriptionInputLimitOverrides":[]}""");
handler.BeforeResponse = async (request, token) =>
{
    using var requestBody = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
    var row = requestBody.RootElement;
    var overrides = row.GetProperty("subscriptionInputLimitOverrides");
    if (request.Method != HttpMethod.Post || request.RequestUri!.AbsolutePath != $"/api/v1/configuration/workspaces/{w}/providers/eligibility" ||
        row.GetProperty("operation").GetString() != operation || row.GetProperty("expectedRevision").GetInt64() != 3 ||
        row.GetProperty("expectedInstallationRevision").GetString() != installation ||
        !row.GetProperty("preserveProviderEligibility").GetBoolean() ||
        row.GetProperty("allowedProviderRefs")[0].GetString() != routeRef ||
        overrides.GetArrayLength() != (clearOverride ? 0 : 1) ||
        (!clearOverride && (overrides[0].GetProperty("provider").GetString() != routeRef ||
            overrides[0].GetProperty("maximumWords").GetInt32() != 1500 ||
            overrides[0].GetProperty("maximumSerializedBytes").GetInt32() != 8192)))
        throw new Exception("Workspace input-limit request mismatch");
};
Check(await client.ExecuteAsync(["workspace", "provider-input-limits", operation, "3", installation,
    routeRef], true, true) == 0, "workspace clear preserves inherited eligibility through the exact endpoint");
clearOverride = false;
Check(await client.ExecuteAsync(["workspace", "provider-input-limits", operation, "3", installation,
    routeRef, routeRef, "1500", "8192"], true, true) != 0, "override list differs from the receipt");
Console.WriteLine($"CLI subscription input limit checks: {checks - subscriptionChecks} passed; 0 failed.");

sealed class Handler : HttpMessageHandler
{
    internal List<string> Paths = [];
    internal Action? During;
    internal string LastQuery = "";
    internal Func<HttpRequestMessage, CancellationToken, Task>? BeforeResponse;
    internal Func<HttpRequestMessage,(int,string)> Reply = _ => (200,"{}");
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Paths.Add(request.RequestUri!.AbsolutePath);
        LastQuery = request.RequestUri.Query;
        During?.Invoke();
        if (request.RequestUri.Query.Contains("Bearer", StringComparison.OrdinalIgnoreCase)) throw new Exception("credential query");
        if (BeforeResponse is not null) await BeforeResponse(request, cancellationToken);
        var (status, body) = Reply(request);
        return new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8,"application/json") };
    }
}
