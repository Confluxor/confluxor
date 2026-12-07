using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Orchestrix.Core.Observability;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Worker.Management;

if (args is not [var phase, var port, var statePath] || !int.TryParse(port, out var databasePort))
    return 2;
var password = Console.ReadLine() ?? throw new InvalidOperationException("Missing disposable credential.");
var state = phase == "activate" ? new FixtureState(Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, Guid.Empty) :
    JsonSerializer.Deserialize<FixtureState>(await File.ReadAllTextAsync(statePath))!;
var identity = PostgreSqlDeploymentIdentity.Orchestrix;
await using var source = new PostgreSqlConnectionSource(new(PostgreSqlConnectionPurpose.TestRuntime,
    PostgreSqlTlsMode.DisableOnLoopback, identity, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = databasePort, Database = identity.Test.Database,
    Username = identity.Test.Runtime, RequireDecisionRetention = true
}, password);
var store = new PostgreSqlOrchestrationPersistence(source);
const string issuer = "https://issuer.invalid", resource = "guardrail-fixture", assurance = "physical-presence";
const string rule = "isolated-diagnostic", operation = "read-fixture-marker";
using var signer = RSA.Create(2048);
var revocation = statePath + ".revocations";
await File.WriteAllTextAsync(revocation, """{"Version":1,"Issuers":[],"Keys":[],"Principals":[]}""");
var config = JsonSerializer.SerializeToUtf8Bytes(new
{
    Resource = "ordinary", MaximumLifetimeSeconds = 300, Transport = "Classical", Signature = "Classical",
    RevocationFile = revocation,
    Owner = new { Principal = state.Owner, Issuer = issuer, Client = "owner-client", Resource = resource,
        AuthenticationContext = assurance, MaximumAgeSeconds = 60 },
    Issuers = new[] { new { Issuer = issuer, Provider = "auth0", Clients = new[] { "owner-client" },
        Keys = new[] { new { Id = "fixture", PublicKeyPem = signer.ExportSubjectPublicKeyInfoPem() } } } },
    Links = new[] { new { Issuer = issuer, Subject = "owner", PrincipalId = state.Owner, Kind = "User" },
        new { Issuer = issuer, Subject = "agent", PrincipalId = Guid.NewGuid(), Kind = "Service" } }
});
var management = ManagementIdentity.Load(new MemoryStream(config));
var policy = new GuardrailExceptionPolicy(state.Workspace, rule, operation, 1, 30, store);
var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
builder.Services.AddRouting();
builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
await using var app = builder.Build();
ConfiguredGuardrailExceptionApi.Map(app, management, store, _ => CryptoEvidence.VerifiedClassical, policy, () => "ready");
await app.StartAsync();
using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

switch (phase)
{
    case "activate":
        await Expect("preview", HttpStatusCode.Unauthorized, subject: "agent");
        await Expect("preview", HttpStatusCode.Unauthorized, stale: true);
        await Expect("preview", HttpStatusCode.UnprocessableEntity, workspace: Guid.NewGuid());
        await Expect("preview", HttpStatusCode.UnprocessableEntity, selected: "tenant-isolation");
        var preview = (await Expect("preview", HttpStatusCode.OK))!;
        await Expect("activate", HttpStatusCode.UnprocessableEntity, preview.Grant, preview.Grant, acknowledged: false);
        var attempts = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Request("activate", preview.Grant, preview.Grant)));
        Require(attempts.Count(a => a.Code == HttpStatusCode.OK) == 1);
        Require(attempts.Count(a => a.Code == HttpStatusCode.Conflict) == 3);
        var grant = attempts.Single(a => a.Code == HttpStatusCode.OK).Decision!;
        Require(grant.ExpiresAt > DateTimeOffset.UtcNow && grant.ExpiresAt <= DateTimeOffset.UtcNow.AddSeconds(30));
        await Expect("use", HttpStatusCode.Conflict, grant: preview.Grant);
        var request = Guid.NewGuid();
        await Expect("use", HttpStatusCode.OK, request, grant.Grant);
        await Expect("use", HttpStatusCode.Conflict, request, grant.Grant);
        await File.WriteAllTextAsync(statePath, JsonSerializer.Serialize(state with { Grant = grant.Grant, Preview = preview.Grant }));
        break;
    case "restart":
        await Expect("use", HttpStatusCode.OK, grant: state.Grant);
        break;
    case "expired":
        await Expect("use", HttpStatusCode.Conflict, grant: state.Grant);
        await Expect("activate", HttpStatusCode.Conflict, state.Preview, state.Preview);
        break;
    case "journal-unavailable":
        await Expect("use", HttpStatusCode.InternalServerError, grant: state.Grant);
        break;
    default:
        return 2;
}
await app.StopAsync();
Console.WriteLine("PASS guardrail " + phase);
return 0;

async Task<GuardrailDecision?> Expect(string action, HttpStatusCode expected, Guid request = default, Guid grant = default,
    Guid workspace = default, string subject = "owner", bool stale = false, bool acknowledged = true, string selected = rule)
{
    var result = await Request(action, request, grant, workspace, subject, stale, acknowledged, selected);
    Require(result.Code == expected);
    return result.Decision;
}

async Task<(HttpStatusCode Code, GuardrailDecision? Decision)> Request(string action, Guid request = default,
    Guid grant = default, Guid workspace = default, string subject = "owner", bool stale = false,
    bool acknowledged = true, string selected = rule)
{
    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    var head = Encode(JsonSerializer.SerializeToUtf8Bytes(new {typ = "at+jwt", alg = "RS256", kid = "fixture"}));
    var claims = Encode(JsonSerializer.SerializeToUtf8Bytes(new { iss = issuer, sub = subject, client_id = "owner-client",
        aud = resource, scope = "governance:exception", acr = assurance, auth_time = stale ? now - 120 : now,
        iat = now, nbf = now, exp = now + 60 }));
    var signed = head + "." + claims;
    var token = signed + "." + Encode(signer.SignData(Encoding.ASCII.GetBytes(signed), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    using var message = new HttpRequestMessage(HttpMethod.Post, "/api/v1/governance/guardrails/" + selected + "/exception");
    message.Headers.Authorization = new("Bearer", token);
    var input = new GuardrailExceptionInput(action, workspace == Guid.Empty ? state.Workspace : workspace, operation,
        request == Guid.Empty ? Guid.NewGuid() : request, grant, "diagnostic-verification",
        action == "preview" || !acknowledged ? null : policy.Consequence);
    var bytes = JsonSerializer.SerializeToUtf8Bytes(input, GuardrailRequestJson.Default.GuardrailExceptionInput);
    message.Content = new ByteArrayContent(bytes);
    message.Content.Headers.ContentType = new("application/json");
    using var response = await client.SendAsync(message);
    var diagnostic = response.Headers.TryGetValues("X-Orchestrix-Diagnostic", out var markers) &&
        markers.SequenceEqual(["ready"]);
    Require(diagnostic == (action == "use" && response.IsSuccessStatusCode));
    return (response.StatusCode, response.IsSuccessStatusCode ?
        await response.Content.ReadFromJsonAsync(GuardrailRequestJson.Default.GuardrailDecision) : null);
}
static void Require(bool value) { if (!value) throw new InvalidOperationException("Guardrail verification failed."); }
static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
sealed record FixtureState(Guid Owner, Guid Workspace, Guid Grant, Guid Preview);
