using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Confluxor.Worker.Management;

if (args is not [var portText, var ca] || !int.TryParse(portText, out var port) || !File.Exists(ca))
    throw new ArgumentException("Expected disposable PostgreSQL port and exact fixture CA.");
var password = Console.ReadLine() ?? throw new InvalidOperationException("Expected fixture password on standard input.");
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
var token = deadline.Token;
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
var database = PostgreSqlDeploymentIdentity.Orchestrix;
PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, database, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, Database = database.Test.Database, RootCertificateFile = ca,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? database.Test.Migrator : database.Test.Runtime,
    RequireDecisionRetention = purpose == PostgreSqlConnectionPurpose.TestRuntime,
}, password);
await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration))
{
    var catalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1);
    var result = await new MigrationRunner(catalog).RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true), token);
    Need(result.Error == MigrationError.None && catalog.Migrations.Length >= 40 &&
        result.Committed.Select(row => (row.Id, row.Checksum)).SequenceEqual(catalog.Migrations.Select(row => (row.Id, row.Checksum))),
        "portable migrations over verified fixture TLS");
}
await using var source = Connect(PostgreSqlConnectionPurpose.TestRuntime);
var store = new PostgreSqlOrchestrationPersistence(source);
var first = new Principal("https://first.identity.fixture.invalid/pool", "cognito", Guid.NewGuid(), Guid.NewGuid());
var second = new Principal("https://second.identity.fixture.invalid/", "auth0", Guid.NewGuid(), Guid.NewGuid());
var service = Guid.NewGuid();
const string resource = "https://worker.fixture.invalid", client = "shared-client", subject = "shared-subject", keyId = "shared-pin";
using var firstKey = RSA.Create(2048);
using var secondKey = RSA.Create(2048);
var issuers = new[] { (Principal: first, Signer: firstKey), (Principal: second, Signer: secondKey) };
foreach (var (principal, _) in issuers)
    Need(await store.BootstrapDeclaredWorkspaceAsync(principal.Workspace, principal.Id, token) == SchedulingStatus.Applied,
        "workspace fixture has a real distinct membership");

var revocations = Path.Combine(Path.GetDirectoryName(ca)!, "issuer-disambiguation-revocations.json");
WriteRevocations([]);
var identity = Load(new[] { first, second }.Select(item => new Link(item.Issuer, subject, item.Id, "User"))
    .Append(new(second.Issuer, "service", service, "Service")).ToArray());
var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
builder.Services.AddRouting();
builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
await using var app = builder.Build();
// A synthetic handshake isolates identity and response authorization. The real
// TLS fixture is PostgreSQL; this is not managed HTTPS listener qualification.
WorkspaceApi.MapHosted(app, store, identity, _ => CryptoEvidence.VerifiedClassical);
await app.StartAsync(token);
using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

var firstToken = Bearer(first, firstKey, subject);
var secondToken = Bearer(second, secondKey, subject);
await OwnAsync(first, firstToken);
await OwnAsync(second, secondToken);
await Request(first.Workspace, secondToken, HttpStatusCode.NotFound);
await Request(second.Workspace, firstToken, HttpStatusCode.NotFound);
Console.WriteLine("PASS simultaneous shared subjects, key IDs and client IDs map only to their exact workspaces");

await Request(first.Workspace, Bearer(first, secondKey, subject), HttpStatusCode.Unauthorized);
await Request(second.Workspace, Bearer(second, firstKey, subject), HttpStatusCode.Unauthorized);
await Request(first.Workspace, Bearer(first, firstKey, "unmapped"), HttpStatusCode.Unauthorized);
await Request(second.Workspace, Bearer(second, secondKey, "service"), HttpStatusCode.Unauthorized);
await OwnAsync(first, firstToken);
await OwnAsync(second, secondToken);
Console.WriteLine("PASS foreign signing key, unmapped subject and service token cannot borrow human authority");

