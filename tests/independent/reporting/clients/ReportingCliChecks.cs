using System.Net;
using System.Text;
using System.Text.Json;
using Orchestrix.Cli;
var checks = 0;
void Check(bool condition, string name) { if (!condition) throw new InvalidOperationException(name); checks++; }
var workspace = Guid.NewGuid(); var member = Guid.NewGuid(); var task = Guid.NewGuid(); var run = Guid.NewGuid();
using var handler = new Transport(); using var http = new HttpClient(handler); using var output = new StringWriter();
var client = new EngineerClient(http, new("https://management.invalid/"), output);
var bearer = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
client.SignIn(bearer); await client.SelectWorkspaceAsync(workspace);
var report = """{"state":"current","scope":"self","subject":null,"releaseId":null,"report":{"version":1,"coverage":"complete","outcomes":{"admitted":12,"accepted":8},"metering":{"knownAttempts":14,"expectedAttempts":14,"knownTokens":96000,"tokensPerAcceptedTask":12000},"suggestions":[]}}""";
handler.Reply = _ => (200, report);
foreach (var command in new[] { new[] { "report", "self", "2026-11-02" }, new[] { "report", "aggregate", "2026-11-02" }, new[] { "report", "member", member.ToString(), "2026-11-02" } })
{
    output.GetStringBuilder().Clear();
    Check(await client.ExecuteAsync(command, true, true) == 0, "report command succeeds");
    var suffix = command[1] == "member" ? "members/" + member : command[1];
    Check(handler.Requests.Last().Path == $"/api/v1/workspaces/{workspace}/reports/{suffix}?week=2026-11-02", "fixed-week exact route");
}
using (var json = JsonDocument.Parse(output.ToString()))
    Check(json.RootElement.GetProperty("data").GetProperty("report").GetProperty("metering").GetProperty("tokensPerAcceptedTask").GetInt32() == 12000,
        "CLI retains authoritative worked-case ratio");
var before = handler.Requests.Count;
Check(await client.ExecuteAsync(["report", "self", "2026-11-03"], true, true) == 2 && handler.Requests.Count == before, "non-Monday rejected without request");
handler.Reply = _ => (403, "private-report-payload"); output.GetStringBuilder().Clear();
Check(await client.ExecuteAsync(["report", "aggregate", "2026-11-02"], true, true) == 5 && !output.ToString().Contains("private-report-payload"), "denied report payload withheld");
handler.Reply = _ => (503, "report-disabled");
Check(await client.ExecuteAsync(["report", "self", "2026-11-02"], true, true) == 2 && client.IsSignedIn, "optional reporting failure keeps valid session");
handler.Reply = _ => (200, "{}");
Check(await client.ExecuteAsync(["balance"], true, true) == 0, "existing execution client path independent");
Check(await client.ExecuteAsync(["report", "task", task.ToString()], true, true) == 0 && handler.Requests.Last().Path.EndsWith($"/reports/tasks/{task}"), "authorised task drilldown route");
var file = Path.Combine(Path.GetTempPath(), "orchestrix-outcome-" + Guid.NewGuid().ToString("N") + ".json");
try
{
    var operation = Guid.NewGuid(); var prior = Guid.NewGuid();
    var body = $$"""{"operation":"{{operation}}","expectedRevision":1,"run":"{{run}}","candidateDigest":null,"reportDigest":null,"disposition":"Accepted","supersedes":"{{prior}}"}""";
    File.WriteAllText(file, body);
    before = handler.Requests.Count;
    Check(await client.ExecuteAsync(["report", "outcome", task.ToString(), file], true, true) == 5 && handler.Requests.Count == before, "machine mode cannot confirm outcome");
    before = handler.Requests.Count;
    Check(await client.ExecuteAsync(["report", "outcome", task.ToString(), file], false, false, _ => Task.FromResult<string?>("no")) == 4 &&
        handler.Requests.Skip(before).All(r => r.Method == "GET"), "cancelled explicit outcome has no mutation");
    Check(await client.ExecuteAsync(["report", "outcome", task.ToString(), file], false, false, _ => Task.FromResult<string?>("Accepted")) == 0 &&
        handler.Requests.Last().Path.EndsWith($"/reports/tasks/{task}/outcomes") && handler.Requests.Last().Body == body, "exact reviewed correction sent once");
    var withRework = body[..^1] + ",\"materialRework\":true}";
    File.WriteAllText(file, withRework);
    Check(await client.ExecuteAsync(["report", "outcome", task.ToString(), file], false, false, _ => Task.FromResult<string?>("Accepted")) == 0 &&
        handler.Requests.Last().Body == withRework, "explicit material rework preserved");
    foreach (var invalid in new[] { ",\"materialRework\":1}", ",\"submission\":2}", ",\"materialRework\":true,\"materialRework\":false}" })
    {
        before = handler.Requests.Count;
        File.WriteAllText(file, body[..^1] + invalid);
        Check(await client.ExecuteAsync(["report", "outcome", task.ToString(), file], false, false, _ => Task.FromResult<string?>("Accepted")) == 2 &&
            handler.Requests.Skip(before).All(r => r.Method == "GET"), "invalid or duplicate review fields denied");
    }
    before = handler.Requests.Count;
    File.WriteAllText(file, body.Replace("\"expectedRevision\":1", "\"expectedRevision\":1,\"rawPrompt\":\"not-allowed\""));
    Check(await client.ExecuteAsync(["report", "outcome", task.ToString(), file], false, false, _ => Task.FromResult<string?>("Accepted")) == 2 &&
        handler.Requests.Skip(before).All(r => r.Method == "GET"), "unknown outcome fields denied");
}
finally { File.Delete(file); }
Check(!output.ToString().Contains(bearer), "no bearer in output");
handler.Reply = _ => (401, "{}");
Check(await client.ExecuteAsync(["report", "self", "2026-11-02"], true, true) == 5 && !client.IsSignedIn && client.Workspace == Guid.Empty, "revocation clears client session");
Console.WriteLine($"Reporting CLI checks: {checks} passed, 0 failed.");

sealed class Transport : HttpMessageHandler
{
    public List<(string Method, string Path, string? Body)> Requests { get; } = [];
    public Func<HttpRequestMessage, (int Status, string Body)> Reply { get; set; } = _ => (200, "{}");
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Requests.Add((request.Method.Method, request.RequestUri!.PathAndQuery,
            request.Content is null ? null : await request.Content.ReadAsStringAsync(token)));
        var response = Reply(request);
        return new((HttpStatusCode)response.Status) { Content = new StringContent(response.Body, Encoding.UTF8, "application/json") };
    }
}
