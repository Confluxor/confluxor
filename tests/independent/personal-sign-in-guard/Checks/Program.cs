using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Confluxor.Core;
using Confluxor.Core.Observability;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

// The Worker's connection against the guard's real parts in a second process. OpenAI and the owner are simulated.
if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The guard uses a POSIX private socket.");
var count = 0;
var installation = Guid.NewGuid();
var me = PosixPrivateStorage.User;
const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
// A short path: a private socket's name may use at most 104 bytes on macOS, and no part of it may be a link.
var root = Directory.CreateDirectory(Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : "/tmp",
    "sg-" + Guid.NewGuid().ToString("N")[..12]), Private).FullName;
var sockets = Directory.CreateDirectory(Path.Combine(root, "s"), Private).FullName;
var kept = Directory.CreateDirectory(Path.Combine(root, "k"), Private).FullName;
var socket = Path.Combine(sockets, "guard.sock");
var baseFolder = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
var host = Path.GetFullPath(Path.Combine(baseFolder, "..", "..", "..", "..", "GuardHost",
    Path.GetRelativePath(Path.Combine(baseFolder, "..", "..", ".."), baseFolder), "Confluxor.CredentialGuard.Checks.dll"));

Process? guardProcess = null;
try
{
    var guard = new PersonalGuardSignIn(new PersonalGuardClient(socket, me), false);
    await Refused(() => guard.ReadAsync(default), PersonalGuardRefusal.Unreachable, "Without a guard nothing is reported");

    guardProcess = Process.Start(new ProcessStartInfo("dotnet", [host, sockets, kept, installation.ToString()])
    { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false })!;
    Require(await Line() == "ready", "The guard did not start.");

    var signedOut = await Read();
    Check(signedOut is { State: "signed-out", Attempt: null, LastAttempt: null, ConfirmByUtc: null, RemoteSignOut: null },
        "The guard's signed-out status is read");
    await Refused(() => new PersonalGuardSignIn(new PersonalGuardClient(socket, me + 1), false).ReadAsync(default),
        PersonalGuardRefusal.OtherAccount, "A listener under another account is refused");

    var first = Guid.NewGuid();
    var opened = await Ask(ProviderSignInAction.SignIn, first, signedOut.Revision);
    Check(opened is { Attempt: { Kind: "sign-in" } attempt } && attempt.Operation == first && attempt.ExpiresAtUtc > DateTimeOffset.UtcNow,
        "A sign-in opens with its operation and deadline");
    Check(await guard.RequestAsync(new(ProviderSignInAction.SignIn, Guid.NewGuid(), signedOut.Revision), default) is null,
        "A stale revision is a conflict");
    Check(await guard.RequestAsync(new(ProviderSignInAction.SignIn, Guid.NewGuid(), opened!.Revision), default) is null &&
        (await Read()).Attempt?.Operation == first, "A second sign-in is a conflict and the first stays open");
    var cancelled = await Ask(ProviderSignInAction.Cancel, first, null);
    Check(cancelled is { Attempt: null, LastAttempt: { Kind: "sign-in", Result: "cancelled" }, State: "signed-out" },
        "Cancel ends the named sign-in");

    var second = Guid.NewGuid();
    await Ask(ProviderSignInAction.SignIn, second, cancelled!.Revision);
    await Owner("approve");
    var unconfirmed = await Read();
    Check(unconfirmed is { State: "confirmation-needed", Attempt: null, LastAttempt.Result: "completed" },
        "An approved sign-in still needs the owner's confirmation");

    await Ask(ProviderSignInAction.Confirm, Guid.NewGuid(), unconfirmed.Revision);
    await Owner("decline");
    var declined = await Read();
    Check(declined is { State: "confirmation-needed", LastAttempt: { Kind: "confirm", Result: "declined" } }, "A declined confirmation is reported");

    await Ask(ProviderSignInAction.Confirm, Guid.NewGuid(), declined.Revision);
    await Owner("approve");
    var signedIn = await Read();
    Check(signedIn is { State: "signed-in", LastAttempt: { Kind: "confirm", Result: "completed" } } &&
        signedIn.ConfirmByUtc > DateTimeOffset.UtcNow.AddDays(29), "A confirmation makes the sign-in active with its next date");

    await Ask(ProviderSignInAction.SignOut, Guid.NewGuid(), signedIn.Revision);
    var ended = await Read();
    for (var turn = 0; ended.State == "signing-out" && turn < 500; turn++)
    {
        await Task.Delay(20);
        ended = await Read();
    }
    Check(ended is { State: "signed-out", RemoteSignOut: "confirmed" }, "Sign-out reaches signed out and reports that OpenAI confirmed it");

    // Answers that are not a status. A plain socket stands in for the guard.
    var other = Path.Combine(root, "o.sock");
    using (var stub = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
    {
        stub.Bind(new UnixDomainSocketEndPoint(other));
        stub.Listen(8);
        var stubbed = new PersonalGuardSignIn(new PersonalGuardClient(other, me), false);
        async Task<Exception> Failure(string? reply, CancellationToken token = default)
        {
            var served = Task.Run(async () =>
            {
                using var peer = await stub.AcceptAsync();
                var buffer = new byte[4096];
                if (await peer.ReceiveAsync(buffer) == 0) return;
                if (reply is null) { while (await peer.ReceiveAsync(buffer) > 0) { } return; }
                var message = Encoding.UTF8.GetBytes(reply);
                var frame = new byte[message.Length + 4];
                BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)message.Length);
                message.CopyTo(frame, 4);
                await peer.SendAsync(frame);
            });
            try { await stubbed.RequestAsync(new(ProviderSignInAction.SignOut, Guid.NewGuid(), new string('a', 64)), token); }
            catch (Exception error) { await served.WaitAsync(TimeSpan.FromSeconds(30)); return error; }
            throw new InvalidOperationException("The answer was accepted: " + reply);
        }
        foreach (var refused in new[] { "busy", "unavailable", "not-permitted", "invalid-request" })
            Check(await Failure($$"""{"version":1,"refused":"{{refused}}"}""") is PersonalGuardRefusal one && one.Reason == "guard-" + refused,
                $"A {refused} refusal is a failure, not a conflict");
        const string status = "\"revision\":\"r\",\"state\":\"signed-out\",\"confirmBy\":null,\"attempt\":null,\"lastAttempt\":null,\"remoteSignOut\":null";
        foreach (var (name, reply) in new[]
        {
            ("with an extra field", """{"version":1,"details":{""" + status + ""","accessToken":"x"}}"""),
            ("without a field", """{"version":1,"details":{"revision":"r","state":"signed-out"}}"""),
            ("without details", """{"version":1}""")
        })
            Check(await Failure(reply) is PersonalGuardRefusal { Reason: PersonalGuardRefusal.InvalidAnswer }, $"A status {name} is refused");
        using (var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300)))
            Check(await Failure(null, cancel.Token) is OperationCanceledException, "The caller's cancellation ends the wait");
        Check(await Failure(null) is PersonalGuardRefusal { Reason: PersonalGuardRefusal.Timeout }, "A silent guard is a timeout");
    }

    // The installer's settings, and when the Worker uses them
    var settings = Path.Combine(root, "service.json");
    var sender = Directory.CreateDirectory(Path.Combine(root, "d"), Private).FullName;
    File.WriteAllText(settings, JsonSerializer.Serialize(new
    {
        version = 1, purpose = "confluxor-personal-sender-service-v1", deployment = installation, profile = (string?)null,
        ownerUserId = me, senderUserId = me + 1, guardUserId = me + 2, senderDirectory = sender, guardSocketDirectory = sockets
    }));
    File.SetUnixFileMode(settings, UnixFileMode.UserRead);
    var values = new Dictionary<string, string> { [PersonalGuardSignIn.SettingsVariable] = settings };
    PersonalGuardSignIn? Select(bool managed, Guid deployment, uint user, uint installer) =>
        PersonalGuardSignIn.Select(name => values.GetValueOrDefault(name), managed, deployment, user, installer);
    Check(Select(true, installation, me, me) is { ActivationPending: true },
        "A managed installation uses the guard that the settings name, and without a route it waits for activation");
    Check(Select(false, installation, me, me) is null, "Another installation mode has no sign-in");
    Check(Throws(() => Select(true, Guid.NewGuid(), me, me)), "Settings of another installation are refused");
    Check(Throws(() => Select(true, installation, me + 7, me)), "Settings of another owner are refused");
    Check(Throws(() => Select(true, installation, me, 0)) || me == 0, "Settings that the installer did not write are refused");
    values[PersonalCatalogueSelection.SenderRouteVariable] = Path.Combine(root, "no-route.json");
    Check(Throws(() => Select(true, installation, me, me)), "A named sender route that cannot be trusted is refused");
    values.Remove(PersonalCatalogueSelection.SenderRouteVariable);
    values["CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_DIRECTORY"] = sender;
    Check(Throws(() => Select(true, installation, me, me)), "The sender that keeps its own token is refused beside the guard");
    values.Clear();
    Check(Select(true, installation, me, me) is null, "Without the settings there is no sign-in");
    var service = PersonalSenderService.Load(settings, me);
    Check(PersonalGuardSignIn.Matches(service, new(installation, null), me + 1) &&
        !PersonalGuardSignIn.Matches(service, new(installation, "second"), me + 1) &&
        !PersonalGuardSignIn.Matches(service, new(Guid.NewGuid(), null), me + 1) &&
        !PersonalGuardSignIn.Matches(service, new(installation, null), me + 9), "A route must name the same sender as the settings");

    Check(!(await Read()).ActivationPending &&
        (await new PersonalGuardSignIn(new PersonalGuardClient(socket, me), true).ReadAsync(default)).ActivationPending,
        "The status says when the sender is still waiting for activation");

    // The owner's two sign-in permissions, added without editing the declaration by hand. A personal installation's
    // deployment is its owner.
    var grants = Path.Combine(root, "grants.json");
    var reads = InstallationManagementApi.Providers;
    var readsScope = InstallationManagementApi.PersonalManagedScopes;
    Check(Prepare(grants, installation).Code == 2 && !File.Exists(grants), "Without an activated declaration nothing is prepared");
    Write(new { version = 1, deployment = installation, grants = new[] { new { principal = installation, operation = reads } } });
    Check(Prepare(grants, installation).Code == 2, "A declaration that was never activated is not prepared");
    var earlier = InstallationGrantActivation.Activate(grants, installation, InstallationGrantActivation.First, Sha());
    var before = Sha();
    Check(Prepare(grants, Guid.NewGuid()).Code == 2 && Sha() == before, "Another owner cannot prepare the declaration");
    var prepared = Prepare(grants, installation);
    Check(prepared.Code == 0 && prepared.Output == $"{earlier:D} {Sha()}" && Sha() != before,
        "Preparing prints the current activation and the digest of the declaration it wrote");
    Check(Throws(() => readsScope(grants, installation, installation)), "Preparing alone grants nothing");
    if (!OperatingSystem.IsWindows())
        Check(File.GetUnixFileMode(grants) == (UnixFileMode.UserRead | UnixFileMode.UserWrite) &&
            Directory.GetFiles(root, "grants.json.*.pending").Length == 0, "The written declaration stays private and nothing is left over");
    var activated = InstallationGrantActivation.Activate(grants, installation, earlier.ToString("D"), Sha());
    var current = InstallationGrantActivation.Read(grants, installation);
    Check(current.Grants.Select(entry => (entry.Principal, entry.Operation)).Order().SequenceEqual(new[]
        {
            (installation, reads), (installation, InstallationManagementApi.ProviderSignInRead),
            (installation, InstallationManagementApi.ProviderSignInManage)
        }.Order()), "Activation adds exactly the two sign-in grants and keeps the others");
    before = Sha();
    Check(Prepare(grants, installation) is { Code: 0 } repeated && repeated.Output == $"{activated:D} {before}" && Sha() == before &&
        InstallationGrantActivation.Activate(grants, installation, activated.ToString("D"), before) == activated,
        "Running both steps again changes nothing");
    Write(new { version = 1, deployment = installation, grants = new[] { new { principal = installation, operation = reads } } });
    before = Sha();
    Check(Prepare(grants, installation).Code == 2 && Sha() == before, "A change that nobody activated is left as it is");
    Write(new { version = 1, deployment = installation, grants = new[] { new { principal = installation, operation = reads } } });
    InstallationGrantActivation.Activate(grants, installation, activated.ToString("D"), Sha());
    var last = Prepare(grants, installation).Output.Split(' ');
    InstallationGrantActivation.Activate(grants, installation, last[0], last[1]);

    // The same two permissions in one step, for a caller that has asked the owner natively.
    var fresh = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "f"), Private).FullName, "grants.json");
    var both = new[] { InstallationManagementApi.ProviderSignInManage, InstallationManagementApi.ProviderSignInRead };
    string[] Held() => [.. InstallationGrantActivation.Read(fresh, installation).Grants
        .Select(entry => entry.Principal == installation ? entry.Operation : "other").Order(StringComparer.Ordinal)];
    void Put(byte[] bytes) { File.WriteAllBytes(fresh, bytes); File.SetUnixFileMode(fresh, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
    byte[] Declared(params string[] operations) => JsonSerializer.SerializeToUtf8Bytes(new
        { version = 1, deployment = installation, grants = operations.Select(operation => new { principal = installation, operation }) });
    string Digest() => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(fresh)));
    string ActiveId() => InstallationGrantActivation.Active(fresh, installation)!.Id.ToString("D");

    Put(Declared(reads));
    var unapproved = Digest();
    Check(Enable(fresh, installation).Code == 2 && Digest() == unapproved && !File.Exists(fresh + ".active"),
        "One step does not approve a first declaration that someone else wrote");
    File.Delete(fresh);
    var created = Enable(fresh, installation);
    Check(created.Code == 0 && created.Output == ActiveId() && Held().SequenceEqual(both),
        "One step creates and activates a declaration with only the two sign-in grants");
    Check(File.GetUnixFileMode(fresh) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), "The created declaration is private");
    Check(Enable(fresh, installation) == created, "One step again changes nothing");
    Check(Enable(fresh, Guid.NewGuid()).Code == 2 && ActiveId() == created.Output, "One step refuses another owner");
    File.Delete(fresh + ".active");
    Check(Enable(fresh, installation).Code == 0 && Held().SequenceEqual(both), "One step finishes an interrupted first activation");

    Put(Declared(reads));
    InstallationGrantActivation.Activate(fresh, installation, ActiveId(), Digest());
    var (olderId, older) = (ActiveId(), File.ReadAllBytes(fresh));
    Check(Enable(fresh, installation).Code == 0 && Held().SequenceEqual(both.Append(reads).Order(StringComparer.Ordinal)) &&
        Directory.GetFiles(Path.GetDirectoryName(fresh)!).All(file => !file.EndsWith(".approved") && !file.EndsWith(".pending")),
        "One step keeps the other grants and leaves nothing over");
    // As after a stop between writing the declaration and activating it
    var extended = File.ReadAllBytes(fresh);
    var kept2 = fresh + "." + Guid.Parse(olderId).ToString("N");
    File.Copy(kept2 + ".receipt", fresh + ".active", true);
    Check(Enable(fresh, installation).Code == 2, "One step refuses a changed declaration without the approved one");
    File.WriteAllBytes(kept2 + ".approved", Declared(reads, InstallationManagementApi.Audit));
    File.SetUnixFileMode(kept2 + ".approved", UnixFileMode.UserRead | UnixFileMode.UserWrite);
    // The declaration is exactly the kept one with the two grants, so only the kept file's own approval can refuse it.
    var unasked = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "g"), Private).FullName, "grants.json");
    File.WriteAllBytes(unasked, Declared(reads, InstallationManagementApi.Audit));
    File.SetUnixFileMode(unasked, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    InstallationGrantActivation.Activate(unasked, installation, InstallationGrantActivation.First, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(unasked))));
    Check(Prepare(unasked, installation).Code == 0, "The unapproved change is prepared");
    Put(File.ReadAllBytes(unasked));
    Check(Enable(fresh, installation).Code == 2 && ActiveId() == olderId, "One step refuses a kept declaration that was never approved");
    File.WriteAllBytes(kept2 + ".approved", older);
    Put(Declared([.. both, reads, InstallationManagementApi.Audit]));
    Check(Enable(fresh, installation).Code == 2 && ActiveId() == olderId, "One step refuses any grant beyond the two");
    Put(extended);
    Check(Enable(fresh, installation).Code == 0 && Held().Length == 3 && !File.Exists(kept2 + ".approved"),
        "One step finishes an interrupted change");
    // As after a stop while the approved declaration was being kept
    File.Copy(kept2 + ".receipt", fresh + ".active", true);
    Put(older);
    File.WriteAllBytes(kept2 + ".approved", older[..10]);
    Check(Enable(fresh, installation).Code == 0 && Held().Length == 3 && !File.Exists(kept2 + ".approved"),
        "One step replaces a partly kept declaration");
    using (InstallationGrantActivation.Hold(fresh, writer: false))
        Check(Enable(fresh, installation).Code == 2, "One step waits for nobody while the declaration is in use");
    Check(new[] { new[] { "enable-provider-sign-in" }, ["enable-provider-sign-in", fresh], ["enable-provider-sign-in", fresh, "owner"],
            ["enable-provider-sign-in", fresh, Guid.Empty.ToString("D")], ["enable-provider-sign-in", "grants.json", installation.ToString("D")],
            ["enable-provider-sign-in", fresh, installation.ToString("D"), "more"] }.All(arguments => Grants(arguments).Code == 2),
        "One step refuses missing, wrong and extra arguments");

    // The portal page's requests, with the service file and no route file, against the guard
    values[PersonalGuardSignIn.SettingsVariable] = settings;
    // The settings require the guard under its own account. These checks run both sides under one account, so the
    // connection names this one and takes from the selection only what the service file decides.
    var selected = new PersonalGuardSignIn(new PersonalGuardClient(socket, me), Select(true, installation, me, me)!.ActivationPending);
    var scopes = readsScope(grants, installation, installation);
    Environment.SetEnvironmentVariable("CONFLUXOR_MANAGEMENT_INSTALLATION_GRANTS_FILE", grants);
    var identity = new ManagementIdentity(new(new Links(installation), new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical,
        CryptoRequirement.Classical), TimeProvider.System), [new FixtureIssuer(scopes)], "management");
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.Services.AddRouting();
    builder.Logging.ClearProviders();
    builder.WebHost.UseKestrel(options => { options.Limits.MaxRequestBodySize = 0; options.Listen(IPAddress.Loopback, 0); });
    await using var app = builder.Build();
    await using var registry = new ProviderRegistry();
    InstallationManagementApi.MapWithInfrastructure(app, identity, new Journal(),
        ManagementOperationalConfiguration.Read(key => key == "CONFLUXOR_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID" ? installation.ToString("D") : null),
        null, _ => Task.FromResult(true), _ => CryptoEvidence.VerifiedClassical, registry, _ => null, null, null, null, null, signInGuard: selected);
    await app.StartAsync();
    using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
    {
        BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()),
        Timeout = TimeSpan.FromSeconds(15)
    };
    var page = await Call(HttpMethod.Get, "", null);
    Check(page.Code == 200 && page.Root.GetProperty("state").GetString() == "signed-out" && page.Root.GetProperty("activationPending").GetBoolean(),
        "With the service file alone the page reads the guard's status and says that activation is pending");
    var operation = Guid.NewGuid();
    var started = await Call(HttpMethod.Post, "/start", new { version = 1, operation, expectedRevision = page.Root.GetProperty("revision").GetString() });
    Check(started.Code == 200 && started.Root.GetProperty("attempt").GetProperty("operation").GetGuid() == operation,
        "With the service file alone a sign-in opens at the guard");
    var stopped = await Call(HttpMethod.Post, "/cancel", new { version = 1, operation });
    Check(stopped.Code == 200 && stopped.Root.GetProperty("lastAttempt").GetProperty("result").GetString() == "cancelled",
        "With the service file alone the sign-in can be cancelled");

    async Task<(int Code, JsonElement Root)> Call(HttpMethod method, string path, object? body)
    {
        using var message = new HttpRequestMessage(method, "/api/v1/platform/providers/sign-in" + path);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "owner");
        if (body != null) message.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await http!.SendAsync(message);
        var text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode) return ((int)response.StatusCode, default);
        using var document = JsonDocument.Parse(text);
        return ((int)response.StatusCode, document.RootElement.Clone());
    }
    void Write(object declaration)
    {
        File.WriteAllText(grants, JsonSerializer.Serialize(declaration));
        File.SetUnixFileMode(grants, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
    string Sha() => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(grants)));
    static (int Code, string Output) Prepare(string file, Guid owner) => Grants("prepare-provider-sign-in", file, owner.ToString("D"));
    static (int Code, string Output) Enable(string file, Guid owner) => Grants("enable-provider-sign-in", file, owner.ToString("D"));
    static (int Code, string Output) Grants(params string[] arguments)
    {
        var (output, error) = (Console.Out, Console.Error);
        using var written = new StringWriter();
        try
        {
            Console.SetOut(written);
            Console.SetError(TextWriter.Null);
            return (InstallationGrantActivation.Run(arguments), written.ToString().Trim());
        }
        finally { Console.SetOut(output); Console.SetError(error); }
    }

    Console.WriteLine($"Personal sign-in guard connection: {count} passed, 0 failed, 0 skipped.");
}
finally
{
    if (guardProcess is { HasExited: false }) guardProcess.Kill(true);
    Directory.Delete(root, true);
}