WriteRevocations([new(first.Issuer, keyId)]);
await Request(first.Workspace, firstToken, HttpStatusCode.Unauthorized);
await OwnAsync(second, secondToken);
WriteRevocations([new(first.Issuer, keyId), new(second.Issuer, keyId)]);
await Request(first.Workspace, firstToken, HttpStatusCode.Unauthorized);
await Request(second.Workspace, secondToken, HttpStatusCode.Unauthorized);
Console.WriteLine("PASS hot per-issuer signing-key withdrawal leaves the other issuer's shared key ID active");

try
{
    _ = Load([new(first.Issuer, subject, first.Id, "User"), new(second.Issuer, "service", first.Id, "Service")]);
    throw new InvalidOperationException("Mixed human and service identity configuration was accepted.");
}
catch (InvalidOperationException error) when (error.Message == "User and service principals must be distinct.") { }
Console.WriteLine("PASS shared internal principal cannot link a human and service across issuers");
Console.WriteLine("PASS V05 multi-issuer workspace identity (4 checks)");
return 0;

ManagementIdentity Load(Link[] links) => ManagementIdentity.Load(new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new
{
    Resource = resource, MaximumLifetimeSeconds = 300, Transport = "Classical", Signature = "Classical", RevocationFile = revocations,
    Issuers = issuers.Select(entry => new { entry.Principal.Issuer, entry.Principal.Provider, Clients = new[] { client },
        Keys = new[] { new { Id = keyId, PublicKeyPem = entry.Signer.ExportSubjectPublicKeyInfoPem() } } }),
    Links = links
})));

async Task OwnAsync(Principal expected, string bearer)
{
    var bytes = await Request(expected.Workspace, bearer, HttpStatusCode.OK);
    var membership = JsonSerializer.Deserialize<WorkspaceMembership>(bytes, JsonSerializerOptions.Web);
    Need(membership is { Status: MembershipStatus.Active, Revision: 1 } && membership.Principal == expected.Id &&
        membership.Workspace == expected.Workspace, "authenticated workspace response must name the exact issuer-mapped principal");
}

async Task<byte[]> Request(Guid workspace, string bearer, HttpStatusCode expected)
{
    using var message = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/workspaces/{workspace:D}/membership");
    message.Headers.Authorization = new("Bearer", bearer);
    using var result = await http.SendAsync(message, token);
    Need(result.StatusCode == expected, $"expected HTTP {(int)expected}, got {(int)result.StatusCode}");
    var bytes = await result.Content.ReadAsByteArrayAsync(token);
    Need(expected == HttpStatusCode.OK ? result.Headers.CacheControl?.NoStore == true : bytes.Length == 0,
        "protected disclosure must prohibit caching, and refusal must not send membership data");
    return bytes;
}

void WriteRevocations(WithdrawnKey[] keys)
{
    var staging = revocations + ".stage";
    File.WriteAllBytes(staging, JsonSerializer.SerializeToUtf8Bytes(new
    { Version = 1, Issuers = Array.Empty<string>(), Keys = keys, Principals = Array.Empty<Guid>() }));
    File.Move(staging, revocations, overwrite: true);
}

string Bearer(Principal principal, RSA key, string requestedSubject)
{
    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    var header = Encode(JsonSerializer.SerializeToUtf8Bytes(new { typ = "at+jwt", alg = "RS256", kid = keyId }));
    var claims = Encode(JsonSerializer.SerializeToUtf8Bytes(new { iss = principal.Issuer, sub = requestedSubject,
        client_id = client, azp = client, aud = resource, scope = "workspace:read", token_use = "access", iat = now, nbf = now, exp = now + 60 }));
    var signed = header + "." + claims;
    return signed + "." + Encode(key.SignData(Encoding.ASCII.GetBytes(signed), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
}
static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
sealed record Principal(string Issuer, string Provider, Guid Id, Guid Workspace);
sealed record Link(string Issuer, string Subject, Guid PrincipalId, string Kind);
sealed record WithdrawnKey(string Issuer, string Id);
