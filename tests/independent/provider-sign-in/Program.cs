using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Confluxor.Core;
using Confluxor.Core.Observability;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

// The guard and its provider are synthetic. No provider, account or credential is used.
if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This fixture uses POSIX installation grants.");
const string route = "/api/v1/platform/providers/sign-in";
var owner = Guid.NewGuid();
var other = Guid.NewGuid();
// The default macOS temporary folder goes through a link, which the grant reader refuses.
var folder = Directory.CreateDirectory(Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : Path.GetTempPath(),
    "provider-sign-in-" + Guid.NewGuid().ToString("N")), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
var grantPath = Path.Combine(folder.FullName, "grants.json");
var activation = InstallationGrantActivation.First;
var count = 0;
var aborted = CancellationToken.None;
string[] both = [InstallationManagementApi.ProviderSignInRead, InstallationManagementApi.ProviderSignInManage];

try
{
    Environment.SetEnvironmentVariable("CONFLUXOR_MANAGEMENT_INSTALLATION_GRANTS_FILE", grantPath);
    Grants(both);
    var journal = new Journal();
    var links = new Links(owner, other);
    var issuer = new FixtureIssuer();
    var guard = new SyntheticGuard(id => journal.Rows.Any(row => row.Request == id && row.Outcome == GovernanceOutcome.Unconfirmed));
    await using var registry = new ProviderRegistry();
    await using var app = await Start(guard);
    using var http = Client(app);

    var initial = await Status();
    Check(initial is { Code: 200, State: "signed-out", Attempt: null, Last: null }, "The owner reads the signed-out state");
    Check(!initial.Body.Contains(SyntheticGuard.Secret), "The status holds nothing that belongs to the guard");
    Check(initial.Body.Contains("\"activationPending\":false"), "The status says whether activation is pending");

    // Authority
    Check((await Send(HttpMethod.Get, "", token: "none")).Code == 401 && (await Send(HttpMethod.Get, "", token: "unscoped")).Code == 401,
        "A missing identity or scope is refused");
    Check((await Send(HttpMethod.Get, "", token: "other")).Code == 403 && (await Act("start", Guid.NewGuid(), initial.Revision, "other")).Code == 403,
        "Another principal with the same grants and scopes cannot read or use the owner's sign-in");
    foreach (var action in new[] { "start", "confirm", "sign-out", "cancel" })
        Check((await Act(action, Guid.NewGuid(), initial.Revision, "reader")).Code == 401, $"The read scope cannot use {action}");
    Grants([InstallationManagementApi.ProviderSignInRead]);
    Check((await Status()).Code == 200, "The read grant reads the status");
    foreach (var action in new[] { "start", "confirm", "sign-out", "cancel" })
        Check((await Act(action, Guid.NewGuid(), initial.Revision)).Code == 403, $"The read grant alone cannot use {action}");
    Grants([InstallationManagementApi.ProviderSignInManage]);
    Check((await Status()).Code == 403 && (await Act("start", Guid.NewGuid(), initial.Revision)).Code == 403, "The manage grant needs the read grant");
    Grants(both);
    Check(guard.Requests.IsEmpty, "No refused caller reached the guard");

    // Input
    var id = Guid.NewGuid();
    foreach (var body in new[]
    {
        "", "{}", Body(new { version = 2, operation = id, expectedRevision = initial.Revision }),
        Body(new { version = 1, operation = Guid.Empty, expectedRevision = initial.Revision }), Body(new { version = 1, operation = id }),
        Body(new { version = 1, operation = id, expectedRevision = "short" }),
        Body(new { version = 1, operation = id, expectedRevision = initial.Revision, credential = "x" })
    })
        Check((await Send(HttpMethod.Post, "/start", body)).Code == 400, "An invalid request is refused: " + (body.Length == 0 ? "empty" : body.Replace(initial.Revision, "R").Replace(id.ToString(), "ID")));
    Check((await Send(HttpMethod.Post, "/cancel", Body(new { version = 1, operation = id, expectedRevision = initial.Revision }))).Code == 400,
        "Cancel names a sign-in and no revision");
    // Without a route the server closes the connection unannounced, so this request does not share one.
    using (var apart = Client(app))
        Check((await Send(HttpMethod.Post, "/renew", Body(new { version = 1, operation = id, expectedRevision = initial.Revision }), client: apart)).Code == 404,
            "An unknown action has no route");
    Check(guard.Requests.IsEmpty, "No invalid request reached the guard");

    // Sign in
    var first = Guid.NewGuid();
    var opened = await Act("start", first, initial.Revision);
    Check(opened is { Code: 200, State: "signed-out", Kind: "sign-in" } && opened.Attempt == first, "A sign-in opens and leaves the state signed out until it completes");
    Check(guard.Requests.Count == 1 && !guard.ActedWithoutIntent, "The journal holds the intent before the guard acts");
    await Sealed(first, opened);
    Check(Outcomes(first) is [GovernanceOutcome.Unconfirmed, GovernanceOutcome.Resolved, GovernanceOutcome.Unconfirmed, GovernanceOutcome.Resolved] &&
        journal.Rows.Where(row => row.Request == first).All(row => row.Actor == owner && row.Adapter == GovernanceAdapter.Credentials) &&
        journal.Rows.Last(row => row.Request == first).ArtifactDigest == Hash(opened.Body),
        "The journal records the effect and then seals the answer that was sent");
    var repeated = await Act("start", first, initial.Revision);
    Check(repeated.Code == 200 && repeated.Attempt == first && guard.Opened == 1, "A repeated request opens nothing new");
    var second = Guid.NewGuid();
    Check((await Act("start", second, opened.Revision)).Code == 409 && guard.Opened == 1 && Outcomes(second)[^1] == GovernanceOutcome.Conflict,
        "A second sign-in cannot open beside the first and is recorded as a conflict");
    Check((await Act("sign-out", first, opened.Revision)).Code == 409, "One operation ID cannot serve two different requests");
    Check((await Act("cancel", Guid.NewGuid())).Code == 409 && (await Status()).Attempt == first, "Cancel cannot end a sign-in that it does not name");
    var cancelled = await Act("cancel", first);
    Check(cancelled is { Code: 200, State: "signed-out", Attempt: null, Last: "cancelled" }, "Cancel ends the named sign-in");
    guard.Finish(first, "completed");
    Check((await Status()) is { State: "signed-out", Last: "cancelled" }, "A late result of a cancelled sign-in is discarded");

    var race = await Status();
    var together = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Act("start", Guid.NewGuid(), race.Revision)));
    Check(together.Count(reply => reply.Code == 200) == 1 && together.Count(reply => reply.Code == 409) == 7 && guard.Opened == 2,
        "Of eight simultaneous sign-ins exactly one opens");
    guard.Finish((await Status()).Attempt!.Value, "completed");
    Check((await Status()) is { State: "confirmation-needed", Attempt: null, Last: "completed", ConfirmBy: null },
        "A completed sign-in is not active before the owner confirms the account limits");

    // Renew
    foreach (var state in new[] { "confirmation-needed", "sign-in-needed" })
    {
        guard.Set(state);
        var due = await Status();
        var again = Guid.NewGuid();
        Check(due.State == state && (await Act("start", again, due.Revision)).State == state, $"The owner can sign in again when the state is {state}");
        guard.Finish(again, "completed");
        Check((await Status()) is { State: "confirmation-needed", Last: "completed", ConfirmBy: null }, $"Signing in again from {state} still needs the owner's confirmation");
    }
    var confirmation = Guid.NewGuid();
    Check((await Act("confirm", confirmation, initial.Revision)).Code == 409, "An old page cannot ask for the confirmation");
    var asked = await Act("confirm", confirmation, (await Status()).Revision);
    Check(asked is { State: "confirmation-needed", Kind: "confirm" } && asked.Attempt == confirmation,
        "Asking for the confirmation opens a request of its own kind and does not confirm anything by itself");
    Check((await Act("start", Guid.NewGuid(), asked.Revision)).Code == 409 && (await Act("confirm", Guid.NewGuid(), asked.Revision)).Code == 409,
        "No other request opens beside an open confirmation");
    Check((await Act("cancel", confirmation)).Code == 409 && (await Status()).Attempt == confirmation, "Cancel ends a sign-in, not a confirmation");
    guard.Finish(confirmation, "declined");
    Check((await Status()) is { State: "confirmation-needed", Attempt: null, Last: "declined", LastKind: "confirm" }, "A declined confirmation is reported and changes nothing else");
    confirmation = Guid.NewGuid();
    await Act("confirm", confirmation, (await Status()).Revision);
    guard.Finish(confirmation, "completed");
    Check((await Status()) is { State: "signed-in", ConfirmBy: not null, Last: "completed", LastKind: "confirm" }, "The owner's confirmation makes the sign-in active and sets the next date");
    guard.Set("sign-in-needed");
    Check((await Act("confirm", Guid.NewGuid(), (await Status()).Revision)).Code == 409, "A confirmation cannot replace a sign-in that is needed");
    guard.Set("signed-in");
    foreach (var result in new[] { "timed-out", "declined", "different-account", "failed" })
    {
        var attempt = Guid.NewGuid();
        await Act("start", attempt, (await Status()).Revision);
        guard.Finish(attempt, result);
        Check((await Status()) is { State: "signed-in", Attempt: null } after && after.Last == result, $"A sign-in that ended as {result} leaves the earlier one active");
    }

    // Sign out
    Check((await Act("sign-out", Guid.NewGuid(), initial.Revision)).Code == 409 && (await Status()).State == "signed-in",
        "An old page cannot sign out a newer sign-in");
    var pending = Guid.NewGuid();
    var beside = await Act("start", pending, (await Status()).Revision);
    Check((await Act("confirm", Guid.NewGuid(), beside.Revision)).Code == 409 && (await Status()).Attempt == pending, "No confirmation opens beside an open sign-in");
    var leaving = await Act("sign-out", Guid.NewGuid(), beside.Revision);
    Check(leaving is { Code: 200, State: "signing-out", Attempt: null }, "Sign-out ends an open sign-in and reports that it is still in progress");
    guard.Finish(pending, "completed");
    Check((await Status()).State == "signing-out" && (await Act("start", Guid.NewGuid(), (await Status()).Revision)).Code == 409,
        "While signing out, a late result is discarded and a new sign-in is refused");
    guard.Restart();
    var resumed = await Status();
    Check(resumed.State == "signing-out" && (await Act("start", Guid.NewGuid(), resumed.Revision)).Code == 409,
        "A guard that restarts while signing out still reports it and refuses a new sign-in");
    guard.Set("signing-out", "unconfirmed");
    Check((await Status()) is { State: "signing-out", RemoteSignOut: "unconfirmed" }, "A sign-out that the provider did not confirm can be reported before sign-out finishes");
    guard.Set("signed-out", "unconfirmed");
    Check((await Status()) is { State: "signed-out", RemoteSignOut: "unconfirmed" }, "Signed out is reported only after the guard finished, and says that the provider did not confirm");
    guard.Restart();
    Check((await Status()) is { State: "signed-out", RemoteSignOut: "unconfirmed" }, "A restart keeps the unconfirmed sign-out");
    guard.Set("signed-out", "confirmed");
    Check((await Status()) is { State: "signed-out", RemoteSignOut: "confirmed" }, "A sign-out that the provider confirmed is reported as such");

    var next = Guid.NewGuid();
    guard.Set("signed-out", "unconfirmed");
    Check((await Act("start", next, (await Status()).Revision)).RemoteSignOut == "unconfirmed", "An open sign-in keeps the unconfirmed sign-out");
    guard.Finish(next, "completed");
    Check((await Status()) is { State: "confirmation-needed", RemoteSignOut: null }, "The next completed sign-in clears it");
    guard.Set("signed-out");

    // Restart
    var interrupted = Guid.NewGuid();
    var earlier = await Status();
    await Act("start", interrupted, earlier.Revision);
    guard.Restart();
    Check((await Status()) is { State: "signed-out", Attempt: null, Last: null }, "After a restart the open sign-in is gone and the earlier state remains");
    Check((await Act("start", interrupted, earlier.Revision)).Code == 409 && (await Act("cancel", interrupted)).Code == 409,
        "After a restart an old request or cancel is refused");

    // Unavailable and untrusted guard answers
    var known = await Status();
    foreach (var (name, change) in new (string, Func<ProviderSignInStatus, ProviderSignInStatus>)[]
    {
        ("unknown state", value => value with { State = "ready" }), ("invalid revision", value => value with { Revision = SyntheticGuard.Secret }),
        ("unknown result", value => value with { LastAttempt = new("sign-in", Guid.NewGuid(), SyntheticGuard.Secret) }),
        ("remote sign-out while signed in", value => value with { State = "signed-in", RemoteSignOut = "unconfirmed" }),
        ("unknown remote sign-out", value => value with { RemoteSignOut = SyntheticGuard.Secret }),
        ("open sign-in while signing out", value => value with { State = "signing-out", Attempt = new("sign-in", Guid.NewGuid(), DateTimeOffset.UtcNow) }),
        ("unknown kind of open request", value => value with { Attempt = new(SyntheticGuard.Secret, Guid.NewGuid(), DateTimeOffset.UtcNow) }),
        ("unknown kind of result", value => value with { LastAttempt = new(SyntheticGuard.Secret, Guid.NewGuid(), "failed") })
    })
    {
        guard.Distort = change;
        var reply = await Send(HttpMethod.Get, "");
        Check(reply == (503, ""), "The Worker reports an unavailable status and repeats nothing for: " + name);
    }
    guard.Distort = null;
    var uncertain = Guid.NewGuid();
    guard.Failure = () => new IOException(SyntheticGuard.Secret);
    Check(await Send(HttpMethod.Get, "") == (503, "") && await Send(HttpMethod.Post, "/start", Command(uncertain, known.Revision)) == (503, ""),
        "A guard failure is unavailable, never signed out, and its message is not sent");
    Check(journal.Rows.Any(row => row.Outcome == GovernanceOutcome.Unavailable && row.Adapter == GovernanceAdapter.Credentials),
        "A status that could not be read is recorded as unavailable");
    Check(journal.Rows.Last(row => row.Request == uncertain).Outcome == GovernanceOutcome.Unconfirmed, "An action without an answer stays unconfirmed in the journal");
    guard.Failure = null;
    guard.Silent = true;
    Check((await Send(HttpMethod.Get, "")).Code == 503, "A silent guard is unavailable after the deadline");
    Check((await Act("start", uncertain, known.Revision)).Code == 503 && Outcomes(uncertain)[^1] == GovernanceOutcome.Unconfirmed,
        "An action that a silent guard never answers ends after the deadline and stays unconfirmed");
    guard.Silent = false;
    var recovered = await Act("start", uncertain, known.Revision);
    Check(recovered.Attempt == uncertain, "The same request succeeds when the guard is back");
    await Sealed(uncertain, recovered);

    // Authority that changes during a request
    var blocked = Guid.NewGuid();
    var calls = guard.Requests.Count;
    journal.Appended = row => links.Withdrawn = row.Request == blocked;
    Check((await Act("cancel", blocked)).Code == 403 && guard.Requests.Count == calls && Outcomes(blocked)[^1] == GovernanceOutcome.Denied,
        "An identity withdrawn after the intent is recorded cannot reach the guard");
    journal.Appended = null;
    links.Withdrawn = false;
    guard.Acted = () => issuer.ReadWithdrawn = true;
    Check(await Send(HttpMethod.Post, "/cancel", Command(uncertain, null)) == (403, "") && Outcomes(uncertain).TakeLast(4).SequenceEqual(
        [GovernanceOutcome.Unconfirmed, GovernanceOutcome.Resolved, GovernanceOutcome.Unconfirmed, GovernanceOutcome.Denied]),
        "Authority withdrawn after the guard acted withholds the answer and keeps the effect on record");
    issuer.ReadWithdrawn = false;
    Exception? refused = null;
    guard.Acted = () => { try { Grants(both); } catch (IOException error) { refused = error; } };
    Check((await Act("cancel", uncertain)).Code == 200 && refused is not null, "Grants cannot change while the guard acts");
    guard.Acted = null;

    // A caller that disconnects after the guard answered
    foreach (var (outcome, revision) in new[] { (GovernanceOutcome.Resolved, (await Status()).Revision), (GovernanceOutcome.Conflict, known.Revision) })
    {
        var left = Guid.NewGuid();
        using var caller = new CancellationTokenSource();
        var disconnected = false;
        journal.Appending = row =>
        {
            if (row.Request != left || row.Outcome != outcome) return;
            caller.Cancel();
            disconnected = aborted.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
        };
        try { await Send(HttpMethod.Post, "/start", Command(left, revision), caller: caller.Token); }
        catch (OperationCanceledException) { }
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!Volatile.Read(ref disconnected) || Outcomes(left).Length < 2) await Task.Delay(10, limit.Token);
        Check(Outcomes(left)[^1] == outcome, $"The journal keeps a {outcome} answer when the caller disconnects before it is saved");
    }
    journal.Appending = null;

    Check(!journal.Rows.Any(row => JsonSerializer.Serialize(row).Contains(SyntheticGuard.Secret)), "The journal holds nothing that belongs to the guard");

    // Without a guard
    await using var bare = await Start(null);
    using var plain = Client(bare);
    using var probe = new HttpRequestMessage(HttpMethod.Get, route);
    probe.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "owner");
    using var missing = await plain.SendAsync(probe);
    Check(missing.StatusCode == HttpStatusCode.NotFound, "An installation without a guard has no sign-in route");
    await bare.StopAsync();
    await app.StopAsync();
    Console.WriteLine($"Provider sign-in checks: {count} passed, 0 failed, 0 skipped.");

    async Task<WebApplication> Start(IProviderSignInGuard? selected)
    {
        var identity = new ManagementIdentity(new(links, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical,
            CryptoRequirement.Classical), TimeProvider.System), [issuer], "management");
        var config = ManagementOperationalConfiguration.Read(key => key == "CONFLUXOR_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID" ? owner.ToString("D") : null);
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
        builder.Services.AddRouting();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options => { options.Limits.MaxRequestBodySize = 0; options.Listen(IPAddress.Loopback, 0); });
        var built = builder.Build();
        built.Use((context, next) => { aborted = context.RequestAborted; return next(context); });
        InstallationManagementApi.MapWithInfrastructure(built, identity, journal, config, null, _ => Task.FromResult(true),
            _ => CryptoEvidence.VerifiedClassical, registry, _ => null, null, null, null, null, signInGuard: selected);
        await built.StartAsync();
        return built;
    }
    async Task<(int Code, string Body)> Send(HttpMethod method, string path, string? body = null, string token = "owner", HttpClient? client = null,
        CancellationToken caller = default)
    {
        using var message = new HttpRequestMessage(method, route + path);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body != null) message.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await (client ?? http).SendAsync(message, caller);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }
    GovernanceOutcome[] Outcomes(Guid operation) => journal.Rows.Where(row => row.Request == operation).Select(row => row.Outcome).ToArray();
    // The journal seals an answer after the caller received it.
    async Task Sealed(Guid operation, Reply reply)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (journal.Rows.Last(row => row.Request == operation) is var row &&
            (row.Outcome != GovernanceOutcome.Resolved || row.ArtifactDigest != Hash(reply.Body))) await Task.Delay(10, limit.Token);
    }
    async Task<Reply> Status() => Reply.Read(await Send(HttpMethod.Get, ""));
    async Task<Reply> Act(string effect, Guid operation, string? revision = null, string token = "owner") =>
        Reply.Read(await Send(HttpMethod.Post, "/" + effect, Command(operation, revision), token));
}
finally
{
    Environment.SetEnvironmentVariable("CONFLUXOR_MANAGEMENT_INSTALLATION_GRANTS_FILE", null);
    folder.Delete(true);
}

