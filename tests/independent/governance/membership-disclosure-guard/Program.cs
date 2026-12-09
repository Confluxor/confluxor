using System.Collections.Immutable;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.Management;

var routes = new[] { "/membership", "/membership-history", "/members" };
var count = 0;
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));

foreach (var (store, capability) in new (Store, string)[]
{
    (new MissingMembership(), "scoped self and history reads"),
    (new MissingPage(), "scoped member-page reads"),
    (new MissingDelivery(), "durable response delivery")
})
{
    Check(!WorkspaceApi.SupportsHostedMembership(store), $"startup refuses missing {capability}");
    await using var fixture = await Fixture.Start(store, hosted: true, deadline.Token);
    foreach (var route in routes) Check(await fixture.Get(route) == (503, ""), $"hosted route refuses missing {capability}");
    Check(store.SnapshotReads == 0 && store.ScopedReads == 0 && store.Deliveries == 0,
        $"missing {capability} refuses before membership selection");
}

var scoped = new Complete();
Check(WorkspaceApi.SupportsHostedMembership(scoped), "hosted profile accepts all three capabilities");
await using (var hosted = await Fixture.Start(scoped, hosted: true, deadline.Token))
{
    var invitation = await hosted.Get("/membership", "invitee");
    using (var body = JsonDocument.Parse(invitation.Body))
        Check(invitation.Code == 200 && body.RootElement.GetProperty("status").GetInt32() == (int)MembershipStatus.Invited &&
            scoped.Last is WorkspaceProjection.Membership { View.Principal: var subject } && subject == scoped.Invitee,
            "hosted self read returns addressed invitation through its typed handoff");
    Check((await hosted.Get("/membership-history")).Code == 200 && scoped.Last is WorkspaceProjection.History { EventCount: 2 },
        "hosted administrator receives scoped history through durable handoff");
    Check((await hosted.Get("/members?limit=1")).Code == 200 && scoped.Last is WorkspaceProjection.Members { Limit: 1 },
        "hosted member list uses authoritative cursor and durable handoff");
    Check(await hosted.Get("/membership-history", "invitee") == (404, "") &&
        await hosted.Get("/members", "invitee") == (404, "") && scoped.SnapshotReads == 0,
        "hosted role denial uses the scoped reader without a fallback snapshot");
}

var direct = new Store();
await using (var original = await Fixture.Start(direct, hosted: false, deadline.Token))
{
    Check((await original.Get("/membership", "invitee")).Code == 200 &&
        (await original.Get("/membership-history")).Code == 200 &&
        (await original.Get("/members?limit=1")).Code == 200 &&
        direct.SnapshotReads == 3 && direct.ScopedReads == 0 && direct.Deliveries == 0,
        "original injected route mappings preserve direct in-process membership semantics");
}
Console.WriteLine($"Membership disclosure guard checks: {count} passed, 0 failed, 0 skipped.");

void Check(bool ok, string label)
{
    if (!ok) throw new InvalidDataException(label);
    ++count;
    Console.WriteLine("PASS " + label);
}

sealed class Fixture(WebApplication app, HttpClient http, Store store) : IAsyncDisposable
{
    internal static async Task<Fixture> Start(Store store, bool hosted, CancellationToken token)
    {
        var issuer = new MemberIssuer(store);
        var identity = new ManagementIdentity(new(issuer, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical,
            CryptoRequirement.Classical), TimeProvider.System), [issuer], MemberIssuer.Resource);
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        if (hosted)
        {
            WorkspaceApi.MapHosted(app, store, identity, _ => CryptoEvidence.VerifiedClassical);
            WorkspaceClientApi.MapHosted(app, store, identity, _ => CryptoEvidence.VerifiedClassical);
        }
        else
        {
            WorkspaceApi.Map(app, store, identity, _ => CryptoEvidence.VerifiedClassical);
            WorkspaceClientApi.Map(app, store, identity, _ => CryptoEvidence.VerifiedClassical);
        }
        await app.StartAsync(token);
        return new(app, new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
        }, store);
    }

    internal async Task<(int Code, string Body)> Get(string route, string bearer = "admin")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/workspaces/{store.Workspace:D}" + route);
        request.Headers.Authorization = new("Bearer", bearer);
        using var response = await http.SendAsync(request);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
    }
}

