using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.CredentialGuard;
using Confluxor.SenderSetup;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

[assembly: System.Runtime.Versioning.UnsupportedOSPlatform("windows")]

// Usage: FIXTURE. The owner's commands of the setup against the guard's real parts, put together as in its Program.cs.
// OpenAI, the browser and the owner's helper are simulated.
var at = new SetupLayout(args[0]);
UnixFileMode closed = (UnixFileMode)Convert.ToInt32("700", 8);
foreach (var folder in new[] { at.GuardSignIn, at.GuardKey, at.GuardSocketFolder, at.SenderPrograms, at.Settings }) Directory.CreateDirectory(folder, closed);
File.WriteAllText(at.TlsHelper, "helper");
File.WriteAllText(at.NetworkLimit, "limit");
var keyFile = Path.Combine(args[0], "approval-key");
File.WriteAllText(keyFile, "made-up");

int passed = 0, failed = 0;
var me = PosixPrivateStorage.User;
using var ownerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var point = ownerKey.ExportParameters(false).Q;
var approvalKey = Convert.ToBase64String([4, .. point.X!, .. point.Y!]).Replace('+', '-').Replace('/', '_').TrimEnd('=');
var clock = new SignInChecks.MovedClock();
using var openAi = new SignInChecks.Provider();
var settings = new GuardProofSettings(Guid.NewGuid(), "chatgpt-direct", "model-1", new('0', 64), "https://api.openai.com/v1/responses", at.SenderPrograms, at.TlsHelper, at.NetworkLimit, "chatgpt");
GuardExit? exit = null;
using var proofKey = new GuardProofKey(at.GuardKey);
using var signIn = new GuardSignIn(at.GuardSignIn, clock, openAi.Transport, signedOut: () => exit?.CloseAll(), callsClosed: () => exit?.ClosedAsync() ?? Task.CompletedTask);
var fresh = new GuardNewSignIn(signIn, clock, openAi.Transport);
using var portal = new GuardPortal(signIn, fresh, new(approvalKey, settings.Deployment, clock), clock);
var proofs = new GuardProof(settings, Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), proofKey, signIn, signIn.Confirmed, clock, openAi.Transport);
exit = proofs.Exit;
var asked = 0;
var busy = 0;
var handlers = new Dictionary<GuardOperation, GuardHandler>
{
    // At first the guard may say "unavailable", for example just after a new sign-in.
    [GuardOperation.Renew] = (request, token) => Interlocked.Decrement(ref busy) >= 0 ? Task.FromResult(GuardReply.Refused(GuardRefusal.Unavailable)) : proofs.RenewAsync(request, token)
};
foreach (var operation in new[] { GuardOperation.Status, GuardOperation.SignIn, GuardOperation.Confirm, GuardOperation.Cancel, GuardOperation.SignOut,
    GuardOperation.Challenge, GuardOperation.Approve, GuardOperation.Decline })
    handlers[operation] = (request, token) => { Interlocked.Increment(ref asked); return portal.HandleAsync(request, token); };
await using var door = GuardFrontDoor.Open(at.GuardSocketFolder, new(me, me + 1, me + 2), handlers);

var guard = new GuardClient(at.GuardSocket, me);
Func<string, int> answers = _ => 0;
string[] helperCommand = [];
var commands = Commands(guard);

Check("the owner must sign in before confirming", Refused(() => commands.Approve(OwnerCommands.Confirm, keyFile), "Sign in"));
Check("there is no proof before the sign-in", Refused(() => commands.Proof(), "sign-in"));
Check("a missing key file is named before the guard is asked", Refused(() => commands.Approve(OwnerCommands.SignIn, keyFile + "x"), "key"));
Check("another account cannot use the owner's commands", Refused(() => new OwnerCommands(at, me + 1, guard, Helper).Approve(OwnerCommands.SignIn, keyFile), "without sudo"));
asked = 0;
Check("a program of another account behind the socket receives nothing", Refused(() => Commands(new(at.GuardSocket, me + 9)).Approve(OwnerCommands.SignIn, keyFile), "guard") && asked == 0);
Check("a guard that does not run is named", Refused(() => Commands(new(at.GuardSocket + "x", me)).Approve(OwnerCommands.SignIn, keyFile), "guard"));

foreach (var (code, reason) in new[] { (4, "did not approve"), (3, "key"), (6, "browser"), (5, "guard"), (-1, "guard") })
{
    answers = _ => code;
    Check($"the owner hears why a sign-in stopped ({code})", Refused(() => commands.Approve(OwnerCommands.SignIn, keyFile), reason));
    Check($"and can try again at once ({code})", GuardStatus().GetProperty("attempt").ValueKind == JsonValueKind.Null && GuardStatus().GetProperty("state").GetString() == "signed-out");
}
answers = _ => 0;
Works("the owner signs in", () => commands.Approve(OwnerCommands.SignIn, keyFile));
Check("the helper gets the key, the installed settings and this one request", helperCommand is ["chatgpt-approve", var key, var file, "sign-in", var id] && key == keyFile && file == at.GuardSettings && Guid.TryParseExact(id, "D", out _));
Check("the guard waits for the confirmation", GuardStatus().GetProperty("state").GetString() == "confirmation-needed");
Check("there is no proof before the confirmation", Refused(() => commands.Proof(), "confirm"));
answers = _ => 4;
Check("a refused confirmation is no confirmation", Refused(() => commands.Approve(OwnerCommands.Confirm, keyFile), "did not approve") && GuardStatus().GetProperty("state").GetString() == "confirmation-needed");
answers = _ => 0;
Works("the owner confirms", () => commands.Approve(OwnerCommands.Confirm, keyFile));
Check("the guard is signed in and confirmed", GuardStatus().GetProperty("state").GetString() == "signed-in");
busy = 2;
var proof = "";
Works("the proof comes after a short wait", () => proof = commands.Proof());
Check("the guard was asked until it was ready", busy < 0);
var verified = SenderProof.Refusal.Malformed;
if (proof.Length > 0)
{
    var envelope = Convert.FromBase64String(proof);
    var account = JsonDocument.Parse(JsonDocument.Parse(envelope).RootElement.GetProperty("payload").GetBytesFromBase64()).RootElement.GetProperty("binding").GetProperty("accountSha256").GetString()!;
    verified = new SenderProofVerifier(new(proofKey.PublicKey, Convert.ToHexString(SHA256.HashData(proofKey.PublicKey)), new(settings.Deployment, settings.Profile, settings.RouteSha256, account,
        settings.Model, settings.Destination, GuardInstalledFiles.Folder(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)), GuardInstalledFiles.Folder(at.SenderPrograms),
        GuardInstalledFiles.File(at.TlsHelper), GuardInstalledFiles.File(at.NetworkLimit))), clock).Verify(envelope);
}
Check("it is the guard's real general proof", verified == SenderProof.Refusal.None);