void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
void Check(bool condition, string name) { Require(condition, "Failed: " + name); count++; Console.WriteLine("PASS " + name); }
async Task<string?> Line() => await guardProcess!.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60));
async Task Owner(string answer) { await guardProcess!.StandardInput.WriteLineAsync(answer); Require(await Line() == "done", "The owner's answer failed."); }
async Task<ProviderSignInStatus> Read() { var status = await new PersonalGuardSignIn(new PersonalGuardClient(socket, me), false).ReadAsync(default); Require(status.Valid, "Invalid status."); return status; }
async Task<ProviderSignInStatus?> Ask(ProviderSignInAction action, Guid operation, string? revision)
{
    var status = await new PersonalGuardSignIn(new PersonalGuardClient(socket, me), false).RequestAsync(new(action, operation, revision), default);
    Require(status is { Valid: true }, $"{action} gave no valid status.");
    return status;
}
async Task Refused(Func<Task> act, string reason, string name)
{
    try { await act(); }
    catch (PersonalGuardRefusal refusal) { Check(refusal.Reason == reason, name); return; }
    Check(false, name);
}
static bool Throws(Action act)
{
    try { act(); return false; }
    catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or InvalidDataException) { return true; }
}

sealed class Links(Guid owner) : IApiIdentityLinks
{
    public ApiIdentityLink? FindVerified(string issuer, string subject) =>
        issuer == "fixture" && subject == "owner" ? new(owner, ApiIdentityKind.User) : null;
}

// The token holds the scopes that the Worker derives from the activated declaration.
sealed class FixtureIssuer(string[] scopes) : IApiIssuerAdapter
{
    public string Issuer => "fixture";
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return bearer != "owner" ? null : new(Issuer, "owner", "management", scopes.ToImmutableArray(),
            now, now, now.AddMinutes(2), CryptoEvidence.VerifiedClassical);
    }
}

sealed class Journal : IGovernanceDecisionJournal
{
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution entry, SecurityDecision classification, CancellationToken token) =>
        Task.CompletedTask;
}
