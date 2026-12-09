using System.Collections.Immutable;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.Management;

if (args is ["native", var lineage, var port])
{
    await NativeWorkspaceMutationCommit.Run(lineage, int.Parse(port));
    return;
}

using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var store = new DeterministicWorkspaceWriter();
await using var fixture = await WorkspaceFixture.Start(store, deadline.Token);
var count = 0;
var w = fixture.Workspace;
var member = fixture.Member;
var invited = fixture.Invited;
var invitation = $"/members/{invited:D}/invitation?revision=0";
var accept = "/invitations/accept?revision=1";
var role = $"/members/{member:D}/role?revision=2&role=Administrator";
var disable = $"/members/{member:D}/disabled?revision=2";
var legacy = $"/members/{member:D}/credit";
var client = $"/members/{member:D}/credit-adjustments";

store.BeforeCommit = () => fixture.Identity.InvitationTargetCurrent = false;
Check(await fixture.Send(HttpMethod.Put, invitation) == (404, "") &&
    (await store.ReadAsync()).MembershipEvents.All(row => row.Membership.Principal != invited),
    "invitation target withdrawal after staging leaves no member");
fixture.Identity.InvitationTargetCurrent = true;
store.BeforeCommit = null;
Check(await fixture.Send(HttpMethod.Put, invitation) == (204, "") &&
    (await store.ReadAsync()).MembershipEvents.Last() is { Actor: var inviter, Membership.Revision: 1 } &&
    inviter == fixture.Administrator, "current manager commits exact invitation revision");

store.BeforeCommit = () => fixture.Identity.Withdraw("invitee");
Check(await fixture.Send(HttpMethod.Post, accept, bearer: "invitee") == (404, "") &&
    (await store.ReadAsync()).MembershipEvents.Last().Membership.Status == MembershipStatus.Invited,
    "self-acceptance withdrawn after staging preserves invitation");
fixture.Identity.Restore();
store.BeforeCommit = null;
Check(await fixture.Send(HttpMethod.Post, accept, bearer: "invitee") == (204, "") &&
    (await store.ReadAsync()).MembershipEvents.Last() is { Actor: var accepter, Membership.Revision: 2 } &&
    accepter == invited, "current invitee commits exact acceptance revision");

store.BeforeCommit = () => fixture.TransportCurrent = false;
Check(await fixture.Send(HttpMethod.Put, role) == (404, "") &&
    (await store.ReadAsync()).MembershipEvents.Last(row => row.Membership.Principal == member).Membership.Role == WorkspaceRole.Engineer,
    "running transport withdrawal rolls back prepared membership role change");
fixture.TransportCurrent = true;
store.BeforeCommit = null;
Check(await fixture.Send(HttpMethod.Put, role) == (204, "") &&
    (await store.ReadAsync()).MembershipEvents.Last() is { Membership.Revision: 3, Membership.Role: WorkspaceRole.Administrator },
    "current manager commits the exact role revision");
Check(await fixture.Send(HttpMethod.Put, disable) == (409, ""),
    "stale membership revision signals the original empty conflict");
fixture.Identity.TargetLinkCurrent = false;
Check(await fixture.Send(HttpMethod.Put, $"/members/{member:D}/disabled?revision=3") == (204, "") &&
    (await store.ReadAsync()).MembershipEvents.Last().Membership.Status == MembershipStatus.Disabled,
    "manager may disable a member whose global identity link is already withdrawn");
fixture.Identity.TargetLinkCurrent = true;
await store.TransactAsync(tx =>
{
    tx.ChangeMembership(w, fixture.Administrator, member, 4, MembershipChange.Invite);
    return tx.ChangeMembership(w, member, member, 5, MembershipChange.Accept);
});

var enroll = Guid.NewGuid();
var enrollBody = Credit(enroll, 0, 25m);
store.BeforeCommit = () => fixture.Identity.Withdraw("manager");
Check(await fixture.Send(HttpMethod.Post, legacy, enrollBody) == (404, "") &&
    (await store.ReadAsync()).MemberCreditEvents.IsEmpty && (await store.ReadAsync()).Accounts.IsEmpty,
    "legacy manager withdrawal rolls back grant event and allowance account");
fixture.Identity.Restore();
store.BeforeCommit = null;
Check(await fixture.Send(HttpMethod.Post, legacy, enrollBody) == (204, "") &&
    await fixture.Send(HttpMethod.Post, legacy, enrollBody) == (204, "") &&
    (await store.ReadAsync()).MemberCreditEvents.Single().Command.Operation == enroll,
    "legacy grant and exact replay retain the original empty acknowledgement");

var topUp = Guid.NewGuid();
var topUpBody = Credit(topUp, 1, 10m, version: 1);
store.BeforeCommit = () => fixture.TransportCurrent = false;
Check(await fixture.Send(HttpMethod.Post, client, topUpBody) == (404, "") &&
    (await store.ReadAsync()).MemberCreditEvents.Length == 1,
    "client credit adjustment rolls back on late running transport withdrawal");
