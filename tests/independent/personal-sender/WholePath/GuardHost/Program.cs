using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Confluxor.CredentialGuard;
using Confluxor.Worker.Management;

[assembly: System.Runtime.Versioning.UnsupportedOSPlatform("windows")]

// The guard's real parts, put together as in its Program.cs, for test_whole_path.py. Three things differ: sign-in and the
// model list are simulated, the way out leads to a port on this computer, and there are two front doors. The checks have
// one account, so it is the owner at one door and the sender at the other. Usage: GuardHost SETTINGS
var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(args[0]), JsonSerializerOptions.Web)!;
var clock = new SignInChecks.MovedClock();
using var openAi = new SignInChecks.Provider();
GuardExit? exit = null;
using var proofKey = new GuardProofKey(settings.ProofKeyDirectory);
using var signIn = new GuardSignIn(settings.SignInDirectory, clock, openAi.Transport,
    signedOut: () => exit?.CloseAll(), callsClosed: () => exit?.ClosedAsync() ?? Task.CompletedTask);
var fresh = new GuardNewSignIn(signIn, clock, openAi.Transport);
using var portal = new GuardPortal(signIn, fresh, new(settings.OwnerApprovalKey, settings.Proof.Deployment, clock), clock);
var proof = new GuardProof(settings.Proof, Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), proofKey, signIn, signIn.Confirmed, clock,
    openAi.Transport, async token =>
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try { await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, settings.ProviderPort), token); }
        catch { socket.Dispose(); throw; }
        return socket;
    });
exit = proof.Exit;
var handlers = new Dictionary<GuardOperation, GuardHandler>
{
    [GuardOperation.Token] = signIn.TokenAsync, [GuardOperation.Announce] = exit.AnnounceAsync,
    [GuardOperation.Connect] = exit.ConnectAsync, [GuardOperation.Renew] = proof.RenewAsync
};
foreach (var operation in new[] { GuardOperation.Status, GuardOperation.SignIn, GuardOperation.Confirm, GuardOperation.Cancel,
    GuardOperation.SignOut, GuardOperation.Challenge, GuardOperation.Approve, GuardOperation.Decline })
    handlers[operation] = portal.HandleAsync;
var me = PosixPrivateStorage.User;
await using var ownerDoor = GuardFrontDoor.Open(settings.OwnerSocketDirectory, new(me, me + 1, me + 2), handlers);
await using var senderDoor = GuardFrontDoor.Open(settings.SenderSocketDirectory, new(me + 1, me, me + 2), handlers);
Console.WriteLine(JsonSerializer.Serialize(new { proofKey = Convert.ToBase64String(proofKey.PublicKey) }));

// "follow LINK" is OpenAI's page: it returns the address to which it would send the owner's browser.
while (await Console.In.ReadLineAsync() is { } line)
{
    if (line.StartsWith("follow ", StringComparison.Ordinal))
    {
        var flow = new NewSignInChecks.Flow { OpenAi = openAi, Kept = signIn, New = fresh, Clock = clock, Home = settings.SignInDirectory };
        flow.Follow(new Uri(line[7..]));
        var back = $"{flow.Asked["redirect_uri"]}?code=code-1&client_id={flow.Client}&state={flow.Asked["state"]}";
        Console.WriteLine(JsonSerializer.Serialize(new { back }));
    }
    else Console.WriteLine(JsonSerializer.Serialize(new { endings = openAi.Endings.Select(seen => seen.Line + " " + seen.Body).ToArray() }));
}

internal sealed record Settings(string OwnerSocketDirectory, string SenderSocketDirectory, string SignInDirectory, string ProofKeyDirectory,
    string OwnerApprovalKey, int ProviderPort, GuardProofSettings Proof);
