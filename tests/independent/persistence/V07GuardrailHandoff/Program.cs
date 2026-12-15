using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Confluxor.Worker.Management;

if (args is not [var portText, var anchor] || !int.TryParse(portText, out var port))
    throw new ArgumentException("Supply the private PostgreSQL fixture port and exact TLS anchor.");
var password = Console.ReadLine() ?? throw new InvalidOperationException("Expected fixture password on standard input.");
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
var database = PostgreSqlDeploymentIdentity.Orchestrix;
PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, database, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, Database = database.Test.Database, RootCertificateFile = anchor,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? database.Test.Migrator : database.Test.Runtime
}, password);
await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration))
{
    var result = await new MigrationRunner(MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1))
        .RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true));
    Need(result.Error == MigrationError.None && result.Committed.Length == 41, "portable migrations over VerifyFull");
}
await using var source = Connect(PostgreSqlConnectionPurpose.TestRuntime);
var store = new PostgreSqlOrchestrationPersistence(source);
var workspace = Guid.NewGuid();
var owner = Guid.NewGuid();
var administrator = Guid.NewGuid();
var request = Guid.NewGuid();
Need(await store.BootstrapDeclaredWorkspaceAsync(workspace, administrator, default) == SchedulingStatus.Applied, "workspace bootstrap");
await store.TransactAsync(tx =>
{
    Need(tx.ChangeMembership(workspace, administrator, owner, 0, MembershipChange.Invite) == SchedulingStatus.Applied, "invite");
    Need(tx.ChangeMembership(workspace, owner, owner, 1, MembershipChange.Accept) == SchedulingStatus.Applied, "accept");
    return true;
}, default);
var preview = await Record(GuardrailRequestKind.Preview, request, Guid.Empty);
Need(preview.Allowed, "preview along the exact exception history lineage");
var activation = await Record(GuardrailRequestKind.Activate, preview.Grant, preview.Grant);
Need(activation.Allowed && activation.Grant != preview.Grant, "activation issues a distinct history lookup grant");

var revocations = Path.Combine(Path.GetDirectoryName(anchor)!, "history-handoff-revocations.json");
const string issuer = "https://issuer.invalid", resource = "exception-owner", assurance = "physical-presence";
using var signer = RSA.Create(2048);
WriteRevocations([]);
var identity = ManagementIdentity.Load(new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new
{
    Resource = "ordinary", MaximumLifetimeSeconds = 300, Transport = "Classical", Signature = "Classical",
    RevocationFile = revocations,
    Owner = new { Principal = owner, Issuer = issuer, Client = "owner-client", Resource = resource,
        AuthenticationContext = assurance, MaximumAgeSeconds = 60 },
    Issuers = new[] { new { Issuer = issuer, Provider = "auth0", Clients = new[] { "owner-client" },
        Keys = new[] { new { Id = "fixture", PublicKeyPem = signer.ExportSubjectPublicKeyInfoPem() } } } },
    Links = new[] { new { Issuer = issuer, Subject = "owner", PrincipalId = owner, Kind = "User" } }
})));
var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
builder.Services.AddRouting();
builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
await using var app = builder.Build();
var handoffs = 0;
Action? betweenProjectionAndHandoff = null;
GuardrailHistoryApi.Map(app, identity, store, _ => CryptoEvidence.VerifiedClassical, () =>
{
    Interlocked.Increment(ref handoffs);
    Interlocked.Exchange(ref betweenProjectionAndHandoff, null)?.Invoke();
    return new ObservedEpoch();
});
await app.StartAsync();
using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
var route = $"/api/v1/workspaces/{workspace:D}/governance/exception-history/{activation.Grant:D}";

var accepted = await Read(HttpStatusCode.OK, projected: true);
using (var json = JsonDocument.Parse(accepted))
{
    var result = json.RootElement;
    Need(result.GetProperty("rows").EnumerateArray().Select(row => row.GetProperty("request").GetGuid())
        .SequenceEqual([request, preview.Grant]), "exact allowed HTTP payload includes the committed decisions in order");
}
Console.WriteLine("PASS current owner receives the exact retained history");

betweenProjectionAndHandoff = () => WriteRevocations([owner]);
Need((await Read(HttpStatusCode.NotFound, projected: true)).Length == 0, "late identity withdrawal returned no projected bytes");
Need((await Read(HttpStatusCode.Unauthorized, projected: false)).Length == 0, "subsequent request denied at authentication");
WriteRevocations([]);
Need((await Read(HttpStatusCode.OK, projected: true)).SequenceEqual(accepted), "lifting the synthetic revocation preserves exact history");
Console.WriteLine("PASS identity revocation after projection refuses handoff and preserves history");

betweenProjectionAndHandoff = () => store.TransactAsync(tx =>
{
    var membership = tx.FindMembership(workspace, owner) ?? throw new InvalidOperationException("Missing active membership.");
    Need(tx.ChangeMembership(workspace, administrator, owner, membership.Revision, MembershipChange.Disable) == SchedulingStatus.Applied,
        "membership withdrawal committed before handoff");
    return true;
}, default).GetAwaiter().GetResult();
Need((await Read(HttpStatusCode.NotFound, projected: true)).Length == 0, "late membership withdrawal returned no projected bytes");
Need((await Read(HttpStatusCode.NotFound, projected: false)).Length == 0, "subsequent request denied before projection");
Console.WriteLine("PASS committed membership withdrawal after projection refuses handoff");
Console.WriteLine("PASS V07 guardrail history disclosure handoff (3 checks)");
return 0;

Task<GuardrailDecision> Record(GuardrailRequestKind action, Guid id, Guid grant) =>
    store.RecordGuardrailRequestAsync(new(action, workspace, owner, "isolated-diagnostic", "read-fixture-marker", 1,
        id, grant, new string('a', 64), 30), default);

async Task<byte[]> Read(HttpStatusCode expected, bool projected)
{
    var previously = Volatile.Read(ref handoffs);
    using var message = new HttpRequestMessage(HttpMethod.Get, route);
    message.Headers.Authorization = new("Bearer", Bearer());
    using var response = await http.SendAsync(message);
    Need(response.StatusCode == expected, $"expected HTTP {(int)expected}, got {(int)response.StatusCode}");
    Need(response.Headers.CacheControl?.NoStore == true, "governance response prohibits caching");
    Need(Volatile.Read(ref handoffs) == previously + (projected ? 1 : 0), "request reached expected projection checkpoint");
    return await response.Content.ReadAsByteArrayAsync();
}

void WriteRevocations(Guid[] principals)
{
    var stage = revocations + ".stage";
    File.WriteAllBytes(stage, JsonSerializer.SerializeToUtf8Bytes(new { Version = 1, Issuers = Array.Empty<string>(), Keys = Array.Empty<string>(), Principals = principals }));
    File.Move(stage, revocations, overwrite: true);
}

string Bearer()
{
    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    var header = Encode(JsonSerializer.SerializeToUtf8Bytes(new { typ = "at+jwt", alg = "RS256", kid = "fixture" }));
    var claims = Encode(JsonSerializer.SerializeToUtf8Bytes(new { iss = issuer, sub = "owner", client_id = "owner-client",
        aud = resource, scope = "governance:exception", acr = assurance, auth_time = now, iat = now, nbf = now, exp = now + 60 }));
    var signed = header + "." + claims;
    return signed + "." + Encode(signer.SignData(Encoding.ASCII.GetBytes(signed), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
}
static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
static void Need(bool condition, string description) { if (!condition) throw new InvalidOperationException(description); }

sealed class ObservedEpoch : IDisposable { public void Dispose() { } }