static string Body(object value) => JsonSerializer.Serialize(value);
static string Command(Guid operation, string? revision) => revision is null ? Body(new { version = 1, operation }) :
    Body(new { version = 1, operation, expectedRevision = revision });
static string Hash(string body) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
static HttpClient Client(WebApplication app) => new(new SocketsHttpHandler { UseProxy = false })
{
    BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()),
    Timeout = TimeSpan.FromSeconds(15)
};
void Check(bool expected, string description)
{
    if (!expected) throw new InvalidOperationException(description);
    Console.WriteLine("PASS " + description);
    count++;
}
void Grants(string[] granted)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment = owner,
        grants = new[] { owner, other }.SelectMany(principal => granted.Select(operation => new { principal, operation })) });
    File.WriteAllBytes(grantPath, bytes);
    activation = InstallationGrantActivation.Activate(grantPath, owner, activation, Convert.ToHexStringLower(SHA256.HashData(bytes))).ToString("D");
}

sealed record Reply(int Code, string Body, string Revision, string? State, Guid? Attempt, string? Last, string? ConfirmBy, string? RemoteSignOut,
    string? Kind, string? LastKind)
{
    internal static Reply Read((int Code, string Body) reply)
    {
        if (reply.Code != 200) return new(reply.Code, reply.Body, "", null, null, null, null, null, null, null);
        using var document = JsonDocument.Parse(reply.Body);
        var root = document.RootElement;
        var attempt = root.GetProperty("attempt");
        var last = root.GetProperty("lastAttempt");
        return new(200, reply.Body, root.GetProperty("revision").GetString()!, root.GetProperty("state").GetString(),
            attempt.ValueKind == JsonValueKind.Null ? null : attempt.GetProperty("operation").GetGuid(),
            last.ValueKind == JsonValueKind.Null ? null : last.GetProperty("result").GetString(), root.GetProperty("confirmByUtc").GetString(),
            root.GetProperty("remoteSignOut").GetString(),
            attempt.ValueKind == JsonValueKind.Null ? null : attempt.GetProperty("kind").GetString(),
            last.ValueKind == JsonValueKind.Null ? null : last.GetProperty("kind").GetString());
    }
}

