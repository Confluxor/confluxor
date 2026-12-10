using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Cli;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Worker.Management;

if (args is not [var port, var revocations, var selected] || !int.TryParse(port, out var databasePort))
    return 2;
var portable = selected == "portable";
var password = Console.ReadLine() ?? throw new InvalidOperationException("Missing fixture credential.");
var deployment = portable ? PostgreSqlDeploymentIdentity.Orchestrix : PostgreSqlDeploymentIdentity.Legacy;
await using var source = new PostgreSqlConnectionSource(new(PostgreSqlConnectionPurpose.TestRuntime,
    PostgreSqlTlsMode.DisableOnLoopback, deployment, portable ? PostgreSqlMigrationLineage.PortableV1 : PostgreSqlMigrationLineage.Legacy)
{
    Host = "127.0.0.1", Port = databasePort, Database = deployment.Test.Database, Username = deployment.Test.Runtime,
    RequireDecisionRetention = portable
}, password);
var store = new PostgreSqlOrchestrationPersistence(source);
var workspace = Guid.NewGuid();
var otherWorkspace = Guid.NewGuid();
var owner = Guid.NewGuid();
var administrator = Guid.NewGuid();
var previewRequest = Guid.NewGuid();
var usedRequest = Guid.NewGuid();
var deniedRequest = Guid.NewGuid();
var token = CancellationToken.None;
var binding = new string('a', 64);

Check(await store.BootstrapDeclaredWorkspaceAsync(workspace, administrator, token) == SchedulingStatus.Applied, "workspace");
Check(await store.BootstrapDeclaredWorkspaceAsync(otherWorkspace, owner, token) == SchedulingStatus.Applied, "second workspace");
await store.TransactAsync(tx =>
{
    Check(tx.ChangeMembership(workspace, administrator, owner, 0, MembershipChange.Invite) == SchedulingStatus.Applied, "invite");
    Check(tx.ChangeMembership(workspace, owner, owner, 1, MembershipChange.Accept) == SchedulingStatus.Applied, "accept");
    return true;
}, token);
var preview = await Record(GuardrailRequestKind.Preview, previewRequest, Guid.Empty);
Check(preview.Allowed, "preview");
var activation = await Record(GuardrailRequestKind.Activate, preview.Grant, preview.Grant);
Check(activation.Allowed, "activation");
var grant = activation.Grant;
Check((await Record(GuardrailRequestKind.Use, usedRequest, grant)).Allowed, "use admitted");
Check(!(await Record(GuardrailRequestKind.Use, deniedRequest, grant, new string('b', 64))).Allowed, "wrong binding denied");
var afterExpiry = activation.ExpiresAt - DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(200);
if (afterExpiry > TimeSpan.Zero) await Task.Delay(afterExpiry);
Check(await store.RecordExpiredGuardrailsAsync(token) == 1, "expiry");
var countedDenials = new List<Guid>();
for (var index = 0; index < 23; index++)
{
    var denied = Guid.NewGuid();
    countedDenials.Add(denied);
    Check(!(await Record(GuardrailRequestKind.Use, denied, grant)).Allowed, "expired grant denied");
}
await store.RecordGovernanceDecisionAsync(new(GovernanceRule.GuardrailEligibility, GovernanceOutcome.Resolved,
    usedRequest, owner, PolicyDigest: binding, Before: (int)GuardrailRequestKind.Use, After: 2)
    { Workspace = workspace, Recipient = owner }, SecurityDecision.ReconciliationRequired, token);
await store.RecordGovernanceDecisionAsync(new(GovernanceRule.GuardrailEligibility, GovernanceOutcome.Resolved,
    usedRequest, owner, PolicyDigest: binding, Before: (int)GuardrailRequestKind.Use, After: 2)
    { Workspace = otherWorkspace, Recipient = owner }, SecurityDecision.ReconciliationRequired, token);

const string issuer = "https://issuer.invalid", resource = "exception-owner", assurance = "physical-presence";
using var signer = RSA.Create(2048);
await File.WriteAllTextAsync(revocations, """{"Version":1,"Issuers":[],"Keys":[],"Principals":[]}""");
var identity = ManagementIdentity.Load(new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new
{
    Resource = "ordinary", MaximumLifetimeSeconds = 300, Transport = "Classical", Signature = "Classical",
    RevocationFile = revocations,
    Owner = new { Principal = owner, Issuer = issuer, Client = "owner-client", Resource = resource,
        AuthenticationContext = assurance, MaximumAgeSeconds = 60 },
    Issuers = new[] { new { Issuer = issuer, Provider = "auth0", Clients = new[] { "owner-client" },
        Keys = new[] { new { Id = "fixture", PublicKeyPem = signer.ExportSubjectPublicKeyInfoPem() } } } },
    Links = new[] { new { Issuer = issuer, Subject = "owner", PrincipalId = owner, Kind = "User" },
        new { Issuer = issuer, Subject = "administrator", PrincipalId = administrator, Kind = "User" } }
})));
var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
builder.Services.AddRouting();
builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
await using var app = builder.Build();
GuardrailHistoryApi.Map(app, identity, store, _ => CryptoEvidence.VerifiedClassical, null);
await app.StartAsync();
var loopback = new Uri(app.Urls.Single());
using var http = new HttpClient(new LoopbackFixtureHandler(loopback));
using var cliOutput = new StringWriter();
var cli = new EngineerClient(http, new Uri("https://localhost/"), cliOutput);
var bearer = Bearer("owner");
cli.SignIn(bearer);
var route = $"https://localhost/api/v1/workspaces/{workspace:D}/governance/exception-history/{grant:D}";
var first = await Get(route, bearer, HttpStatusCode.OK);
Check(first.GetProperty("rows").GetArrayLength() == 25, "bounded first page");
var cursor = first.GetProperty("nextAfter").GetString()!;
var second = await Get(route + "?after=" + cursor, bearer, HttpStatusCode.OK);
Check(second.GetProperty("nextAfter").ValueKind == JsonValueKind.Null, "last continuation");
var actual = first.GetProperty("rows").EnumerateArray().Concat(second.GetProperty("rows").EnumerateArray()).ToArray();
var expected = new[] { (previewRequest, "Allowed"), (preview.Grant, "Allowed"), (usedRequest, "Exceptional") }
    .Append((grant, "Expired")).Concat(countedDenials.Select(id => (id, "Denied"))).Append((usedRequest, "Reconciled"));