class Store : IAtomicSchedulingStorage
{
    internal Guid Workspace { get; } = Guid.NewGuid();
    internal Guid Manager { get; } = Guid.NewGuid();
    internal Guid Invitee { get; } = Guid.NewGuid();
    internal int SnapshotReads { get; private set; }
    internal int ScopedReads { get; private set; }
    internal int Deliveries { get; private set; }
    internal WorkspaceProjection? Last { get; private set; }
    private readonly SchedulingSnapshot snapshot;

    internal Store()
    {
        var tx = SchedulingTransaction.ReadAtCurrentTime(SchedulingSnapshot.Empty, TimeProvider.System);
        tx.BootstrapWorkspace(Workspace, Manager);
        tx.ChangeMembership(Workspace, Manager, Invitee, 0, MembershipChange.Invite);
        snapshot = tx.Snapshot;
    }

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default)
    {
        ++SnapshotReads;
        return Task.FromResult(snapshot);
    }

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> change, CancellationToken token = default) =>
        throw new NotSupportedException();

    public Task<WorkspaceMembership?> ReadMembershipAsync(Guid workspace, Guid principal, CancellationToken token)
    {
        ++ScopedReads;
        return Task.FromResult(Current().FindMembership(workspace, principal));
    }

    public Task<ImmutableArray<MembershipEvent>?> ReadMembershipHistoryAsync(Guid workspace, Guid actor, CancellationToken token)
    {
        ++ScopedReads;
        return Task.FromResult(Current().ReadMembershipHistory(workspace, actor));
    }

    public Task<ImmutableArray<WorkspaceMembership>?> ReadMembersPageAsync(Guid workspace, Guid actor, Guid after, int limit,
        CancellationToken token)
    {
        ++ScopedReads;
        return Task.FromResult(Current().ReadMembershipHistory(workspace, actor)?.Select(row => row.Membership)
            .Where(member => member.Principal.CompareTo(after) > 0).OrderBy(member => member.Principal).Take(limit).ToImmutableArray());
    }

    public async Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection,
        ReadOnlyMemory<byte> bytes, Func<bool> current, Func<CancellationToken, Task> write, CancellationToken token)
    {
        if (!current()) return SchedulingStatus.Denied;
        await write(token);
        Last = projection;
        Deliveries++;
        return SchedulingStatus.Applied;
    }

    private SchedulingTransaction Current() => SchedulingTransaction.ReadAtCurrentTime(snapshot, TimeProvider.System);
}

sealed class MissingMembership : Store, IWorkspaceResponseDelivery, IWorkspaceMembersPageReader;
sealed class MissingPage : Store, IWorkspaceResponseDelivery, IWorkspaceMembershipReader;
sealed class MissingDelivery : Store, IWorkspaceMembershipReader, IWorkspaceMembersPageReader;
sealed class Complete : Store, IWorkspaceMembershipReader, IWorkspaceMembersPageReader, IWorkspaceResponseDelivery;

sealed class MemberIssuer(Store store) : IApiIdentityLinks, IApiIssuerAdapter
{
    internal const string Resource = "synthetic-membership";
    private readonly DateTimeOffset issuedAt = DateTimeOffset.UtcNow;
    public string Issuer => "fixture";
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == Issuer
        ? subject switch
        {
            "admin" => new(store.Manager, ApiIdentityKind.User),
            "invitee" => new(store.Invitee, ApiIdentityKind.User),
            _ => null
        }
        : null;
    public VerifiedApiToken? VerifyAccessToken(string bearer) => new(Issuer, bearer, Resource,
        ["workspace:read", "workspace:admin"], issuedAt, issuedAt, issuedAt.AddMinutes(4), CryptoEvidence.VerifiedClassical);
}