/// <summary>A synthetic guard with the rules agreed for the shared design. It has no provider and no credential.</summary>
sealed class SyntheticGuard(Func<Guid, bool> intended) : IProviderSignInGuard
{
    internal const string Secret = "synthetic-guard-private";
    private readonly Lock sync = new();
    private readonly Dictionary<Guid, ProviderSignInRequest> seen = [];
    private ProviderSignInStatus status = new(Next(), "signed-out", null, null, null, null);
    internal ConcurrentQueue<ProviderSignInRequest> Requests { get; } = new();
    internal int Opened { get; private set; }
    internal bool ActedWithoutIntent { get; private set; }
    internal bool Silent { get; set; }
    internal Action? Acted { get; set; }
    internal Func<Exception>? Failure { get; set; }
    internal Func<ProviderSignInStatus, ProviderSignInStatus>? Distort { get; set; }

    public async Task<ProviderSignInStatus> ReadAsync(CancellationToken token)
    {
        if (Silent) await Task.Delay(Timeout.Infinite, token);
        if (Failure is { } failure) throw failure();
        lock (sync) return Distort?.Invoke(status) ?? status;
    }

    public async Task<ProviderSignInStatus?> RequestAsync(ProviderSignInRequest request, CancellationToken token)
    {
        if (Silent) await Task.Delay(Timeout.Infinite, token);
        await Task.Yield();
        if (Failure is { } failure) throw failure();
        ActedWithoutIntent |= !intended(request.Operation);
        Requests.Enqueue(request);
        var answer = Apply(request);
        Acted?.Invoke();
        return answer;
    }

