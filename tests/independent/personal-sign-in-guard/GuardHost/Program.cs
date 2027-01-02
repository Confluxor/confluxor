using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.CredentialGuard;
using Confluxor.Worker.Management;

[assembly: System.Runtime.Versioning.UnsupportedOSPlatform("windows")]

// The guard's real sign-in, portal requests and private socket. Simulated: OpenAI, and the owner with their approval key.
// The checks have one account, which is the owner here. Usage: GuardHost SOCKET_DIRECTORY SIGN_IN_DIRECTORY INSTALLATION
var installation = Guid.Parse(args[2]);
var clock = new SignInChecks.MovedClock();
using var openAi = new SignInChecks.Provider();
using var signIn = new GuardSignIn(args[1], clock, openAi.Transport);
var fresh = new GuardNewSignIn(signIn, clock, openAi.Transport);
using var owner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var point = owner.ExportParameters(false).Q;
using var portal = new GuardPortal(signIn, fresh,
    new(Base64Url.EncodeToString([4, .. point.X!, .. point.Y!]), installation, clock), clock);
var handlers = new Dictionary<GuardOperation, GuardHandler>();
foreach (var operation in new[] { GuardOperation.Status, GuardOperation.SignIn, GuardOperation.Confirm, GuardOperation.Cancel,
    GuardOperation.SignOut })
    handlers[operation] = portal.HandleAsync;
var me = PosixPrivateStorage.User;
await using var door = GuardFrontDoor.Open(args[0], new(me, me + 1, me + 2), handlers);
Console.WriteLine("ready");

// "approve" or "decline" answers the open request, as the owner's helper and browser do.
while (await Console.In.ReadLineAsync() is { } line)
{
    var open = (await Ask(GuardOperation.Status, null)).GetProperty("attempt");
    var kind = open.GetProperty("kind").GetString()!;
    var question = (await Ask(GuardOperation.Challenge,
        JsonSerializer.SerializeToElement(new { approval = kind, operation = open.GetProperty("operation").GetGuid() })))
        .GetProperty("payload").GetBytesFromBase64();
    if (line == "decline")
        await Ask(GuardOperation.Decline, JsonSerializer.SerializeToElement(
            new { nonce = JsonDocument.Parse(question).RootElement.GetProperty("nonce").GetString() }));
    else
    {
        var answer = await Ask(GuardOperation.Approve, JsonSerializer.SerializeToElement(new
        {
            version = 1, algorithm = "ES256", payload = Convert.ToBase64String(question),
            signature = Convert.ToBase64String(owner.SignData(question, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
        }));
        if (kind == "sign-in")
        {
            var flow = new NewSignInChecks.Flow { OpenAi = openAi, Kept = signIn, New = fresh, Clock = clock, Home = args[1] };
            flow.Follow(new Uri(answer.GetProperty("link").GetString()!));
            using var browser = new HttpClient();
            await browser.GetAsync($"{flow.Asked["redirect_uri"]}?code=code-1&client_id={flow.Client}&state={flow.Asked["state"]}");
        }
    }
    Console.WriteLine("done");
}

async Task<JsonElement> Ask(GuardOperation operation, JsonElement? details)
{
    var reply = await portal.HandleAsync(new("chatgpt", operation, details), default);
    if (reply.Refusal is { } refusal) throw new InvalidOperationException($"{operation} was refused: {refusal}.");
    return reply.Details ?? default;
}