fixture.TransportCurrent = true;
store.BeforeCommit = null;
var adjustment = await fixture.Send(HttpMethod.Post, client, topUpBody);
using (var receipt = JsonDocument.Parse(adjustment.Body))
{
    Check(adjustment.Code == 200 && receipt.RootElement.GetProperty("version").GetInt64() == 2 &&
        receipt.RootElement.GetProperty("before").GetProperty("availableUsd").GetDecimal() == 25m &&
        receipt.RootElement.GetProperty("after").GetProperty("availableUsd").GetDecimal() == 35m &&
        !receipt.RootElement.GetProperty("replayed").GetBoolean() &&
        (await store.ReadAsync()).MemberCreditEvents.Last() is { Actor: var manager, Command.Operation: var operation } &&
        manager == fixture.Administrator && operation == topUp, "client success returns exact version, before and after receipt");
}
var replay = await fixture.Send(HttpMethod.Post, client, topUpBody);
using (var receipt = JsonDocument.Parse(replay.Body))
{
    Check(replay.Code == 200 && receipt.RootElement.GetProperty("version").GetInt64() == 2 &&
        receipt.RootElement.GetProperty("replayed").GetBoolean() &&
        receipt.RootElement.GetProperty("after").GetProperty("availableUsd").GetDecimal() == 35m &&
        (await store.ReadAsync()).MemberCreditEvents.Length == 2, "current manager may replay the exact client command once");
}
store.BeforeCommit = () => fixture.Identity.Withdraw("manager");
Check(await fixture.Send(HttpMethod.Post, client, topUpBody) == (404, "") &&
    (await store.ReadAsync()).MemberCreditEvents.Length == 2, "withdrawing current manager on no-write replay mutes credit receipt");
fixture.Identity.Restore();
store.BeforeCommit = null;
Check(await fixture.Send(HttpMethod.Post, client, Credit(topUp, 1, 11m, version: 1)) == (409, "") &&
    await fixture.Send(HttpMethod.Post, client, Credit(Guid.NewGuid(), 1, 10m, version: 2), bearer: "member") == (404, ""),
    "changed replay and nonadministrator retain masked HTTP shape");

var incomplete = new IncompleteWorkspaceWriter();
await using var incompleteFixture = await WorkspaceFixture.Start(incomplete, deadline.Token);
Check(await incompleteFixture.Send(HttpMethod.Put, $"/members/{incompleteFixture.Invited:D}/invitation?revision=0") == (404, "") &&
    await incompleteFixture.Send(HttpMethod.Post, $"/members/{incompleteFixture.Member:D}/credit", enrollBody) == (404, "") &&
    await incompleteFixture.Send(HttpMethod.Post, $"/members/{incompleteFixture.Member:D}/credit-adjustments", Credit(topUp, 0, 25m, version: 0)) == (404, "") &&
    (await incomplete.ReadAsync()).MemberCreditEvents.IsEmpty &&
    (await incomplete.ReadAsync()).MembershipEvents.All(row => row.Membership.Principal != incompleteFixture.Invited),
    "store eligible for workspace management must implement the effect-time commit gate");

Console.WriteLine($"Workspace mutation commit checks: {count} passed, 0 failed, 0 skipped.");

void Check(bool success, string name)
{
    if (!success) throw new InvalidDataException(name);
    ++count;
    Console.WriteLine("PASS " + name);
}

static string Credit(Guid operation, int change, decimal usd, long? version = null) => version.HasValue
    ? JsonSerializer.Serialize(new { version = version.Value, operation, change, usd, reason = "synthetic" })
    : JsonSerializer.Serialize(new { operation, change, usd, reason = "synthetic" });

sealed class DeterministicWorkspaceWriter : IAtomicSchedulingStorage, IWorkspaceMutationCommit
{
    private SchedulingSnapshot snapshot = SchedulingSnapshot.Empty;
    internal Action? BeforeCommit { get; set; }

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(snapshot);

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken = default) =>
        TransactWorkspaceMutationAsync(transition, () => true, default!, cancellationToken);

    public Task<T> TransactWorkspaceMutationAsync<T>(Func<SchedulingTransaction, T> transition,
        Func<bool> hasCurrentRequestAuthority, T denied, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var transaction = SchedulingTransaction.ReadAtCurrentTime(snapshot, TimeProvider.System);
        if (!hasCurrentRequestAuthority()) return Task.FromResult(denied);
        var result = transition(transaction);
        BeforeCommit?.Invoke();
        if (!hasCurrentRequestAuthority()) return Task.FromResult(denied);
        snapshot = transaction.Snapshot;
        return Task.FromResult(result);
    }
}

