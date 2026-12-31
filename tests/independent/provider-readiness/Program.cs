using System.Collections.Immutable;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Management;
using static Confluxor.Worker.Management.ProviderReadinessApi;

var checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException("FAIL " + name);
    checks++;
    Console.WriteLine("PASS " + name);
}

var now = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
var reference = new string('c', 64);
var route = new RouteFacts(true, true, true, reference.ToUpperInvariant(), now.AddMinutes(-1), now.AddMinutes(1), now.AddMinutes(5));
var ready = new ProviderFacts("fixture", ExecutionFunding.MeteredMonetary, true, false, "model-v1", route);
var limited = new ReservationLimits(ReservationLimitState.Current, ReservationLimitState.Current);
WorkspaceProviderPolicy Policy(string[]? allowed, WorkspaceRoutingLimit? routing = null) =>
    new(Guid.NewGuid(), 1, Guid.NewGuid(), [.. allowed ?? []], new string('b', 64)) { InheritsProviderEligibility = allowed is null, RoutingLimit = routing };
ProviderView Run(ProviderFacts facts, bool dispatch = true, string[]? allowed = null, CredentialState credential = CredentialState.Verified,
    decimal? allowance = 5, DateTimeOffset? at = null, WorkspaceRoutingLimit? routing = null, ReservationLimits? limits = null, DateTimeOffset? expiry = null) =>
    Evaluate(facts, dispatch, allowed is null && routing is null ? null : Policy(allowed, routing), new(credential, expiry), limits ?? limited, allowance, at ?? now);
void Blocks(ProviderView view, string check, string status, string reason, string name) => Check(
    view.Status == status && view.Checks.Single(item => item.Name == check) is var row && row.Status == status && row.Reason == reason, name);

var complete = Run(ready);
Check(complete.Status == LivePending && complete.Checks.All(item => item is { Status: Verified, Reason: null } or
    { Name: "live-provider-run", Status: LivePending, Reason: "external-run-required" }),
    "complete local evidence ends at live qualification pending and never at verified");
Blocks(Run(ready with { Available = false }), "registration", Unavailable, "route-unavailable", "unavailable provider route blocks readiness");
Blocks(Run(ready, dispatch: false), "dispatch-control", Unavailable, "dispatch-stopped", "stopped dispatch blocks readiness");
Blocks(Run(ready with { Stopped = true }), "dispatch-control", Unavailable, "provider-stopped", "stopped provider blocks readiness");
Blocks(Run(ready, allowed: ["other"]), "workspace-policy", Unavailable, "restricted-by-workspace", "workspace restriction blocks readiness");
Blocks(Run(ready, allowed: []), "workspace-policy", Unavailable, "restricted-by-workspace", "explicit empty allowlist is a restriction and not inheritance");
Check(Run(ready, allowed: ["fixture"]).Status == LivePending, "exact workspace allowance restores readiness");
Blocks(Run(ready with { Model = null }), "model-route", Unavailable, "model-not-configured", "missing model blocks readiness");
var missing = Run(ready with { Route = null });
Blocks(missing, "model-route", Unavailable, "route-not-qualified", "unsupported model or endpoint without a qualified route blocks readiness");
Blocks(missing, "transport", Unavailable, "transport-not-verified", "unverified TLS evidence blocks readiness");
Blocks(missing, "model-qualification", Unavailable, "qualification-missing", "missing qualification blocks readiness");
Blocks(Run(ready with { Route = route with { QualificationCurrent = false } }), "model-qualification", Unavailable,
    "qualification-missing", "withdrawn qualification blocks readiness");
Blocks(Run(ready, at: now.AddMinutes(1)), "model-qualification", Stale, "qualification-expired", "status evidence is stale at its exact expiry");
Blocks(Run(ready, at: now.AddMinutes(5)), "transport", Stale, "route-expired", "route evidence is stale at its exact expiry");
Blocks(Run(ready, credential: CredentialState.Missing), "credential-custody", Unavailable, "credential-not-enrolled", "missing credential blocks readiness");
Blocks(Run(ready, credential: CredentialState.Withdrawn, expiry: now), "credential-custody", Unavailable, "credential-withdrawn", "withdrawn credential blocks readiness");
Blocks(Run(ready, credential: CredentialState.Failed), "credential-custody", Unavailable, "custody-check-failed", "failed custody check blocks readiness");
Blocks(Run(ready, expiry: now), "credential-custody", Stale, "credential-expired", "credential is stale at its exact recorded expiry");
Check(Run(ready, expiry: now.AddTicks(1)) is { Status: LivePending } renewed && renewed.Checks.Single(item => item.Name == "credential-custody").ExpiresAtUtc is not null,
    "renewed credential restores readiness and reports its expiry");