    private ProviderSignInStatus? Apply(ProviderSignInRequest request)
    {
        lock (sync)
        {
            if (request.Action == ProviderSignInAction.Cancel)
            {
                if (status.Attempt is { Kind: "sign-in" } open && open.Operation == request.Operation) Close("cancelled");
                return status.LastAttempt?.Operation == request.Operation ? status : null;
            }
            if (seen.TryGetValue(request.Operation, out var earlier)) return earlier == request ? status : null;
            if (request.ExpectedRevision != status.Revision || status.State == "signing-out") return null;
            if (request.Action == ProviderSignInAction.SignIn)
            {
                if (status.Attempt is not null) return null;
                status = status with { Revision = Next(), Attempt = new("sign-in", request.Operation, DateTimeOffset.UtcNow.AddMinutes(10)) };
                Opened++;
            }
            else if (request.Action == ProviderSignInAction.Confirm)
            {
                if (status.Attempt is not null || status.State is not ("signed-in" or "confirmation-needed")) return null;
                status = status with { Revision = Next(), Attempt = new("confirm", request.Operation, DateTimeOffset.UtcNow.AddMinutes(10)) };
            }
            else
            {
                if (status.Attempt is not null) Close("cancelled");
                status = status with { Revision = Next(), State = "signing-out", ConfirmByUtc = null };
            }
            seen.Add(request.Operation, request);
            return status;
        }
    }

