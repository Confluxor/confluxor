using System.Collections.Immutable;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Confluxor.Cli;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Management;

var checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    checks++;
    Console.WriteLine("PASS " + name);
}

if (args is ["native", var chain, var portText] && int.TryParse(portText, out var port))
{
    await NativeChecks.RunAsync(chain, port, Check);
    Console.WriteLine($"Native workspace provider checks: {checks} passed, 0 failed, 0 skipped.");
    return;
}
await RuntimeChecks.RunAsync(Check);
var workspace = Guid.NewGuid();
var foreign = Guid.NewGuid();
var deployment = Guid.NewGuid();
var actor = Guid.NewGuid();
var access = new ClientIdentities(actor);
var identity = new ManagementIdentity(new(access, new(TimeSpan.FromMinutes(2), CryptoRequirement.Classical,
    CryptoRequirement.Classical), TimeProvider.System), [access], "management");
var grantDirectory = Directory.CreateTempSubdirectory("provider-policy-");
try
{
    var grants = Path.Combine(grantDirectory.FullName, "grants.json");
    string lastActivation = InstallationGrantActivation.First;
    void Activate(DateTimeOffset? expiration = null, bool grant = true)
    {
        object[] entries = grant ? [new { principal = actor, operation = WorkspaceProviderPolicyApi.Grant,
            workspace, expiresAtUtc = expiration }] : [];
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment, grants = entries });
        File.WriteAllBytes(grants + ".next", bytes);
        File.Move(grants + ".next", grants, true);
        lastActivation = InstallationGrantActivation.Activate(grants, deployment, lastActivation,
            Convert.ToHexStringLower(SHA256.HashData(bytes))).ToString("D");
    }
    Activate();

    var baseline = new WorkspaceProviderPolicyApi.Baseline(new string('a', 64), ["fixture", "catalog:team/fixture"])
    {
        SubscriptionInputCeilings = [new("fixture", SubscriptionInputLimits.Default, "default"),
            new("catalog:team/fixture", new(1800, 12000), "route")]
    };
    var store = new ApiStore(actor, workspace);
    var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
    await using var app = builder.Build();
    app.MapGet("/api/v1/workspaces/{workspace:guid}/membership", () => Results.Json(new { role = "admin" }));
    WorkspaceProviderPolicyApi.Map(app, identity, store, grants, deployment,
        () => store.Offline ? null : baseline, _ => CryptoEvidence.VerifiedClassical);
    await app.StartAsync();
    var address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
    using var http = new HttpClient { BaseAddress = address };
    string PathFor(Guid ws) => $"api/v1/configuration/workspaces/{ws:D}/providers/eligibility";
    async Task<(int Status, string Data)> Send(Guid ws, string token = "delegated-human-token", object? command = null)
    {
        using var request = new HttpRequestMessage(command is null ? HttpMethod.Get : HttpMethod.Post, PathFor(ws));
        request.Headers.Authorization = new("Bearer", token);
        if (command is not null)
        {
            request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(command));
            request.Content.Headers.ContentType = new("application/json");
        }
        using var response = await http.SendAsync(request);
        if (response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore != true)
            throw new InvalidOperationException("Missing no-store.");
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    var first = await Send(workspace);
    using var view = JsonDocument.Parse(first.Data);
    Check(first.Status == 200 && view.RootElement.GetProperty("revision").GetInt64() == 0 &&
        view.RootElement.GetProperty("effectiveProviderRefs")[0].GetString() == "fixture", "version-zero HTTP view inherits installed provider eligibility");
    Check((await Send(workspace, "workspace-admin-only")).Status == 401 &&
        (await Send(foreign)).Status == 404 && (await Send(workspace, "outside")).Status == 404,
        "OAuth scope, scoped installation grant and canonical actor are independently required");
    store.ActiveAdmin = false;
    Check((await Send(workspace)).Status == 404, "withdrawn workspace administrator cannot read");
    store.ActiveAdmin = true;
    store.Offline = true;
    Check((await Send(workspace)).Status == 503, "unavailable installation authority closes the API");
    store.Offline = false;
    var op = Guid.NewGuid();
    object Change(long revision, string[] allowed) => new
    {
        version = 1, operation = op, expectedRevision = revision, expectedInstallationRevision = baseline.Revision,
        allowedProviderRefs = allowed
    };
    Check((await Send(workspace, command: Change(0, ["fixture", "fixture"]))).Status == 400 && store.Changes == 0,
        "invalid duplicate refs are refused before the mutation seam");
    Check((await Send(workspace, command: Change(0, ["fixture"]))).Status == 200 &&
        store.Changes == 1 && store.Policy?.AllowedProviderRefs.SequenceEqual(["fixture"]) == true,
        "strict wire request reaches the policy storage with expected fields");

    using var relay = new HttpClient(new Loopback(address));
    var output = new StringWriter();
    var cli = new EngineerClient(relay, new Uri("https://management.invalid/"), output);
    cli.SignIn("delegated-human-token");
    Check(await cli.SelectWorkspaceAsync(workspace) &&
        await cli.ExecuteAsync(["workspace", "providers"], true, true) == 0 &&
        output.ToString().Contains(baseline.Revision, StringComparison.Ordinal), "CLI reads the versioned workspace policy through Kestrel");
    Check(await cli.ExecuteAsync(["workspace", "restrict-providers", Guid.NewGuid().ToString("D"), "1", baseline.Revision],
        true, true) == 0 && store.Policy is { Revision: 2, AllowedProviderRefs.IsEmpty: true },
        "CLI sends an explicit empty provider list through the same mutation endpoint");
    Check(await cli.ExecuteAsync(["workspace", "restrict-providers", Guid.NewGuid().ToString("D"), "2", baseline.Revision,
        "catalog:team/fixture"], true, true) == 0 && store.Policy?.AllowedProviderRefs.SequenceEqual(["catalog:team/fixture"]) == true,
        "CLI sends the namespaced provider as an opaque JSON value through the scoped HTTP route");
    Check((await Send(workspace, command: Change(3, ["/unqualified"]))).Status == 400,
        "an identifier starting with a separator cannot enter the workspace policy");
    var subscription = new
    {
        version = 1, operation = Guid.NewGuid(), expectedRevision = 3, expectedInstallationRevision = baseline.Revision,
        allowedProviderRefs = new[] { "catalog:team/fixture" },
        preserveProviderEligibility = true,
        subscriptionInputLimitOverrides = new[] { new { provider = "catalog:team/fixture", maximumWords = 900, maximumSerializedBytes = 8000 } }
    };
    Check(view.RootElement.GetProperty("subscriptionInputLimits")[0].GetProperty("source").GetString() == "default" &&
        view.RootElement.GetProperty("subscriptionInputLimits")[1].GetProperty("ceilingWords").GetInt32() == 1800,
        "workspace eligibility projects installed subscription ceilings");
    var limit = await Send(workspace, command: subscription);
    using var limitView = JsonDocument.Parse(limit.Data);
    Check(limit.Status == 200 && limitView.RootElement.GetProperty("subscriptionInputLimitOverrides")[0]
        .GetProperty("maximumSerializedBytes").GetInt32() == 8000 &&
        limitView.RootElement.GetProperty("subscriptionInputLimits")[0].GetProperty("source").GetString() == "workspace",
        "strict eligibility mutation projects the acknowledged workspace override");
    Check((await Send(workspace, command: subscription with
        { subscriptionInputLimitOverrides = [subscription.subscriptionInputLimitOverrides[0], subscription.subscriptionInputLimitOverrides[0]] })).Status == 400,
        "duplicate subscription provider overrides are rejected before storage");
    Activate(DateTimeOffset.UtcNow.AddSeconds(-2));
    Check((await Send(workspace)).Status == 404 && (await Send(workspace, command: Change(2, []))).Status == 404,
        "expired installation delegation cannot read or mutate");
    Activate(grant: false);
    Check((await Send(workspace)).Status == 404, "withdrawn installation delegation closes the read");
    await app.StopAsync();
}
finally { grantDirectory.Delete(true); }

