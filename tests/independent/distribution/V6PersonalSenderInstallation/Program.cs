using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

if (!OperatingSystem.IsMacOS() || PosixPrivateStorage.User == 0 || args.Length != 1)
    throw new InvalidOperationException("Run as a non-root macOS user with an isolated fixture path.");

const UnixFileMode DirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
const UnixFileMode FileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
var home = Path.GetFullPath(args[0]);
var profile = "sender-fixture";
var root = Path.Combine(home, ".confluxor-local-profiles", profile);
var receiver = Path.Combine(root, "profile", "engineering", "sender");
Directory.CreateDirectory(receiver, DirectoryMode);
var marker = Path.Combine(root, "installation");
var deployment = Guid.NewGuid();
File.WriteAllText(marker, $"named-v1:{profile}:{deployment:D}\n");
File.SetUnixFileMode(marker, FileMode);

var personal = new PersonalSenderInstallation(deployment, profile);
var uid = PosixPrivateStorage.User;
var sender = new DedicatedProviderSender.Configuration(1, uid, uid, null!, "", 1,
    null, "", null, null, RequireCommittedHandoff: true);
Require(personal.MatchesInstallation(home, receiver), "the matching named installation is accepted");
Require(!(personal with { Deployment = Guid.NewGuid() }).MatchesInstallation(home, receiver),
    "another deployment cannot use the marker");
Require(!personal.MatchesInstallation(home, Path.Combine(root, "sender")),
    "the sender must belong to the selected installation engineering directory");
Require(!(personal with { Profile = "../sender-fixture" }).MatchesInstallation(home, receiver),
    "invalid profile names are refused");
Require(!PersonalSenderInstallation.Allows(sender, null, receiver), "managed sender rejects the same UID");
Require(PersonalSenderInstallation.Allows(sender with { WorkerUid = uid + 1 }, null, receiver),
    "managed sender accepts distinct non-root UIDs");
Require(!PersonalSenderInstallation.Allows(sender with { PersonalInstallation = personal }, null, receiver),
    "the managed receiver cannot select personal sender configuration");
Require(!PersonalSenderInstallation.Allows(sender with
    { PersonalInstallation = personal, RequireCommittedHandoff = false }, personal, receiver),
    "a personal sender cannot bypass the committed handoff");
Console.WriteLine("8 personal sender identity checks passed.");

var clock = TimeProvider.System;
var session = new ChatGptRegistration.Session("fixture", "fixture-small", "fixture-host", "issued-fixture",
    "fixture-subject", "fixture-token", "fixture-refresh", clock.GetUtcNow().AddMinutes(5),
    ["resource.invoke", "chatgpt.tokens.use.direct"]);
var selected = new ModelInventory("""{"models":[{"slug":"fixture-small","visibility":"list"}]}""");
var hidden = new ModelInventory("""{"models":[{"slug":"fixture-small","visibility":"hidden"}]}""");
var ambiguous = new ModelInventory(
    """{"models":[{"slug":"fixture-small","visibility":"list"},{"slug":"fixture-small","visibility":"hidden"}]}""");
Require(await ChatGptRegistration.HasRegisteredModelAsync(session, clock, _ => selected, default) &&
    selected.RequestMatched, "visible model is verified using the same grant and fixed catalogue endpoint");
Require(!await ChatGptRegistration.HasRegisteredModelAsync(session, clock, _ => hidden, default),
    "hidden model is refused");
Require(!await ChatGptRegistration.HasRegisteredModelAsync(session, clock, _ => ambiguous, default),
    "ambiguous catalogue is refused");
Require(!await ChatGptRegistration.HasRegisteredModelAsync(session with { ExpiresAt = clock.GetUtcNow() },
    clock, _ => throw new InvalidOperationException("Expired grant contacted provider."), default),
    "expired grant is refused before contact");
Console.WriteLine("4 registered model catalogue checks passed.");

static void Require(bool condition, string description)
{
    if (!condition)
        throw new InvalidOperationException(description);
    Console.WriteLine("PASS " + description);
}

sealed class ModelInventory(string body) : HttpMessageHandler
{
    internal bool RequestMatched { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        RequestMatched = request.Method == HttpMethod.Get &&
            request.RequestUri?.AbsoluteUri == "https://api.openai.com/v1/models" &&
            request.Headers.Authorization is { Scheme: "Bearer", Parameter: "fixture-token" };
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
        });
    }
}
