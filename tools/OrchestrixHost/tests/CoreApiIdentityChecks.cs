#:include ../../../src/Orchestrix.Worker/Management/ScopedApiIdentity.cs
#:include ../../../src/Orchestrix.Worker/Management/OfflineApiIssuers.cs
#:include ../../../src/Orchestrix.Worker/Management/ManagementIdentity.cs
#:include ../../../src/Orchestrix.Worker/Management/ManagementAccess.cs
#:include ../../../src/Orchestrix.Worker/Management/WindowsManagementStorage.cs

using Orchestrix.Worker.Management;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using static Orchestrix.Worker.Management.CryptoEvidence;
using static Orchestrix.Worker.Management.CryptoRequirement;

var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
var clock = new FixtureClock(now);
var user = new ApiIdentityLink(Guid.NewGuid(), ApiIdentityKind.User);
var service = new ApiIdentityLink(Guid.NewGuid(), ApiIdentityKind.Service);
const string issuer = "https://fixture.invalid/";
var links = new FixtureLinks(issuer, user, service);
var policy = new ApiTokenPolicy(TimeSpan.FromMinutes(5), Classical, Classical);
var adapter = new FixtureIssuer(new(issuer, "user", "workspace-a", ["question:answer"], now.AddMinutes(-1),
    now.AddMinutes(-1), now.AddMinutes(1), VerifiedClassical));
var boundary = new ScopedApiIdentity(links, policy, clock);
Require(boundary.Authorize(adapter, "client-a", "workspace-a", "question:answer", ApiIdentityKind.User, VerifiedClassical)
    == new ApiActor(user.PrincipalId, ApiIdentityKind.User), "Resolve verified user");
Require(boundary.Authorize(adapter, "client-b", "workspace-a", "question:answer", ApiIdentityKind.User, VerifiedClassical)
    == new ApiActor(user.PrincipalId, ApiIdentityKind.User), "Resolve same principal across clients");
Require(boundary.Authorize(adapter, "invalid", "workspace-a", "question:answer", ApiIdentityKind.User, VerifiedClassical)
    is null, "Rejected token");
Require(boundary.Authorize(adapter, "client-a", "workspace-b", "question:answer", ApiIdentityKind.User, VerifiedClassical)
    is null, "Deny resource mismatch");
Require(boundary.Authorize(adapter, "client-a", "workspace-a", "question:assign", ApiIdentityKind.User, VerifiedClassical)
    is null, "Deny scope mismatch");
Require(boundary.Authorize(adapter, "client-a", "workspace-a", "question:answer", ApiIdentityKind.Service, VerifiedClassical)
    is null, "User token cannot become a service actor");

var strictTransport = new ScopedApiIdentity(links, policy with { Transport = PostQuantumRequired }, clock);
var verifiedBefore = adapter.Calls;
Require(strictTransport.Authorize(adapter, "client-a", "workspace-a", "question:answer", ApiIdentityKind.User, VerifiedClassical)
    is null && adapter.Calls == verifiedBefore, "Missing transport requirement denies before token processing");
var strictSignature = new ScopedApiIdentity(links, policy with { Signature = PostQuantumRequired }, clock);
Require(strictSignature.Authorize(adapter, "client-a", "workspace-a", "question:answer", ApiIdentityKind.User, VerifiedPostQuantum)
    is null, "Verified key establishment does not satisfy signature policy");
using var signingKey = RSA.Create(2048);
using var wrongKey = RSA.Create(2048);
var keys = new[] { new ApiRsaKey("offline", signingKey.ExportSubjectPublicKeyInfoPem()) };
const string cognito = "https://fixture.invalid/cognito";
const string auth0 = "https://auth0.fixture.invalid/";
const string custom = "https://fixture.invalid/custom";
var resolved = new ScopedApiIdentity(new SharedFixtureLinks([cognito, auth0, custom], user), policy, clock);
var management = new ManagementIdentity(resolved,
    [new CognitoApiIssuer(cognito, keys), new Auth0ApiIssuer(auth0, keys), new CustomIssuer(custom, keys)], "workspace-a");