sealed class IncompleteWorkspaceWriter : IAtomicSchedulingStorage, IWorkspaceMembersPageReader, IWorkspaceResponseDelivery
{
    private readonly DeterministicWorkspaceWriter writer = new();

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default) => writer.ReadAsync(cancellationToken);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken = default) =>
        writer.TransactAsync(transition, cancellationToken);

    public Task<ImmutableArray<WorkspaceMembership>?> ReadMembersPageAsync(Guid workspace, Guid actor, Guid after, int limit,
        CancellationToken token) => throw new NotSupportedException();

    public Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> currentIdentity, Func<CancellationToken, Task> beginWrite, CancellationToken token) => throw new NotSupportedException();
}

sealed class WorkspaceFixture(WebApplication app, HttpClient client, WorkspaceIdentity identity, Guid workspace) : IAsyncDisposable
{
    internal const string Audience = "synthetic-workspace";
    internal WorkspaceIdentity Identity { get; } = identity;
    internal Guid Workspace { get; } = workspace;
    internal Guid Administrator => Identity.Administrator;
    internal Guid Member => Identity.Member;
    internal Guid Invited => Identity.Invited;
    internal bool TransportCurrent { get; set; } = true;

    internal static async Task<WorkspaceFixture> Start(IAtomicSchedulingStorage storage, CancellationToken token)
    {
        var workspace = Guid.NewGuid();
        var issuer = new WorkspaceIdentity();
        var status = await storage.TransactAsync(tx =>
        {
            tx.BootstrapWorkspace(workspace, issuer.Administrator);
            tx.ChangeMembership(workspace, issuer.Administrator, issuer.Member, 0, MembershipChange.Invite);
            return tx.ChangeMembership(workspace, issuer.Member, issuer.Member, 1, MembershipChange.Accept);
        }, token);
        if (status != SchedulingStatus.Applied) throw new InvalidDataException("Workspace fixture seed failed.");
        var identity = new ManagementIdentity(new(issuer, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical,
            CryptoRequirement.Classical), TimeProvider.System), [issuer], Audience);
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel(options =>
        {
            options.Limits.MaxRequestBodySize = 0;
            options.Listen(IPAddress.Loopback, 0);
        });
        var app = builder.Build();
        var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(12) };
        var fixture = new WorkspaceFixture(app, http, issuer, workspace);
        CryptoEvidence Transport(HttpContext _) => fixture.TransportCurrent ? CryptoEvidence.VerifiedClassical : CryptoEvidence.Unverified;
        WorkspaceApi.Map(app, storage, identity, Transport);
        WorkspaceClientApi.Map(app, storage, identity, Transport);
        await app.StartAsync(token);
        http.BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        return fixture;
    }

    internal async Task<(int Code, string Body)> Send(HttpMethod method, string path, string? body = null, string bearer = "manager")
    {
        using var request = new HttpRequestMessage(method, $"/api/v1/workspaces/{Workspace:D}" + path);
        request.Headers.Authorization = new("Bearer", bearer);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var result = await client.SendAsync(request);
        return ((int)result.StatusCode, await result.Content.ReadAsStringAsync());
    }

    public async ValueTask DisposeAsync()
    {
        client.Dispose();
        await app.DisposeAsync();
    }
}

sealed class WorkspaceIdentity : IApiIdentityLinks, IApiIssuerAdapter
{
    private readonly DateTimeOffset issuedAt = DateTimeOffset.UtcNow;
    private volatile string? withdrawn;
    internal Guid Administrator { get; } = Guid.NewGuid();
    internal Guid Member { get; } = Guid.NewGuid();
    internal Guid Invited { get; } = Guid.NewGuid();
    internal bool InvitationTargetCurrent { get; set; } = true;
    internal bool TargetLinkCurrent { get; set; } = true;
    internal Action<string>? Verify { get; set; }
    public string Issuer => "fixture";
    internal void Withdraw(string credential) => withdrawn = credential;
    internal void Restore() => withdrawn = null;

    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == Issuer && subject != withdrawn
        ? subject switch
        {
            "manager" => new(Administrator, ApiIdentityKind.User),
            "member" when TargetLinkCurrent => new(Member, ApiIdentityKind.User),
            "invitee" when InvitationTargetCurrent => new(Invited, ApiIdentityKind.User),
            _ => null
        }
        : null;
    public bool IsVerifiedUser(Guid principal) => principal == Administrator && withdrawn != "manager" ||
        principal == Member && TargetLinkCurrent && withdrawn != "member" ||
        principal == Invited && InvitationTargetCurrent && withdrawn != "invitee";

    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        Verify?.Invoke(bearer);
        if (bearer == withdrawn) return null;
        return new(Issuer, bearer, WorkspaceFixture.Audience, ["workspace:admin", "workspace:read", "workspace:join"],
            issuedAt, issuedAt, issuedAt.AddMinutes(4), CryptoEvidence.VerifiedClassical);
    }
}
