using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Clients;

var registration = new PublicClientRegistration(
    new("https://issuer.invalid/realm"),
    new("https://issuer.invalid/realm/discovery"),
    new("https://issuer.invalid/realm/authorize"),
    new("https://issuer.invalid/realm/token"),
    "cli-fixture", new("http://127.0.0.1:21407/callback/"), "audience", "worker-fixture", "openid");
const string code = "disposable-code";
var cases = new (string Name, Func<Task> Test)[]
{
    ("exact callback generates a single S256-bound token exchange", ExactExchange),
    ("wrong callback authority, path and state cannot consume the valid exchange", InvalidCallback),
    ("a separate CLI sign-in cannot redeem the first session's state", CrossSession),
    ("concurrent callbacks prepare exactly one exchange", ConcurrentReplay),
    ("ambiguous metadata and a plain-only challenge method fail before sign-in", InvalidDiscovery),
};

foreach (var (name, test) in cases)
{
    await test();
    Console.WriteLine($"PASS {name}");
}
Console.WriteLine($"PASS V09 managed CLI callback custody ({cases.Length} checks)");

async Task ExactExchange()
{
    var signIn = new PublicClientSignIn(registration);
    var authorization = Fields(signIn.AuthorizationUri().Query.TrimStart('?'));
    Need(authorization["response_type"] == "code" && authorization["code_challenge_method"] == "S256" &&
        authorization["audience"] == registration.Resource && authorization["redirect_uri"] == registration.RedirectUri.AbsoluteUri,
        "Wrong authorization policy.");
    using var request = signIn.Redeem(registration.RedirectUri, authorization["state"], code);
    var exchange = Fields(await request.Content!.ReadAsStringAsync());
    var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(exchange["code_verifier"])))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    Need(request.Method == HttpMethod.Post && request.RequestUri == registration.TokenEndpoint &&
        exchange["grant_type"] == "authorization_code" && exchange["client_id"] == registration.ClientId &&
        exchange["redirect_uri"] == registration.RedirectUri.AbsoluteUri && exchange["code"] == code &&
        authorization["code_challenge"] == challenge && !exchange.ContainsKey("client_secret"), "Wrong token exchange.");
}

Task InvalidCallback()
{
    var signIn = new PublicClientSignIn(registration);
    var state = State(signIn);
    Refuse(() => signIn.Redeem(new("http://localhost:21407/callback/"), state, code));
    Refuse(() => signIn.Redeem(new("http://127.0.0.1:21408/callback/"), state, code));
    Refuse(() => signIn.Redeem(new("http://127.0.0.1:21407/other/"), state, code));
    Refuse(() => signIn.Redeem(registration.RedirectUri, state + "x", code));
    Refuse(() => signIn.Redeem(registration.RedirectUri, state, ""));
    using var valid = signIn.Redeem(registration.RedirectUri, state, code);
    Refuse(() => signIn.Redeem(registration.RedirectUri, state, code));
    return Task.CompletedTask;
}

Task CrossSession()
{
    var first = new PublicClientSignIn(registration);
    var second = new PublicClientSignIn(registration);
    var original = State(first);
    var replacement = State(second);
    Need(original != replacement, "Distinct sign-ins shared state.");
    Refuse(() => second.Redeem(registration.RedirectUri, original, code));
    using var firstExact = first.Redeem(registration.RedirectUri, original, code);
    using var secondExact = second.Redeem(registration.RedirectUri, replacement, code);
    return Task.CompletedTask;
}

async Task ConcurrentReplay()
{
    var signIn = new PublicClientSignIn(registration);
    var state = State(signIn);
    var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    async Task<bool> Redeem()
    {
        await start.Task;
        try
        {
            using var request = signIn.Redeem(registration.RedirectUri, state, code);
            return true;
        }
        catch (InvalidOperationException error) when (error.Message == "The sign-in callback was rejected.")
        {
            return false;
        }
    }

    var callbacks = new[] { Redeem(), Redeem() };
    start.SetResult();
    Need((await Task.WhenAll(callbacks)).Count(value => value) == 1, "Replay produced zero or multiple exchanges.");
}

Task InvalidDiscovery()
{
    var signIn = new PublicClientSignIn(registration);
    var pinned = new Dictionary<string, object>
    {
        ["issuer"] = registration.Issuer.OriginalString,
        ["authorization_endpoint"] = registration.AuthorizationEndpoint.OriginalString,
        ["token_endpoint"] = registration.TokenEndpoint.OriginalString,
        ["code_challenge_methods_supported"] = new[] { "S256" },
    };
    var exact = JsonSerializer.Serialize(pinned);
    using var metadata = JsonDocument.Parse(exact);
    signIn.ValidateDiscovery(metadata.RootElement);
    using var duplicate = JsonDocument.Parse(exact.Insert(1, $"\"issuer\":\"{registration.Issuer}\","));
    Refuse(() => signIn.ValidateDiscovery(duplicate.RootElement), "Discovery does not meet the pinned client policy.");
    pinned["code_challenge_methods_supported"] = new[] { "plain" };
    Refuse(() => signIn.ValidateDiscovery(JsonSerializer.SerializeToElement(pinned)), "Discovery does not meet the pinned client policy.");
    return Task.CompletedTask;
}

static string State(PublicClientSignIn signIn) => Fields(signIn.AuthorizationUri().Query.TrimStart('?'))["state"];

static Dictionary<string, string> Fields(string value) => value.Split('&')
    .Select(field => field.Split('=', 2)).ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));

static void Refuse(Action action, string reason = "The sign-in callback was rejected.")
{
    try { action(); }
    catch (InvalidOperationException error) when (error.Message == reason) { return; }
    throw new InvalidOperationException("Invalid input did not fail at the expected policy boundary.");
}

static void Need(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}
