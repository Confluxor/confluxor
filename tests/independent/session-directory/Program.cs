using System.Net;
using System.Text;
using System.Text.Json;
using Orchestrix.Cli;
using Orchestrix.Core.Scheduling;

var owner = Guid.NewGuid();
var member = Guid.NewGuid();
var outsider = Guid.NewGuid();
var workspaces = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).Order().ToArray();
var state = new SnapshotStore();
var directory = new WorkspaceMembershipReads(state);
await state.TransactAsync(tx =>
{
    foreach (var workspace in workspaces)
        Expect(tx.BootstrapWorkspace(workspace, owner) == SchedulingStatus.Applied, "trusted seed");
    foreach (var workspace in workspaces.Take(3))
        Expect(tx.ChangeMembership(workspace, owner, member, 0, MembershipChange.Invite) == SchedulingStatus.Applied, "invitation");
    Expect(tx.ChangeMembership(workspaces[0], member, member, 1, MembershipChange.Accept) == SchedulingStatus.Applied, "current member");
    return true;
});
var cases = 0;
var first = await directory.ReadDirectoryAsync(member, Guid.Empty, 2, default);
Check(first.Select(row => row.Workspace).SequenceEqual(workspaces.Take(2)), "sorted first page excludes other tenants");
Check(first[0] is { Revision: 2, Status: MembershipStatus.Active } &&
      first[1] is { Revision: 1, Status: MembershipStatus.Invited }, "latest active and invitation revisions");
var rest = await directory.ReadDirectoryAsync(member, first[^1].Workspace, 100, default);
Check(rest.Length == 1 && rest[0].Workspace == workspaces[2], "exclusive cursor");
Check((await directory.ReadDirectoryAsync(outsider, Guid.Empty, 1, default)).IsEmpty, "unrelated principal sees no directory");
Expect(await state.TransactAsync(tx => tx.ChangeMembership(workspaces[0], owner, member, 2, MembershipChange.Disable))
    == SchedulingStatus.Applied, "withdrawal committed");
Check((await directory.ReadDirectoryAsync(member, Guid.Empty, 100, default)).Select(row => row.Workspace)
    .SequenceEqual(workspaces.Skip(1).Take(2)), "withdrawn membership cannot reappear from an older revision");
var httpHandler = new DirectoryHandler();
using var http = new HttpClient(httpHandler);
using var output = new StringWriter();
var cli = new EngineerClient(http, new Uri("https://management.invalid"), output);
cli.SignIn("synthetic-fixture");
Check(await cli.ExecuteAsync(["workspace", "list", "--limit", "1"], true, true) == 0 &&
    httpHandler.Paths.SequenceEqual(["/api/v1/session/workspaces?limit=1"]), "CLI discovers workspaces before selecting one");
Check(cli.Workspace == Guid.Empty && await cli.ExecuteAsync(["balance"], true, true) != 0 &&
    httpHandler.Paths.Count == 1, "directory never grants a selected workspace");
Check(await cli.ExecuteAsync(["workspace", "list", "--limit", "101"], true, true) != 0 &&
    httpHandler.Paths.Count == 1, "invalid page cannot reach the API");
foreach (var (command, route) in new[] { ("capabilities", "session/capabilities"), ("observability", "platform/observability"), ("runtime", "platform/runtime"), ("configuration", "platform/configuration"), ("providers", "platform/providers"), ("lifecycle","platform/configuration/lifecycle") })
    Check(await cli.ExecuteAsync(["platform", command], true, true) == 0 && httpHandler.Paths[^1] == "/api/v1/" + route,
        "installation reads use the workspace-independent authority endpoint");
using var catalogueHttp = new HttpClient(new CatalogueHandler());
var catalogue = new EngineerClient(catalogueHttp,new Uri("https://management.invalid"),output);
catalogue.SignIn("synthetic-fixture");
Check(await catalogue.ExecuteAsync(["platform","models","fixture"],true,true) == 0, "Headless catalogue discovery issues a bodyless scoped request before workspace selection");
Check(await catalogue.ExecuteAsync(["platform","models","fixture?raw=1"],true,true) != 0, "Invalid catalogue resource stays local");
Check(await catalogue.ExecuteAsync(["platform","models","fixture","--poll","2"],true,true) != 0, "CLI never polls a catalogue operation");
using var planner = new PlanHandler();
using var previewHttp = new HttpClient(planner);
var previewCli = new EngineerClient(previewHttp, new Uri("https://management.invalid"), output);
previewCli.SignIn("synthetic-fixture");
var digest = new string('a', 64);
Check(await previewCli.ExecuteAsync(["platform","plan",digest,"enabled","disabled","enabled","model-a"],true,true) == 0 &&
    planner.Requests == 1, "workspace-less CLI plans a typed deployment configuration");