Check(actual.Length == 28 && actual.Select(row => (row.GetProperty("request").GetGuid(), row.GetProperty("outcome").GetString()))
    .SequenceEqual(expected.Select(item => (item.Item1, (string?)item.Item2))), "independent ordered journal expectation");
Check(actual.All(row => row.EnumerateObject().Select(property => property.Name).Order()
    .SequenceEqual(new[] { "action", "at", "expiresAt", "outcome", "request" })), "allowlisted response");
await CompareCli(first);
await CompareCli(second, cursor);
Console.WriteLine("PASS privileged history SQL, HTTP, CLI parity, ordering and redaction");
await Get(route.Replace(workspace.ToString("D"), otherWorkspace.ToString("D"), StringComparison.Ordinal), bearer, HttpStatusCode.NotFound);
await Get(route, Bearer("administrator"), HttpStatusCode.Unauthorized);
await Get(route, Bearer("owner", stale: true), HttpStatusCode.Unauthorized);
await Get(route, Bearer("owner", ordinary: true), HttpStatusCode.Unauthorized);
await Get(route + "?after=invalid", bearer, HttpStatusCode.BadRequest);
await store.TransactAsync(tx =>
{
    var current = tx.FindMembership(workspace, owner)!;
    Check(tx.ChangeMembership(workspace, administrator, owner, current.Revision, MembershipChange.Disable) == SchedulingStatus.Applied,
        "membership withdrawn");
    return true;
}, token);
await Get(route, bearer, HttpStatusCode.NotFound);
await File.WriteAllTextAsync(revocations, $$"""{"Version":1,"Issuers":[],"Keys":[],"Principals":["{{owner}}"]}""");
await Get(route, bearer, HttpStatusCode.Unauthorized);
Console.WriteLine("PASS cross-tenant, ordinary credential, owner freshness, membership and identity withdrawal");
return 0;

Task<GuardrailDecision> Record(GuardrailRequestKind kind, Guid request, Guid grantId, string? seal = null) =>
    store.RecordGuardrailRequestAsync(new(kind, workspace, owner, "isolated-diagnostic", "read-fixture-marker", 1,
        request, grantId, seal ?? binding, 4), token);

async Task<JsonElement> Get(string path, string credentials, HttpStatusCode expectedStatus)
{
    using var message = new HttpRequestMessage(HttpMethod.Get, path);
    message.Headers.Authorization = new("Bearer", credentials);
    using var response = await http.SendAsync(message);
    Check(response.StatusCode == expectedStatus, $"HTTP expected {(int)expectedStatus} obtained {(int)response.StatusCode}");
    if (response.StatusCode != HttpStatusCode.OK) return default;
    Check(response.Headers.CacheControl?.NoStore == true, "uncached disclosure");
    using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
    return json.RootElement.Clone();
}

async Task CompareCli(JsonElement page, string? after = null)
{
    cliOutput.GetStringBuilder().Clear();
    string[] args = ["observe", "exception-history", workspace.ToString("D"), grant.ToString("D")];
    if (after is not null) args = [..args, after];
    Check(await cli.ExecuteAsync(args, machine: true, json: true) == 0, "CLI requested exact scope");
    using var output = JsonDocument.Parse(cliOutput.ToString());
    Check(JsonElement.DeepEquals(output.RootElement.GetProperty("data"), page), "identical JSON payload");
}

string Bearer(string subject, bool stale = false, bool ordinary = false)
{
    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    var head = Encode(JsonSerializer.SerializeToUtf8Bytes(new { typ = "at+jwt", alg = "RS256", kid = "fixture" }));
    var claims = Encode(JsonSerializer.SerializeToUtf8Bytes(new { iss = issuer, sub = subject, client_id = "owner-client",
        aud = ordinary ? "ordinary" : resource, scope = ordinary ? "platform:governance:read" : "governance:exception",
        acr = assurance, auth_time = stale ? now - 120 : now, iat = now, nbf = now, exp = now + 60 }));
    var signed = head + "." + claims;
    return signed + "." + Encode(signer.SignData(Encoding.ASCII.GetBytes(signed), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
}
static void Check(bool passed, string requirement) { if (!passed) throw new InvalidOperationException(requirement); }
static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

sealed class LoopbackFixtureHandler(Uri loopback) : DelegatingHandler(new HttpClientHandler())
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.RequestUri = new Uri(loopback, request.RequestUri!.PathAndQuery);
        return base.SendAsync(request, cancellationToken);
    }
}