Console.WriteLine($"Workspace provider checks: {checks} passed, 0 failed, 0 skipped.");

sealed class ClientIdentities(Guid actor) : IApiIdentityLinks, IApiIssuerAdapter
{
    private readonly Guid outsider = Guid.NewGuid();
    public string Issuer => "delegation-fixture";
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer != Issuer ? null :
        new(subject == "outside" ? outsider : actor, ApiIdentityKind.User);

    public VerifiedApiToken? VerifyAccessToken(string token)
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return new(Issuer, token, "management", token == "workspace-admin-only" ? ["workspace:read", "workspace:admin"] :
            ["workspace:read", "workspace:admin", WorkspaceProviderPolicyApi.Scope], now, now,
            now.AddMinutes(1), CryptoEvidence.VerifiedClassical);
    }
}

sealed class ApiStore(Guid administrator, Guid team) : IWorkspaceProviderPolicies, IWorkspaceResponseDelivery
{
    public bool Offline { get; set; }
    public bool ActiveAdmin { get; set; } = true;
    public int Changes { get; private set; }
    public WorkspaceProviderPolicy? Policy { get; private set; }

    private bool Authorized(Guid workspace, Guid actor, Func<bool> current) =>
        workspace == team && actor == administrator && ActiveAdmin && current();