Blocks(Run(ready with { Route = route with { TransportCurrent = false } }), "transport", Unavailable, "transport-not-verified", "TLS evidence that is not current blocks readiness");
var models = new WorkspaceRoutingLimit([reference], 0, [nameof(ExecutionFunding.MeteredMonetary)]);
Check(Run(ready, routing: models).Status == LivePending, "routing limit accepts its exact model revision and funding");
Blocks(Run(ready, routing: models with { FundingClasses = [nameof(ExecutionFunding.Local)] }), "workspace-policy", Unavailable, "funding-restricted", "routing limit on funding blocks readiness");
Blocks(Run(ready, routing: models with { ModelRevisionRefs = [] }), "workspace-policy", Unavailable, "model-restricted", "routing limit on the model revision blocks readiness");
foreach (var (state, reason) in new[] { (ReservationLimitState.InstallationMissing, "installation-spending-limit-missing"),
    (ReservationLimitState.WorkspaceMissing, "workspace-spending-limit-missing"), (ReservationLimitState.Exhausted, "spending-limit-exhausted") })
    Blocks(Run(ready, limits: limited with { Spending = state }), "spending-limit", Unavailable, reason, reason + " blocks readiness");
Blocks(Run(ready, limits: limited with { Capacity = ReservationLimitState.InstallationMissing }), "execution-capacity", Unavailable, "installation-capacity-missing", "missing execution capacity blocks readiness");
Blocks(Run(ready, limits: limited with { Capacity = ReservationLimitState.Exhausted }), "execution-capacity", Unavailable, "capacity-exhausted", "exhausted output capacity blocks readiness");
Blocks(Run(ready, credential: CredentialState.Selected), "credential-custody", Configured, "custody-not-verified", "selected credential alone is only configured");
Blocks(Run(ready, allowance: null), "member-allowance", Unavailable, "allowance-not-recorded", "blank allowance is not ready");
Blocks(Run(ready, allowance: 0), "member-allowance", Unavailable, "allowance-exhausted", "zero allowance is distinct from a blank allowance");
Blocks(Run(ready with { Funding = ExecutionFunding.Unknown }), "member-allowance", Unavailable, "funding-not-declared", "undeclared funding fails closed");
foreach (var funding in new[] { ExecutionFunding.Subscription, ExecutionFunding.Local })
{
    Blocks(Run(ready with { Funding = funding }, allowance: null), "member-allowance", Unavailable, "allowance-not-recorded",
        $"{funding} funding still requires an enrolled member allowance");
    Check(Run(ready with { Funding = funding }, allowance: 0, limits: limited with { Spending = ReservationLimitState.NotRequired }).Status == LivePending, $"{funding} funding accepts an enrolled zero allowance");
}
Check(Run(ready, credential: CredentialState.Missing, at: now.AddMinutes(1)).Status == Unavailable, "a missing requirement outranks stale evidence");

await SubmissionChecks.RunAsync(Check);
await CliChecks.RunAsync(Check);

