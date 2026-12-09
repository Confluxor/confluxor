using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

var workspace = Guid.NewGuid();
var task = Guid.NewGuid();
var run = Guid.NewGuid();
var reviewer = Guid.NewGuid();
var start = DateTimeOffset.UtcNow;
var manifest = new DraftReviewManifest(workspace, task, run, reviewer, "rev",
    new("fixture", "1", "synthetic/project", "main", new string('1', 40), new string('2', 40)),
    new string('a', 64), new string('b', 64), new string('c', 64), "evidence", []);
var digest = manifest.Seal();
var intent = new DraftPublicationIntent(manifest, digest, start);
var draft = new PublishedDraft(12, 3, "https://fixture.invalid/synthetic/project/pull/3", "draft");
var history = new DraftSchedulingHistory([intent], [new(digest, null), new(digest, draft)]);
var source = new StepInputAuthority(new(workspace.ToString("D"), task.ToString("D"), "rev"), reviewer, reviewer, []);
var inputs = new ScheduledStepInputs(null, source, "sealed", []) { MembershipRevision = 5 };
var checkpoint = new ClarificationEvent(Guid.NewGuid(), run, 2, ClarificationEventKind.Dispatched, start, reviewer, inputs, []);
var member = new WorkspaceMembership(workspace, reviewer, 5, WorkspaceRole.Engineer, MembershipStatus.Active);
var until = start.AddMinutes(2);
WorkspaceProjection.PublishedReceipt? Bind(StepInputAuthority? assignment = null, ClarificationEvent? observed = null,
    WorkspaceMembership? membership = null, DraftSchedulingHistory? evidence = null) =>
    PublishedDraftReceipt.Bind(workspace, task, reviewer, run, digest, assignment ?? source, until, observed ?? checkpoint,
        membership ?? member, evidence ?? history);
var expected = Bind() ?? throw new InvalidOperationException("Fixture receipt unavailable.");
var count = 0;
Check(expected.Receipt == draft && expected.Reviewer == reviewer && expected.ExpiresAt == until, "sealed operation yields exact published receipt");
Check(Bind(membership: member with { Revision = 6 }) == null, "replaced membership cannot disclose a prior run");
Check(Bind(membership: member with { Status = MembershipStatus.Disabled }) == null, "withdrawn reviewer cannot receive a receipt");
Check(Bind(assignment: source with { Owner = Guid.NewGuid() }) == null, "reassigned task suppresses prior receipt");
Check(Bind(observed: checkpoint with { JobId = Guid.NewGuid() }) == null, "neighboring run cannot supply a receipt");
Check(Bind(evidence: history with { Intents = [intent with { Manifest = manifest with { Run = Guid.NewGuid() } }] }) == null,
    "different sealed approval cannot be substituted");
Check(Bind(evidence: history with { Events = [new(digest, draft)] }) == null, "receipt without a committed claim is refused");
Check(Bind(evidence: history with { Events = [new(digest, null)] }) == null, "an uncertain claim discloses no external receipt");

var store = new FixtureDelivery(expected);
var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
builder.Services.AddRouting();
await using var app = builder.Build();
app.MapGet("/{scenario}", (HttpContext context, string scenario) =>
{
    var current = true;
    if (scenario == "cutoff") context.Response.OnStarting(() => { current = false; return Task.CompletedTask; });
    store.Selection = scenario switch
    {
        "wrong-receipt" => expected with { Receipt = draft with { Number = 4 } },
        "wrong-reviewer" => expected with { Reviewer = Guid.NewGuid() },
        _ => expected
    };
    store.Delivery = scenario == "withdrawn" ? SchedulingStatus.Denied : SchedulingStatus.Applied;
    return EngineeringWorkflowApi.WritePublishedReceiptAsync(context, store, store, workspace, task, reviewer, run,
        digest, new("Published", draft), () => current);
});
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
await app.StartAsync(timeout.Token);
using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
    { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
using var success = await http.GetAsync("current", timeout.Token);
using var body = JsonDocument.Parse(await success.Content.ReadAsStringAsync(timeout.Token));
Check(success.StatusCode == HttpStatusCode.OK && body.RootElement.GetProperty("state").GetString() == "Published" &&
    body.RootElement.GetProperty("pullRequest").GetProperty("url").GetString() == draft.Url, "original HTTP response matches the exact stored external reference");
foreach (var scenario in new[] { "wrong-receipt", "wrong-reviewer", "withdrawn" })
{
    using var refusal = await http.GetAsync(scenario, timeout.Token);
    Check(refusal.StatusCode == HttpStatusCode.NotFound && (await refusal.Content.ReadAsByteArrayAsync(timeout.Token)).Length == 0,
        scenario + " has no response body");
}
var received = 0;
try
{
    using var stopped = await http.GetAsync("cutoff", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
    await using var stream = await stopped.Content.ReadAsStreamAsync(timeout.Token);
    received = await stream.ReadAsync(new byte[128], timeout.Token);
}
catch (Exception e) when (e is HttpRequestException or IOException) { }
Check(received == 0, "withdrawal at Kestrel response start suppresses all private bytes");
await app.StopAsync(timeout.Token);
Console.WriteLine($"Published draft disclosure checks: {count} passed, 0 failed, 0 skipped.");
void Check(bool valid, string name)
{
    if (!valid) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name);
    count++;
}

sealed class FixtureDelivery(WorkspaceProjection.PublishedReceipt initial) : IPublishedDraftReceiptReader, IWorkspaceResponseDelivery
{
    internal WorkspaceProjection.PublishedReceipt? Selection = initial;
    internal SchedulingStatus Delivery = SchedulingStatus.Applied;

    public Task<WorkspaceProjection.PublishedReceipt?> ReadPublishedReceiptAsync(Guid workspace, Guid task, Guid reviewer,
        Guid run, string digest, CancellationToken token) => Task.FromResult(Selection);

    public async Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid reviewer, WorkspaceProjection binding,
        ReadOnlyMemory<byte> bytes, Func<bool> current, Func<CancellationToken, Task> write, CancellationToken token)
    {
        if (Delivery != SchedulingStatus.Applied || Selection != binding || !current()) return SchedulingStatus.Denied;
        await write(token);
        return SchedulingStatus.Applied;
    }
}