Check(await previewCli.ExecuteAsync(["platform","plan",digest,"enabled","never","enabled"],true,true) != 0 &&
    planner.Requests == 1, "invalid local switches produce no request");
Check(await previewCli.ExecuteAsync(["platform","plan",digest,"enabled","disabled","enabled","duplicate","duplicate"],true,true) != 0 &&
    planner.Requests == 1, "duplicate provider identifiers produce no request");
using var lifecycleHandler = new LifecycleHandler();
using var lifecycleHttp = new HttpClient(lifecycleHandler);
var lifecycle = new EngineerClient(lifecycleHttp, new Uri("https://management.invalid"), output);
lifecycle.SignIn("synthetic-fixture");
foreach (var action in new[] { "stage", "activate", "rollback" })
{
    string[] tail = action == "stage" ? ["disabled","enabled","enabled","model-a"] : ["1"];
    Check(await lifecycle.ExecuteAsync(["platform",action,owner.ToString("D"),"2",digest,..tail],true,true) == 0 &&
        lifecycleHandler.Action == action && lifecycleHandler.Operation == owner, "headless lifecycle command is bound to exact actor operation and versions");
}
foreach (var tail in new string[][] {
    ["stage",owner.ToString(),"2",digest,"enabled"], ["activate",owner.ToString(),"-1",digest,"0"],
    ["rollback",Guid.Empty.ToString(),"0",digest,"0"], ["stage",owner.ToString(),"0","bad","disabled","enabled","enabled"],
    ["activate",owner.ToString(),"2",digest,"0","--poll","2"] })
    Check(await lifecycle.ExecuteAsync(["platform",..tail],true,true) != 0 && lifecycleHandler.Calls == 3,
        "invalid lifecycle operation made no request");
Check(await cli.ExecuteAsync(["platform","engineering","generations"],true,true) == 0 &&
    httpHandler.Paths[^1] == "/api/v1/platform/engineering/generations","headless generation inventory");
foreach (var change in new[] { "stage","activate","rollback" })
{
    var selected = change == "stage" ? member.ToString("D") : "1";
    Check(await lifecycle.ExecuteAsync(["platform","engineering",change,owner.ToString("D"),"2",digest,selected],true,true) == 0 &&
        lifecycleHandler.Action == change && lifecycleHandler.Operation == owner && lifecycleHandler.Generation ==
            (change == "stage" ? member : null),"engineering generation CAS and selected version through canonical API");
}
Check(await lifecycle.ExecuteAsync(["platform","engineering","stage",owner.ToString(),"2",digest,"invalid-id"],true,true) != 0 &&
    lifecycleHandler.Calls == 6,"invalid generation is refused before transmission");
using var funding = new FundingHandler(owner,member);
using var fundingHttp = new HttpClient(funding);
var fundingCli = new EngineerClient(fundingHttp,new Uri("https://management.invalid"),output);
fundingCli.SignIn("synthetic-fixture");
string[] ceiling = ["platform","ceiling",owner.ToString(),member.ToString(),"5","9007199254740993.000001"];
Check(await fundingCli.ExecuteAsync(ceiling,true,true) == 0 && funding.Calls == 1,
    "headless ceiling retains the reviewed amount and exact account version");
foreach (var (position, replacement) in new (int,string)[] { (2,"invalid"), (3,Guid.Empty.ToString()), (4,"-1"),
    (4,long.MaxValue.ToString()), (5,"1e6"), (5,"00.1"), (5,"1.0000001"), (5,"1000000000000000000000001"),
    (5,"999999999999999999999999.123456"), (5,"") })
{
    var invalid = ceiling.ToArray();
    invalid[position] = replacement;
    Check(await fundingCli.ExecuteAsync(invalid,true,true) != 0 && funding.Calls == 1,
        "malformed or inexact ceiling refused before transmission");
}
Check(await fundingCli.ExecuteAsync([..ceiling,"--poll","2"],true,true) != 0 && funding.Calls == 1,
    "mutating financial commands cannot be polled");