// HTTP boundary. Installed grant custody needs ancestors owned by the service, SYSTEM or Administrators. A default Windows
// system volume belongs to TrustedInstaller, so Windows runs the same requests against an in-memory grant authority.
var workspace = Guid.NewGuid();
var foreign = Guid.NewGuid();
var deployment = Guid.NewGuid();
var actor = Guid.NewGuid();
var installedCustody = !OperatingSystem.IsWindows();
Console.WriteLine("NOTE grant authority: " + (installedCustody ? "installed files" : "in-memory; installed grant files are not exercised"));
var root = Directory.CreateTempSubdirectory("provider-readiness-");
// macOS reaches its temporary directory through the /var link, and private storage must not cross a link.
if (OperatingSystem.IsMacOS() && root.FullName.StartsWith("/var/", StringComparison.Ordinal)) root = new("/private" + root.FullName);
try
{
    await CompositionChecks.RunAsync(Check, root.FullName);
    var grants = Path.Combine(root.FullName, "grants.json");
    var activation = InstallationGrantActivation.First;
    InstallationManagementApi.Current? memory = null;
    void Activate(params object[] entries)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment, grants = entries });
        var revision = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!installedCustody)
        {
            var manifest = JsonSerializer.Deserialize<InstallationManagementApi.Manifest>(bytes, JsonSerializerOptions.Web)!;
            memory = new(revision, manifest.Grants.ToHashSet(), Guid.NewGuid());
            return;
        }
        File.WriteAllBytes(grants + ".next", bytes);
        File.Move(grants + ".next", grants, true);
        activation = InstallationGrantActivation.Activate(grants, deployment, activation, revision).ToString("D");
    }
    var authority = installedCustody ? GrantAuthority.ForInstallation(grants, deployment) : new(() => new MemoryStream(), () => memory!);
    object Manage(DateTimeOffset? expires = null) =>
        new { principal = actor, operation = WorkspaceProviderPolicyApi.Grant, workspace, expiresAtUtc = expires };
    object Wide(string operation) => new { principal = actor, operation };
    Activate(Manage());

    var identities = new Identities(actor);
    var identity = new ManagementIdentity(new(identities, new(TimeSpan.FromMinutes(2), CryptoRequirement.Classical,
        CryptoRequirement.Classical), TimeProvider.System), [identities], "management");
    var store = new Store(actor, workspace, foreign);
    var live = DateTimeOffset.UtcNow;
    var facts = ready with { Route = route with { ObservedAtUtc = live, StatusExpiresAtUtc = live.AddMinutes(5), ExpiresAtUtc = live.AddMinutes(9) } };
    InstallationFacts? installed = new(true, [facts]);
    var verification = new List<bool>();
    var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
    await using var app = builder.Build();
    Map(app, identity, store, authority, () => installed, (_, verify) =>
    {
        verification.Add(verify);
        return new(verify ? CredentialState.Verified : CredentialState.Selected);
    }, _ => CryptoEvidence.VerifiedClassical, TimeProvider.System);
    await app.StartAsync();
    using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        { BaseAddress = new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
    async Task<(int Status, string Body)> Send(string? token = "manager", Guid? target = null, string suffix = "")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"api/v1/configuration/workspaces/{target ?? workspace:D}/providers/readiness{suffix}");
        if (token is not null) request.Headers.Authorization = new("Bearer", token);
        using var response = await http.SendAsync(request);
        if (response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore != true) throw new InvalidOperationException("Missing no-store.");
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }
    static string? Reason(string body, string check) => JsonDocument.Parse(body).RootElement.GetProperty("providers")[0]
        .GetProperty("checks").EnumerateArray().Single(item => item.GetProperty("check").GetString() == check).GetProperty("reason").GetString();

    var blank = await Send();
    Check(blank.Status == 200 && Reason(blank.Body, "member-allowance") == "allowance-not-recorded", "HTTP read reports a blank allowance");
    Check(verification.SequenceEqual([false]) && Reason(blank.Body, "credential-custody") == "custody-not-verified",
        "workspace authority alone never opens credential custody");
    store.Enrol(0);
    Check(Reason((await Send()).Body, "member-allowance") == "allowance-exhausted", "HTTP read distinguishes a recorded zero allowance");
    store.TopUp(5);
    Check(Reason((await Send()).Body, "member-allowance") is null, "HTTP read recovers after the allowance is corrected");

    Check((await Send(null)).Status == 401 && (await Send("invalid")).Status == 401, "missing and invalid sessions are unauthenticated");
    Check((await Send("limited")).Status == 403, "valid session without the scope is forbidden and not signed out");
    Check(await Send(target: foreign) == (404, "") && await Send(target: Guid.NewGuid()) == (404, "") && await Send("outsider") == (404, ""),
        "foreign, unknown and ungranted workspaces are indistinguishable");
    Check((await Send(suffix: "?provider=fixture")).Status == 400, "selectors are refused");
    store.ActiveAdmin = false;
    Check((await Send()).Status == 404, "withdrawn membership closes the read");
    store.ActiveAdmin = true;
    // Installed custody refuses an activation while a read holds its lease. The staged declaration then closes the read.
    var refused = false;
    store.BeforeDelivery = () => { try { Activate(); } catch (IOException) when (installedCustody) { refused = true; } };
    Check(await Send() == (installedCustody ? 503 : 404, "") && refused == installedCustody,
        "authority withdrawn during preparation suppresses the response");
    store.BeforeDelivery = null;
    Activate(Manage());
    store.BeforeDelivery = () => store.ActiveAdmin = false;
    Check(await Send() == (404, ""), "membership withdrawn during preparation suppresses the response");
    store.ActiveAdmin = true;
    store.BeforeDelivery = null;
    Activate(Manage(DateTimeOffset.UtcNow.AddSeconds(-1)));
    Check((await Send()).Status == 404, "expired installation grant closes the read");

    var custody = new[] { InstallationManagementApi.Providers, InstallationManagementApi.ReadCredentials, InstallationManagementApi.VerifyCredentialCustody };
    foreach (var omitted in custody)
    {
        Activate([Manage(), .. custody.Where(item => item != omitted).Select(Wide)]);
        verification.Clear();
        Check((await Send("custodian")).Status == 200 && verification.SequenceEqual([false]), "custody verification requires grant " + omitted);
    }
    Activate([Manage(), .. custody.Select(Wide)]);
    verification.Clear();
    Check((await Send()).Status == 200 && verification.SequenceEqual([false]), "custody verification requires its token scopes");
    verification.Clear();
    var full = await Send("custodian");
    using (var json = JsonDocument.Parse(full.Body))
        Check(verification.SequenceEqual([true]) && json.RootElement.GetProperty("providers")[0].GetProperty("status").GetString() == LivePending,
            "complete authority and evidence reach live qualification pending over HTTP");
    using (var json = JsonDocument.Parse(full.Body))
        Check(json.RootElement.EnumerateObject().Select(item => item.Name).SequenceEqual(["version", "workspace", "observedAtUtc", "installation", "providers"]) &&
            json.RootElement.GetProperty("providers")[0].EnumerateObject().Select(item => item.Name).SequenceEqual(["provider", "model", "funding", "status", "checks"]) &&
            json.RootElement.GetProperty("providers")[0].GetProperty("checks").EnumerateArray().All(item => item.EnumerateObject().Select(field => field.Name)
                .SequenceEqual(["check", "status", "reason", "observedAtUtc", "expiresAtUtc"])), "response carries only the documented fields");
    store.Policy = Policy(null, models with { FundingClasses = [nameof(ExecutionFunding.Local)] });
    Check(Reason((await Send()).Body, "workspace-policy") == "funding-restricted", "HTTP read applies the workspace routing limit");
    store.Policy = null;
    store.RemoveWorkspaceLimit();
    Check(Reason((await Send()).Body, "spending-limit") == "workspace-spending-limit-missing", "HTTP read reports a missing workspace spending limit");
    var gateway = CompositionChecks.Route(live, new CompositionChecks.Clock { Now = live });
    await using var registry = new ProviderRegistry();
    gateway.Register(registry);
    installed = FromInstallation(registry, true, _ => false, _ => gateway.Route.Model, _ => false, _ => gateway);
    var redacted = (await Send("custodian")).Body;
    Check(redacted.Contains(CompositionChecks.Provider) && !new[] { CompositionChecks.Endpoint, "28443", CompositionChecks.Certificate, CompositionChecks.Recipient,
        gateway.EvidenceDigest, gateway.CredentialVariable, "reviewed-v1", actor.ToString("D") }.Any(secret => redacted.Contains(secret, StringComparison.OrdinalIgnoreCase)),
        "response from an installed route omits its endpoint, certificate, recipient, evidence and caller");
    installed = new(true, []);
    var empty = await Send();
    Check(empty.Status == 200 && empty.Body.Contains("no-provider-installed") && empty.Body.Contains("\"providers\":[]"), "an installation without providers explains itself");
    installed = null;
    Check((await Send()).Status == 503, "unestablished installation state closes the read");
    await app.StopAsync();
}
finally { root.Delete(true); }

