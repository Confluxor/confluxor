using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Worker.Management;

var now = DateTimeOffset.UnixEpoch.AddDays(20_000);
var workspace = Guid.NewGuid();
var actor = Guid.NewGuid();
var task = Guid.NewGuid();
var run = Guid.NewGuid();
var evidence = Guid.NewGuid();
var policy = new string('a', 64);
var artifact = new string('b', 64);
var target = new OperationalRunTarget(task, run, "fixture-revision");
var person = new StepInputAuthority(new(workspace.ToString("D"), task.ToString("D"), target.Revision), actor, actor, []);
var inputs = new ScheduledStepInputs(new(1, "v1", "build", WorkflowMode.Build, [WorkflowBoundary.Dispatch], []),
    person, run.ToString("N"), []) { MembershipRevision = 1, EngineeringPolicyDigest = policy };
var registration = new ClarificationEvent(Guid.NewGuid(), run, 1, ClarificationEventKind.Registered, now, actor, inputs, []);
var job = new ScheduledJob(new(run, "local", task.ToString("D"), null, "fixture", target.Revision, ExecutionFunding.Local, [], now),
    ScheduledState.Completed, now, now, 0, 1, Governed: true);
var settlement = new RecordedSettlement(new(evidence, run, true, [], "v02-verification-failed:" + artifact), now);
var before = SchedulingSnapshot.Empty with { Jobs = [job], Clarifications = [registration] };
var projection = typeof(PostgreSqlOrchestrationPersistence).Assembly.GetType("Orchestrix.Persistence.PostgreSql.SchedulingEventProjection")!
    .GetMethod("Changes", BindingFlags.NonPublic | BindingFlags.Static)!;
OperationalEvent Produce(SchedulingSnapshot snapshot) => ((IEnumerable<OperationalEvent>)
    projection.Invoke(null, [before, snapshot, now, null])!).Single(item => item.Kind == "verification");
var passed = 0;
void Check(bool value, string label)
{
    if (!value) throw new InvalidDataException(label);
    Console.WriteLine($"PASS {label}");
    passed++;
}
var attributed = Produce(before with { Settlements = [settlement] });
Check(attributed.Workspace == workspace && attributed.TaskId == task && attributed.Run == run && attributed.SourceId == evidence &&
    attributed.Governance is { Rule: GovernanceRule.OperationalMonitoring, Outcome: GovernanceOutcome.Changed, Actor: null } g &&
    g.Request == evidence && g.Recipient == actor && g.Workspace == workspace && g.PolicyDigest == policy && g.ArtifactDigest == artifact,
    "actual settlement projection binds the failed verification to the recorded run recipient");
Check(Produce(before with { Settlements = [settlement with { Evidence = settlement.Evidence with { EvidenceReference = "t04-candidate:" + artifact } }] })
    .Governance is null &&
    Produce(before with { Settlements = [settlement], Jobs = [job with { Governed = false }] }).Governance is null,
    "successful or ungoverned verification cannot produce a personal incident");

var store = new Reader(workspace, actor, target, new(run, evidence, now));
var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
builder.Services.AddRouting();
builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
await using var app = builder.Build();
PersonalGovernanceApi.Map(app, store,
    context => context.Request.Headers.Authorization == "Bearer user" && store.EpochCurrent ? new(actor, ApiIdentityKind.User) : null);
app.MapGet($"/api/v1/workspaces/{workspace:D}/membership", () => Results.Ok());
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
await app.StartAsync(timeout.Token);
using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress =
    new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };

async Task<(HttpStatusCode Status, string Body)> Read(Guid selected, string grant = "user", string extra = "")
{
    using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/workspaces/{workspace:D}/self/incidents?task={task:D}&run={selected:D}{extra}");
    request.Headers.Authorization = new("Bearer", grant);
    using var response = await http.SendAsync(request, timeout.Token);
    return (response.StatusCode, await response.Content.ReadAsStringAsync(timeout.Token));
}
Check((await Read(run, "other")).Status == HttpStatusCode.Unauthorized &&
    (await Read(run, extra: $"&actor={actor:D}")).Status == HttpStatusCode.BadRequest &&
    (await Read(Guid.NewGuid())).Status == HttpStatusCode.NotFound, "other recipients and selector substitution disclose nothing");