using var allowances = new AllowanceHandler();
using var allowanceHttp = new HttpClient(allowances);
var allocationClient = new EngineerClient(allowanceHttp, new Uri("https://management.invalid"), output);
allocationClient.SignIn("synthetic-fixture");
string[] allocation = ["workspace", "allowance", owner.ToString("D"), "MeteredMonetary", "1000000000000", "0.000001"];
Check(await allocationClient.ExecuteAsync(allocation, true, true) != 0 && allowances.Requests.Count == 0, "allowance requires selected workspace");
Expect(await allocationClient.SelectWorkspaceAsync(member), "authorized fixture workspace");
foreach (var (position, value) in new (int,string)[]{(2, Guid.Empty.ToString()), (3, "other"), (4, "1000000000001"), (4, "4e6"), (5, "1.1234567"), (5, "-1")})
{
    var invalid = allocation.ToArray();
    invalid[position] = value;
    Check(await allocationClient.ExecuteAsync(invalid, true, true) != 0 && allowances.Requests.Count == 0, "invalid allowance stays local");
}
Check(await allocationClient.ExecuteAsync(["workspace","allowance",owner.ToString(),"MeteredMonetary","1","1.000001"], true,true) != 0 &&
    allowances.Requests.Count == 0, "opening consumption must fit within the allowance");
Check(await allocationClient.ExecuteAsync([..allocation, "--poll", "2"], true,true) != 0 && allowances.Requests.Count == 0, "allocation cannot be polled");
Check(await allocationClient.ExecuteAsync(allocation, true,true) != 0 && allowances.Requests.Count == 1, "lost reply leaves outcome uncertain");
Check(await allocationClient.ExecuteAsync(allocation, true,true) == 0 && allowances.Requests.Count == 2 &&
    allowances.Requests.Distinct().Single() == $"/api/v1/workspaces/{member:D}/funding-allowances/{owner:D}?funding=MeteredMonetary&limitUsd=1000000000000&openingConsumedUsd=0.000001",
    "explicit replay uses the original operation, exact scope and decimals");
Console.WriteLine($"Session directory: {cases} passed, 0 failed, 0 skipped.");

void Check(bool condition, string label)
{
    Expect(condition, label);
    cases++;
}
static void Expect(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
}

sealed class SnapshotStore : IAtomicSchedulingStorage
{
    private SchedulingSnapshot snapshot = SchedulingSnapshot.Empty;
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(snapshot);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken = default)
    {
        var tx = new SchedulingTransaction(snapshot, DateTimeOffset.UnixEpoch);
        var result = transition(tx);
        snapshot = tx.Snapshot;
        return Task.FromResult(result);
    }
}