Console.WriteLine($"Provider readiness checks: {checks} passed, 0 failed, 0 skipped.");

sealed class Identities(Guid actor) : IApiIdentityLinks, IApiIssuerAdapter
{
    private readonly Guid outsider = Guid.NewGuid();
    public string Issuer => "readiness-fixture";
    public ApiIdentityLink? FindVerified(string issuer, string subject) =>
        issuer == Issuer ? new(subject == "outsider" ? outsider : actor, ApiIdentityKind.User) : null;
    public VerifiedApiToken? VerifyAccessToken(string token)
    {
        if (token == "invalid") return null;
        ImmutableArray<string> scopes = ["workspace:read", "workspace:admin"];
        if (token != "limited") scopes = scopes.Add(WorkspaceProviderPolicyApi.Scope);
        if (token == "custodian") scopes = scopes.AddRange("platform:providers:read", "platform:credentials:read", "platform:credentials:verify-custody");
        var at = DateTimeOffset.UtcNow.AddSeconds(-1);
        return new(Issuer, token, "management", scopes, at, at, at.AddMinutes(1), CryptoEvidence.VerifiedClassical);
    }
}

sealed class Store : IWorkspaceProviderPolicies, IWorkspaceResponseDelivery, IAtomicSchedulingStorage
{
    private readonly Guid administrator, team;
    private SchedulingSnapshot snapshot = SchedulingSnapshot.Empty;
    internal bool ActiveAdmin { get; set; } = true;
    internal Action? BeforeDelivery { get; set; }
    internal WorkspaceProviderPolicy? Policy { get; set; }

