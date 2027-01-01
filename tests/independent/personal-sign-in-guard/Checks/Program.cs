using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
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
