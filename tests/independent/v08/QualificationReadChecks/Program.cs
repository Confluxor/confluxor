using System.Net;
using System.Reflection;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Workflows;
using Result = Confluxor.Worker.Inference.ChatGptRegistration.RegisteredModelResult;

const string selected = "fixture-model";
var grant = new ChatGptRegistration.Session("fixture-provider", selected, "fixture-host", "fixture-client",
    "fixture-subject", "fixture-access", "fixture-refresh", DateTimeOffset.UtcNow.AddMinutes(10),
    ["resource.invoke", "chatgpt.tokens.use.direct"]);

await Expect("""{"models":[{"slug":"fixture-model","visibility":"list"}]}""", Result.Visible);
await Expect("""{"data":[{"id":"fixture-model"}]}""", Result.UnrecognizedCatalog);
await Expect("""{"models":[{"slug":"fixture-model","visibility":"hidden"}]}""", Result.NotUniquelyListed);
await Expect("""{"models":[{"slug":"fixture-model","visibility":"list"},{"slug":"fixture-model","visibility":"list"}]}""",
    Result.NotUniquelyListed);
await Expect("""{"models":[{"slug":"other-model","visibility":"list"}]}""", Result.NotUniquelyListed);

var expired = grant with { ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1) };
Require(await ChatGptRegistration.CheckRegisteredModelAsync(expired, TimeProvider.System,
    _ => throw new InvalidOperationException("Expired grant reached transport"), CancellationToken.None) == Result.InvalidGrant);

if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
{
    var temporary = Directory.CreateTempSubdirectory("confluxor-source-check-");
    try
    {
        Directory.CreateDirectory(temporary.FullName + "/policy", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.CreateDirectory(temporary.FullName + "/scratch", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var capture = new LocalDirectorySourceCapture(temporary.FullName + "/policy", temporary.FullName + "/scratch");
        Require(!await capture.VerifyProtectedRemoteSourceAsync(new string('1', 64), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), new string('2', 40), CancellationToken.None));
        Require(!Directory.EnumerateFileSystemEntries(temporary.FullName + "/scratch").Any());
    }
    finally
    {
        temporary.Delete(recursive: true);
    }
}

var now = DateTimeOffset.UtcNow;
const string digest = "fixture-qualification";
var document = new QualifiedGateway.Document(
    5, "dedicated-subscription-v1", "fixture-provider", selected, "subscription",
    "https://localhost/example", "fixture-certificate", "fixture-provider", "outside",
    "provider-managed-personal", true, true, "fixture-assessment", null, 1, "fixture-price",
    "USD", 0, null, 4096, 4096, 1024, 4096, now.AddSeconds(-1),
    now.AddMinutes(1), now.AddMinutes(2), [])
{
    DedicatedSubscription = new("fixture-configuration", "fixture-authority")
};

// Isolate the Build predicate from the independently signed catalog loader.
// The production loader alone decides whether a gateway may be personal.
const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
var gatewayConstructor = typeof(QualifiedGateway).GetConstructors(hidden).Single();
var configType = typeof(StockEngineeringCatalog).GetNestedType("LocalBuildConfiguration", BindingFlags.NonPublic)!;
var config = Activator.CreateInstance(configType,
    [3, "fixture-catalog", document.Provider, selected, "Subscription", 0m, null, null,
        null, null, digest, now.AddMinutes(1), true, null, null])!;
var gate = typeof(StockEngineeringCatalog).GetMethod("QualifiedImportedPolicyMatches",
    BindingFlags.Static | BindingFlags.NonPublic)!;

bool Admits(QualifiedGateway.Document evidence, bool independentReview)
{
    var gateway = (QualifiedGateway)gatewayConstructor.Invoke(
        [evidence, digest, ExecutionFunding.Subscription, InferenceLocation.OutsideDeployment,
            new Uri(evidence.Endpoint), TimeProvider.System]);
    if (independentReview) gateway.RequireModelQualification(() => true);
    return (bool)gate.Invoke(null, [config, gateway])!;
}

Require(Admits(document, independentReview: true));
Require(!Admits(document, independentReview: false));
Require(!Admits(document with { DedicatedSubscription = null }, independentReview: true));
var managed = document with { Enforcement = "entitlement-only-v2" };
Require(!Admits(managed, independentReview: true));
Require(Admits(managed with { Entitlement = new("fixture-window", 3, 60, now.AddMinutes(30), true, false) },
    independentReview: true));

Console.WriteLine("PASS model catalog, expiry, missing Git policy, and personal-only Build entitlement gate.");

async Task Expect(string payload, Result expected)
{
    var actual = await ChatGptRegistration.CheckRegisteredModelAsync(grant, TimeProvider.System,
        uri =>
        {
            Require(uri == ChatGptRegistration.ModelsEndpoint);
            return new Catalog(payload);
        }, CancellationToken.None);
    Require(actual == expected);
}

static void Require(bool passed)
{
    if (!passed) throw new InvalidOperationException("Qualification assertion failed.");
}

sealed class Catalog(string payload) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
    {
        if (message.Method != HttpMethod.Get || message.Headers.Authorization?.Scheme != "Bearer" ||
            message.Headers.Authorization.Parameter != "fixture-access")
            throw new InvalidOperationException("The model check did not use its exact scoped grant.");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json")
        });
    }
}