var open = Guid.NewGuid();
Raw("sign-in", new { operation = open, revision = GuardStatus().GetProperty("revision").GetString() });
Check("a second request waits for the first", Refused(() => commands.Approve(OwnerCommands.SignIn, keyFile), "still open"));
Raw("cancel", new { operation = open });
openAi.EndStatus = 500;
Check("the owner signs out, and hears when OpenAI did not confirm it", Try(() => commands.SignOut())?.Contains("disconnect", StringComparison.Ordinal) == true && GuardStatus().GetProperty("state").GetString() == "signed-out");
Check("a second sign-out has nothing to do", Refused(() => commands.SignOut(), "not signed in"));
openAi.EndStatus = 200;
Works("the owner signs in again", () => commands.Approve(OwnerCommands.SignIn, keyFile));
var said = "?";
Works("a confirmed sign-out needs nothing more", () => said = commands.SignOut() ?? "");
Check("and says nothing", said == "");
Console.WriteLine($"Owner commands: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;

OwnerCommands Commands(GuardClient client) => new(at, me, client, Helper, TimeSpan.FromMilliseconds(20));
JsonElement GuardStatus() => Raw("status");

// The owner's helper: it signs the guard's question, and OpenAI's page sends the browser back.
(int, string) Helper(string program, params string[] arguments)
{
    helperCommand = arguments;
    if (program != at.OwnerHelper) throw new NotSupportedException(program);
    if (answers(arguments[3]) is not 0 and var code)
    {
        if (code == 4) Raw("decline", new { nonce = Nonce(Question(arguments)) });
        return (code, "");
    }
    var payload = Question(arguments);
    var answer = Raw("approve", new { version = 1, algorithm = "ES256", payload = Convert.ToBase64String(payload),
        signature = Convert.ToBase64String(ownerKey.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) });
    if (arguments[3] == "sign-in")
    {
        var flow = new NewSignInChecks.Flow { OpenAi = openAi, Kept = signIn, New = fresh, Clock = clock, Home = at.GuardSignIn };
        flow.Follow(new(answer.GetProperty("link").GetString()!));
        _ = Task.Run(async () =>
        {
            await Task.Delay(100); // The owner needs a moment.
            using var browser = new HttpClient();
            await browser.GetAsync($"{flow.Asked["redirect_uri"]}?code=code-1&client_id={flow.Client}&state={flow.Asked["state"]}");
        });
    }
    return (0, "approved\n");
}
// The checks' own client, so that a fault in the setup's client cannot hide.
JsonElement Raw(string operation, object? details = null)
{
    using var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    connection.Connect(new UnixDomainSocketEndPoint(at.GuardSocket));
    using var stream = new NetworkStream(connection);
    var message = JsonSerializer.SerializeToUtf8Bytes(details is null ? new { version = 1, provider = "chatgpt", operation } : (object)new { version = 1, provider = "chatgpt", operation, details });
    var length = new byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(length, (uint)message.Length);
    stream.Write([.. length, .. message]);
    stream.ReadExactly(length);
    var answer = new byte[BinaryPrimitives.ReadUInt32BigEndian(length)];
    stream.ReadExactly(answer);
    return JsonDocument.Parse(answer).RootElement.TryGetProperty("details", out var found) ? found : default;
}
byte[] Question(string[] arguments) => Raw("challenge", new { approval = arguments[3], operation = arguments[4] }).GetProperty("payload").GetBytesFromBase64();
static string Nonce(byte[] payload) => JsonDocument.Parse(payload).RootElement.GetProperty("nonce").GetString()!;
static bool Refused(Action work, string reason)
{
    try { work(); return false; }
    catch (SetupException error) { if (error.Message.Contains(reason, StringComparison.OrdinalIgnoreCase)) return true; Console.WriteLine("  another reason: " + error.Message); return false; }
    catch (NotImplementedException) { return false; }
}
static string? Try(Func<string?> work) { try { return work(); } catch (Exception error) when (error is SetupException or NotImplementedException) { return null; } }
void Works(string name, Action work)
{
    try { work(); Check(name, true); }
    catch (Exception error) when (error is SetupException or NotImplementedException) { Check($"{name} ({error.Message})", false); }
}
void Check(string name, bool ok)
{
    if (ok) passed++; else failed++;
    Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
}