    internal Store(Guid administrator, Guid team, Guid foreign)
    {
        (this.administrator, this.team) = (administrator, team);
        Change(tx => tx.BootstrapWorkspace(team, administrator));
        Change(tx => tx.BootstrapWorkspace(foreign, Guid.NewGuid()));
        var money = new ResourceKey(ResourceKind.MonetarySpend, "USD");
        Change(tx =>
        {
            foreach (var resource in new[] { new(ResourceKind.ConcurrentExecutions), new(ResourceKind.OutputTokens), money })
            {
                tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, resource, 20));
                tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, "fixture", resource, 20));
            }
            tx.Configure(CapacityDefinition.WorkspaceFunding(Guid.NewGuid(), team, money, 20));
            tx.Configure(CapacityDefinition.WorkspaceFunding(Guid.NewGuid(), foreign, money, 20));
            return SchedulingStatus.Applied;
        });
    }
    internal void RemoveWorkspaceLimit() => snapshot = snapshot with
        { Accounts = [.. snapshot.Accounts.Where(account => account.Definition.WorkspaceFundingOwner != team)] };

    private void Change(Func<SchedulingTransaction, SchedulingStatus> transition)
    {
        var tx = SchedulingTransaction.ReadAtCurrentTime(snapshot, TimeProvider.System);
        if (transition(tx) != SchedulingStatus.Applied) throw new InvalidOperationException("The fixture change was refused.");
        snapshot = tx.Snapshot;
    }
    internal void Enrol(decimal usd) => Change(tx => tx.ChangeMemberCredit(team, administrator, administrator,
        new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, usd, "fixture")));
    internal void TopUp(decimal usd) => Change(tx => tx.ChangeMemberCredit(team, administrator, administrator,
        new(Guid.NewGuid(), MemberCreditChange.TopUp, usd, "fixture")));

    private bool Authorized(Guid workspace, Guid actor, Func<bool> current) =>
        workspace == team && actor == administrator && ActiveAdmin && current();
    public Task<WorkspaceProviderPolicyResult> ReadWorkspaceProviderPolicyAsync(Guid workspace, Guid actor, Func<bool> current,
        CancellationToken token) => Task.FromResult<WorkspaceProviderPolicyResult>(Authorized(workspace, actor, current) ? new(200, Policy) : new(404));
    public Task<WorkspaceProviderPolicyResult> SetWorkspaceProviderPolicyAsync(Guid workspace, Guid actor, Guid deployment,
        string grantRevision, string installationRevision, ImmutableArray<string> installationProviders, WorkspaceProviderChange change,
        Func<bool> current, CancellationToken token) => throw new InvalidOperationException("Readiness must not change policy.");
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default) =>
        throw new InvalidOperationException("Readiness must not open a scheduling transaction.");
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(snapshot);
    public async Task<SchedulingStatus> DeliverCheckedResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> current, Func<Func<bool>, CancellationToken, Task> begin, CancellationToken token)
    {
        BeforeDelivery?.Invoke();
        if (projection is not WorkspaceProjection.ProviderPolicy policy || !Authorized(policy.Workspace, actor, current)) return SchedulingStatus.Denied;
        await begin(() => Authorized(policy.Workspace, actor, current), token);
        return SchedulingStatus.Applied;
    }
    public Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> current, Func<CancellationToken, Task> begin, CancellationToken token) =>
        DeliverCheckedResponseAsync(actor, projection, payload, current, (_, ct) => begin(ct), token);
}
