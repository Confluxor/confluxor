using System.Net;
using System.Text;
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
foreach (var (command, route) in new[] { ("capabilities", "session/capabilities"), ("observability", "platform/observability"), ("configuration", "platform/configuration"), ("providers", "platform/providers") })
    Check(await cli.ExecuteAsync(["platform", command], true, true) == 0 && httpHandler.Paths[^1] == "/api/v1/" + route,
        "installation reads use the workspace-independent authority endpoint");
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