sealed class DirectoryHandler : HttpMessageHandler
{
    public List<string> Paths { get; } = [];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.Headers.Authorization?.Parameter != "synthetic-fixture" || request.Method != HttpMethod.Get)
            throw new InvalidOperationException("Unexpected fixture operation");
        Paths.Add(request.RequestUri!.PathAndQuery);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"entries":[],"nextAfter":null,"asOfUtc":"2026-01-01T00:00:00Z"}""", Encoding.UTF8, "application/json")
        });
    }
}

sealed class PlanHandler : HttpMessageHandler
{
    public int Requests { get; private set; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Requests++;
        if (request.Method != HttpMethod.Post || request.RequestUri!.PathAndQuery != "/api/v1/platform/configuration/plan" ||
            request.Headers.Authorization?.Parameter != "synthetic-fixture")
            throw new InvalidOperationException("Unexpected preview route.");
        using var doc = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(token));
        var plan = doc.RootElement;
        var controls = plan.GetProperty("proposed");
        if (plan.GetProperty("version").GetInt32() != 1 || plan.GetProperty("expectedRevision").GetString() != new string('a',64) ||
            !controls.GetProperty("admissionEnabled").GetBoolean() || controls.GetProperty("dispatchEnabled").GetBoolean() ||
            !controls.GetProperty("publicationEnabled").GetBoolean() || controls.GetProperty("disabledProviders")[0].GetString() != "model-a")
            throw new InvalidOperationException("CLI plan changed the caller's reviewed fields.");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
    }
}


sealed class LifecycleHandler : HttpMessageHandler
{
    public int Calls { get; private set; }
    public string? Action { get; private set; }
    public Guid Operation { get; private set; }
    public Guid? Generation { get; private set; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Calls++;
        Action = request.RequestUri!.Segments.Last();
        var engineering = request.RequestUri.AbsolutePath.StartsWith("/api/v1/platform/engineering/",StringComparison.Ordinal);
        var root = engineering ? "/api/v1/platform/engineering/" : "/api/v1/platform/configuration/";
        if (request.Method != HttpMethod.Post || request.RequestUri.AbsolutePath != root+Action ||
            request.Headers.Authorization?.Parameter != "synthetic-fixture") throw new InvalidDataException("Lifecycle route.");
        using var doc = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(token));
        var command = doc.RootElement;
        Operation = command.GetProperty("operation").GetGuid();
        if (command.EnumerateObject().Count() != 6 || command.GetProperty("version").GetInt32() != 1 ||
            command.GetProperty(engineering ? "expectedInventory" : "expectedBase").GetString() != new string('a',64) || command.GetProperty("expectedVersion").GetInt64() != 2 ||
            command.GetProperty("sourceVersion").GetInt64() != (Action == "stage" ? 0 : 1)) throw new InvalidDataException("Version.");
        if (engineering)
        {
            var gen = command.GetProperty("generation");
            Generation = gen.ValueKind == JsonValueKind.Null ? null : gen.GetGuid();
            return new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("{}",Encoding.UTF8,"application/json") };
        }
        var value = command.GetProperty("proposed");
        if (Action == "stage" ? value.GetProperty("admissionEnabled").GetBoolean() || !value.GetProperty("dispatchEnabled").GetBoolean() ||
            !value.GetProperty("publicationEnabled").GetBoolean() || value.GetProperty("disabledProviders")[0].GetString() != "model-a" :
            value.ValueKind != JsonValueKind.Null) throw new InvalidDataException("Lifecycle policy payload.");
        return new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("{}",Encoding.UTF8,"application/json") };
    }
}

sealed class FundingHandler(Guid operation,Guid account) : HttpMessageHandler
{
    public int Calls { get; private set; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        Calls++;
        using var payload = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(token));
        var body = payload.RootElement;
        if (request.Method != HttpMethod.Post || request.RequestUri!.PathAndQuery != "/api/v1/platform/finance/ceiling" ||
            request.Headers.Authorization?.Parameter != "synthetic-fixture" || body.EnumerateObject().Count() != 5 ||
            body.GetProperty("account").GetGuid() != account || body.GetProperty("operation").GetGuid() != operation ||
            body.GetProperty("version").GetInt32() != 1 || body.GetProperty("expectedVersion").GetInt64() != 5 ||
            body.GetProperty("ceiling").GetString() != "9007199254740993.000001") throw new InvalidDataException("Ceiling request.");
        return new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("{}", Encoding.UTF8,"application/json") };
    }
}


sealed class CatalogueHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.Method != HttpMethod.Post || request.Content != null || request.RequestUri!.PathAndQuery != "/api/v1/platform/providers/fixture/models" ||
            request.Headers.Authorization?.Parameter != "synthetic-fixture")
            throw new InvalidOperationException("Unexpected model discovery request");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
            Content = new StringContent("""{"provider":"fixture","models":[],"hasMore":false}""",Encoding.UTF8,"application/json") });
    }
}

sealed class AllowanceHandler : HttpMessageHandler
{
    public List<string> Requests { get; } = [];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/membership"))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        if (request.Method != HttpMethod.Put || request.Content != null || request.Headers.Authorization?.Parameter != "synthetic-fixture")
            throw new InvalidOperationException("Unexpected funding request");
        Requests.Add(request.RequestUri!.PathAndQuery);
        if (Requests.Count == 1) throw new IOException("Simulated acknowledgement loss");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
    }
}