    internal void Finish(Guid operation, string result)
    {
        lock (sync)
        {
            if (status.Attempt?.Operation != operation) return;
            var kind = status.Attempt.Kind;
            Close(result);
            if (result != "completed") return;
            status = kind == "confirm" ? status with { State = "signed-in", ConfirmByUtc = DateTimeOffset.UtcNow.AddDays(30) } :
                status with { State = "confirmation-needed", ConfirmByUtc = null, RemoteSignOut = null };
        }
    }

    internal void Set(string state, string? remoteSignOut = null)
    {
        lock (sync) status = status with { Revision = Next(), State = state, ConfirmByUtc = null, RemoteSignOut = remoteSignOut };
    }

    /// <summary>A restart forgets the operations and the open sign-in. The revision is always new.</summary>
    internal void Restart()
    {
        lock (sync)
        {
            seen.Clear();
            status = status with { Revision = Next(), Attempt = null, LastAttempt = null };
        }
    }

    private void Close(string result) =>
        status = status with { Revision = Next(), LastAttempt = new(status.Attempt!.Kind, status.Attempt.Operation, result), Attempt = null };
    private static string Next() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
}

sealed class Links(Guid owner, Guid other) : IApiIdentityLinks
{
    internal volatile bool Withdrawn;
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer != "fixture" || Withdrawn ? null :
        subject == "owner" ? new(owner, ApiIdentityKind.User) : subject == "other" ? new(other, ApiIdentityKind.User) : null;
}