    public Task<WorkspaceProviderPolicyResult> ReadWorkspaceProviderPolicyAsync(Guid workspace, Guid actor,
        Func<bool> current, CancellationToken token) => Task.FromResult(Authorized(workspace, actor, current)
        ? new WorkspaceProviderPolicyResult(200, Policy) : new(404));

    public Task<WorkspaceProviderPolicyResult> SetWorkspaceProviderPolicyAsync(Guid workspace, Guid actor,
        Guid deployment, string grantRevision, string installationRevision, ImmutableArray<string> installationProviders,
        WorkspaceProviderChange change, Func<bool> current, CancellationToken token)
    {
        if (!Authorized(workspace, actor, current)) return Task.FromResult<WorkspaceProviderPolicyResult>(new(404));
        if (change.ExpectedRevision != (Policy?.Revision ?? 0) || change.ExpectedInstallationRevision != installationRevision)
            return Task.FromResult<WorkspaceProviderPolicyResult>(new(409));
        if (change.AllowedProviderRefs.Except(installationProviders, StringComparer.Ordinal).Any())
            return Task.FromResult<WorkspaceProviderPolicyResult>(new(422));
        Changes++;
        Policy = new(workspace, change.ExpectedRevision + 1, change.Operation, change.AllowedProviderRefs, installationRevision)
        {
            SubscriptionInputLimitOverrides = change.SubscriptionInputLimitOverrides.IsDefault
                ? Policy?.SubscriptionInputLimitOverrides ?? [] : change.SubscriptionInputLimitOverrides
        };
        return Task.FromResult<WorkspaceProviderPolicyResult>(new(200, Policy));
    }

    public async Task<SchedulingStatus> DeliverCheckedResponseAsync(Guid actor, WorkspaceProjection scope,
        ReadOnlyMemory<byte> payload, Func<bool> current, Func<Func<bool>, CancellationToken, Task> begin, CancellationToken token)
    {
        if (scope is not WorkspaceProjection.ProviderPolicy projection || !Authorized(projection.Workspace, actor, current))
            return SchedulingStatus.Denied;
        await begin(() => Authorized(projection.Workspace, actor, current), token);
        return SchedulingStatus.Applied;
    }

    public Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection scope,
        ReadOnlyMemory<byte> payload, Func<bool> current, Func<CancellationToken, Task> begin, CancellationToken token) =>
        DeliverCheckedResponseAsync(actor, scope, payload, current, (_, ct) => begin(ct), token);
}

sealed class Loopback(Uri uri) : HttpMessageHandler
{
    private readonly HttpClient http = new(new SocketsHttpHandler { UseProxy = false });
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var target = new HttpRequestMessage(request.Method, new Uri(uri, request.RequestUri!.PathAndQuery));
        target.Headers.Authorization = request.Headers.Authorization;
        if (request.Content is not null)
        {
            target.Content = new ByteArrayContent(await request.Content.ReadAsByteArrayAsync(token));
            target.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        return await http.SendAsync(target, token);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) http.Dispose();
        base.Dispose(disposing);
    }
}