foreach (var profile in new[] { cognito, auth0, custom })
{
    Require(Auth(Token(profile, "workspace-a", signingKey)) == new ApiActor(user.PrincipalId, ApiIdentityKind.User),
        "Every verified issuer resolves the same linked actor.");
    Require(Auth(Token(profile, "workspace-b", signingKey)) is null, "A valid signature cannot cross resources.");
    Require(Auth(Token(profile, "workspace-a", wrongKey)) is null, "Reject signatures from unpinned keys.");
    Require(Auth(Token(profile, "workspace-a", signingKey, access: false)) is null, "Reject identity token profiles.");
    Require(Auth(Token(profile, "workspace-a", signingKey), Unverified) is null, "Require transport evidence.");
}
// Exercise the same file loader the management host uses.
var configPath = Path.GetTempFileName();
try
{
    var pem = JsonSerializer.Serialize(signingKey.ExportSubjectPublicKeyInfoPem(), FixtureJson.Default.String);
    var config = """
        {"Resource":"workspace-a","MaximumLifetimeSeconds":300,"Transport":"Classical","Signature":"Classical",
         "Issuers":[{"Issuer":"https://fixture.invalid/cognito","Keys":[{"Id":"offline","PublicKeyPem":PEM}]}],
         "Links":[{"Issuer":"https://fixture.invalid/cognito","Subject":"user","PrincipalId":"PRINCIPAL","Kind":"User"}]}
        """.Replace("PEM", pem).Replace("PRINCIPAL", user.PrincipalId.ToString());
    File.WriteAllText(configPath, config);
    Require(ManagementIdentity.Load(configPath).IsVerifiedUser(user.PrincipalId),
        "Host configuration resolves the configured user");

    void RejectConfig(string invalid)
    {
        File.WriteAllText(configPath, invalid);
        try { _ = ManagementIdentity.Load(configPath); }
        catch (JsonException) { return; }
        throw new InvalidOperationException("Invalid identity configuration was accepted");
    }
    RejectConfig(config.Replace("\"Transport\":\"Classical\"", "\"Transport\":0"));
    RejectConfig(config.Replace("\"Kind\":\"User\"", "\"Kind\":0"));
    RejectConfig(config.Replace("\"Resource\":", "\"Unexpected\":true,\"Resource\":"));
}
finally { File.Delete(configPath); }
Console.WriteLine("PASS CoreApiIdentityChecks scenario");
return 0;

ApiActor? Auth(string bearer, CryptoEvidence transport = VerifiedClassical) =>
    management.Authorize("Bearer " + bearer, "question:answer", ApiIdentityKind.User, transport);

string Token(string tokenIssuer, string resource, RSA key, bool access = true)
{
    var header = Encode(JsonSerializer.SerializeToUtf8Bytes(
        new FixtureHeader("RS256", "offline", access ? "at+jwt" : "JWT"), FixtureJson.Default.FixtureHeader));
    var payload = Encode(JsonSerializer.SerializeToUtf8Bytes(
        new FixtureClaims(tokenIssuer, "user", resource, "question:answer", access ? "access" : "id",
            now.AddMinutes(-1).ToUnixTimeSeconds(), now.AddMinutes(1).ToUnixTimeSeconds()),
        FixtureJson.Default.FixtureClaims));
    var input = header + "." + payload;
    return input + "." + Encode(key.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
}

static string Encode(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

static void Require(bool condition, string contract)
{
    if (!condition)
        throw new InvalidOperationException(contract);
}

sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

sealed class FixtureIssuer(VerifiedApiToken token) : IApiIssuerAdapter
{
    public string Issuer => token.Issuer;
    public int Calls { get; private set; }
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        Calls++;
        return bearer is "client-a" or "client-b" ? token : null;
    }
}

sealed class FixtureLinks(string issuer, ApiIdentityLink user, ApiIdentityLink service) : IApiIdentityLinks
{
    public ApiIdentityLink? FindVerified(string actualIssuer, string subject) =>
        actualIssuer != issuer ? null : subject switch { "user" => user, "service" => service, _ => null };
}

sealed class CustomIssuer(string issuer, IEnumerable<ApiRsaKey> keys) : OfflineRsaApiIssuer(issuer, keys)
{
    protected override bool IsAccessToken(JsonElement header, JsonElement claims) => Read(header, "typ") == "at+jwt";
}

sealed class SharedFixtureLinks(string[] issuers, ApiIdentityLink user) : IApiIdentityLinks
{
    public ApiIdentityLink? FindVerified(string issuer, string subject) =>
        issuers.Contains(issuer, StringComparer.Ordinal) && subject == "user" ? user : null;
}

internal sealed record FixtureHeader(string alg, string kid, string typ);
internal sealed record FixtureClaims(string iss, string sub, string aud, string scope,
    string token_use, long iat, long exp);

[JsonSerializable(typeof(FixtureHeader))]
[JsonSerializable(typeof(FixtureClaims))]
[JsonSerializable(typeof(string))]
internal partial class FixtureJson : JsonSerializerContext
{
}