sealed class FixtureIssuer : IApiIssuerAdapter
{
    internal volatile bool ReadWithdrawn;
    public string Issuer => "fixture";
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        string[] scopes = bearer switch
        {
            "owner" when ReadWithdrawn => [InstallationManagementApi.ProviderSignInManageScope],
            "owner" or "other" => [InstallationManagementApi.ProviderSignInReadScope, InstallationManagementApi.ProviderSignInManageScope],
            "reader" => [InstallationManagementApi.ProviderSignInReadScope],
            "unscoped" => ["platform:providers:read"],
            _ => []
        };
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return scopes.Length == 0 ? null : new(Issuer, bearer == "other" ? "other" : "owner", "management", scopes.ToImmutableArray(),
            now, now, now.AddMinutes(2), CryptoEvidence.VerifiedClassical);
    }
}

sealed class Journal : IGovernanceDecisionJournal
{
    internal Action<GovernanceAttribution>? Appending;
    internal Action<GovernanceAttribution>? Appended;
    internal ConcurrentQueue<GovernanceAttribution> Rows { get; } = new();
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution entry, SecurityDecision classification, CancellationToken token)
    {
        Appending?.Invoke(entry);
        token.ThrowIfCancellationRequested();
        Rows.Enqueue(entry);
        Appended?.Invoke(entry);
        return Task.CompletedTask;
    }
}