var response = await Read(run);
var page = JsonSerializer.Deserialize<JsonElement>(response.Body);
Check(response.Status == HttpStatusCode.OK && page.GetProperty("rows")[0].GetProperty("evidence").GetGuid() == evidence &&
    page.GetProperty("rows")[0].EnumerateObject().Count() == 3 &&
    !response.Body.Contains(artifact), "delivery exposes exact redacted incident evidence");
using var cliTransport = new HttpClient(new Relay(http));
var output = new StringWriter();
var cli = new EngineerClient(cliTransport, new Uri("https://management.invalid/"), output);
cli.SignIn("user");
Check(await cli.SelectWorkspaceAsync(workspace, timeout.Token) &&
    await cli.ExecuteAsync(["observe", "run-incidents", task.ToString("D"), run.ToString("D")], true, true,
        cancellationToken: timeout.Token) == 0 &&
    JsonSerializer.Deserialize<JsonElement>(output.ToString()).GetProperty("data").GetProperty("rows")[0].GetProperty("evidence").GetGuid() == evidence,
    "CLI reads the same incident through the production endpoint");
store.EvidenceCurrent = false;
Check(await Read(run) == (HttpStatusCode.NotFound, ""), "changed retained evidence is refused at handoff");
store.EvidenceCurrent = true;
store.RevokeAfterRead = true;
Check(await Read(run) == (HttpStatusCode.NotFound, ""), "withdrawn recipient during preparation is refused before handoff");
store.RevokeAfterRead = false;
store.EpochCurrent = true;
store.Empty = true;
var empty = await Read(run);
Check(empty.Status == HttpStatusCode.OK && JsonSerializer.Deserialize<JsonElement>(empty.Body).GetProperty("rows").GetArrayLength() == 0,
    "authorized empty result retains limited coverage and suppression");
Console.WriteLine($"Personal incident checks: {passed} passed, 0 failed, 0 skipped.");

sealed class Reader(Guid workspace, Guid actor, OperationalRunTarget target, PersonalIncident incident) : IPersonalIncidentReader
{
    public bool EvidenceCurrent { get; set; } = true;
    public bool EpochCurrent { get; set; } = true;
    public bool RevokeAfterRead { get; set; }
    public bool Empty { get; set; }

    public Task<PersonalIncidentPage?> ReadPersonalIncidentsAsync(Guid scope, Guid recipient, Guid task, Guid run, CancellationToken token)
    {
        if (RevokeAfterRead) EpochCurrent = false;
        return Task.FromResult<PersonalIncidentPage?>(scope == workspace && recipient == actor && task == target.Task && run == target.Run
            ? new(target, Empty ? [] : [incident], incident.ObservedAtUtc, false) : null);
    }
    public async Task<bool> DeliverWithCurrentAuthorityAsync(OperationalDisclosure disclosure, ReadOnlyMemory<byte> payload,
        Func<bool> current, Func<Func<bool>, CancellationToken, Task> write, CancellationToken token)
    {
        if (!disclosure.Valid || disclosure.View != "self-incidents" || disclosure.RequiresAdministrator ||
            disclosure.Workspace != workspace || disclosure.Actor != actor || disclosure.Runs.Single() != target ||
            !disclosure.ExpectedIncidents!.SequenceEqual(Empty ? [] : new[] { incident })) throw new InvalidOperationException();
        if (!current() || !EvidenceCurrent) return false;
        await write(() => current() && EvidenceCurrent, token);
        return true;
    }

    public Task<PersonalGovernancePage?> ReadPersonalGovernanceAsync(Guid workspace, Guid actor, Guid task, Guid run, Guid after,
        int limit, CancellationToken token) => throw new InvalidOperationException();
    public Task<bool> DeliverOperationalResponseAsync(OperationalDisclosure disclosure, ReadOnlyMemory<byte> bytes,
        Func<bool> current, Func<CancellationToken, Task> write, CancellationToken token) => throw new InvalidOperationException();
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token) =>
        Task.CompletedTask;
}
