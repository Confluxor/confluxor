using System.Net;
using System.Text.Json;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Workflows;

Require(LocalDirectorySourceCapture.BranchRefCredential(null, "fixture-issues", "fixture-contents") == "fixture-contents",
    "production branch reads use the Contents grant");
Require(LocalDirectorySourceCapture.BranchRefCredential(new Uri("https://127.0.0.1:1234"),
    "fixture-issues", "fixture-contents") == "fixture-issues", "explicit loopback retains the fixture API contract");

if (!OperatingSystem.IsMacOS() || args.Length != 1)
    return 2;
var directory = Path.GetFullPath(args[0]);
var route = new NativeInferenceRoute("fixture-provider", NativeInferenceRoute.ChatGpt, "fixture-model",
    "registered-oauth", 65536, 1024, 30);
var store = new ChatGptCredentialStore(directory, route);
var session = new ChatGptRegistration.Session(route.Id, route.Model, "fixture-host", "fixture-client",
    "fixture-subject", "fixture-access", "fixture-refresh", DateTimeOffset.UtcNow.AddMinutes(10),
    ["resource.invoke", "chatgpt.tokens.use.direct"]);
var host = Path.Combine(directory, "host.json");
using (var output = new FileStream(host, new FileStreamOptions
{
    Mode = FileMode.CreateNew, Access = FileAccess.Write,
    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
}))
    JsonSerializer.Serialize(output, session.HostId);
store.Replace(session);

Require(await Observe() == ChatGptRegistration.RegisteredModelResult.Visible, "current protected grant proved model visibility");
await Refuse(async () => { await Observe(() => store.Replace(session with { AccessToken = "replaced-fixture" })); },
    "grant change during catalogue read revoked the observation");
store.Replace(session);
File.WriteAllText(host, JsonSerializer.Serialize("wrong-host"));
await Refuse(async () => { await store.ObserveRegisteredModelAsync(TimeProvider.System,
    _ => throw new Exception("Wrong host reached transport"), default); }, "wrong host was refused before transport");
File.WriteAllText(host, JsonSerializer.Serialize(session.HostId));
store.Replace(session with { ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) });
Require(await store.ObserveRegisteredModelAsync(TimeProvider.System, _ => throw new Exception("Expired grant reached transport"),
    default) == ChatGptRegistration.RegisteredModelResult.InvalidGrant, "expired protected grant was refused before transport");
return 0;

Task<ChatGptRegistration.RegisteredModelResult> Observe(Action? after = null) =>
    store.ObserveRegisteredModelAsync(TimeProvider.System, _ => new Catalogue(after), default);

static async Task Refuse(Func<Task> action, string message)
{
    try { await action(); }
    catch (InvalidDataException) { Console.WriteLine("PASS " + message); return; }
    throw new Exception(message);
}

static void Require(bool passed, string message)
{
    if (!passed) throw new Exception(message);
    Console.WriteLine("PASS " + message);
}

sealed class Catalogue(Action? after) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get || request.RequestUri != ChatGptRegistration.ModelsEndpoint ||
            request.Headers.Authorization?.Parameter != "fixture-access")
            throw new Exception("Catalogue request did not use the selected grant and fixed endpoint.");
        after?.Invoke();
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"models":[{"slug":"fixture-model","visibility":"list"}]}""",
                System.Text.Encoding.UTF8, "application/json")
        });
    }
}
