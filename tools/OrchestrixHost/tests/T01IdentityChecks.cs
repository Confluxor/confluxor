#:project ../../../src/Orchestrix.Core/Orchestrix.Core.csproj
#:include ../../../src/Orchestrix.Worker/Management/ScopedApiIdentity.cs
#:include ../../../src/Orchestrix.Worker/Management/OfflineApiIssuers.cs
#:include ../../../src/Orchestrix.Worker/Management/ManagementIdentity.cs
#:include ../../WorkspaceSignIn/PublicClientSignIn.cs

using Orchestrix.Clients;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.Management;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using static Orchestrix.Worker.Management.CryptoEvidence;
using static Orchestrix.Worker.Management.CryptoRequirement;

const string resource = "https://api.fixture.invalid";
const string scope = "workspace:read";
const string cognito = "https://cognito.fixture.invalid/pool";
const string auth0 = "https://auth0.fixture.invalid/";
const string custom = "https://custom.fixture.invalid/";
const string subject = "linked";
var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
var primary = Guid.NewGuid();
var unrelated = Guid.NewGuid();
using var oldKey = RSA.Create(2048);
using var newKey = RSA.Create(2048);
var oldPin = new ApiRsaKey("old", oldKey.ExportSubjectPublicKeyInfoPem());
var newPin = new ApiRsaKey("new", newKey.ExportSubjectPublicKeyInfoPem());
var policy = new ApiTokenPolicy(TimeSpan.FromMinutes(5), Classical, Classical);
var links = new FixtureLinks([cognito, auth0, custom], primary, unrelated);
var boundary = new ScopedApiIdentity(links, policy, new FixtureClock(now));
var strict = new ScopedApiIdentity(links, new(TimeSpan.FromMinutes(5), PostQuantumRequired, PostQuantumRequired),
    new FixtureClock(now));
var coreClient = new[] { "portal", "cli" };
var workspace = Guid.NewGuid();
var tx = new SchedulingTransaction(SchedulingSnapshot.Empty, now);
var admin = Guid.NewGuid();
Check(tx.BootstrapWorkspace(workspace, admin) == SchedulingStatus.Applied &&
    tx.ChangeMembership(workspace, admin, primary, 0, MembershipChange.Invite) == SchedulingStatus.Applied &&
    tx.ChangeMembership(workspace, primary, primary, 1, MembershipChange.Accept) == SchedulingStatus.Applied,
    "Fixture enrolls a linked engineer.");

foreach (var issuer in new[] { cognito, auth0, custom })
{
    var original = Adapter(issuer, [oldPin]);
    var rotated = Adapter(issuer, [newPin]);
    var overlap = Adapter(issuer, [oldPin, newPin]);
    var claims = new Claims(issuer, subject, resource, scope, "access", "portal", "portal",
        now.AddMinutes(-1).ToUnixTimeSeconds(), now.AddMinutes(1).ToUnixTimeSeconds(), "shared@fixture.invalid");
    var header = new Header("RS256", "old", "at+jwt");
    var portal = Sign(header, claims, oldKey);
    var cli = Sign(header, claims with { client_id = "cli", azp = "cli" }, oldKey);
    var portalActor = Auth(original, portal);
    var cliActor = Auth(original, cli);
    Check(portalActor is not null && portalActor.PrincipalId == primary &&
        cliActor is not null && cliActor.PrincipalId == primary &&
        tx.FindMembership(workspace, portalActor.PrincipalId) is { Status: MembershipStatus.Active } membership &&
        tx.FindMembership(workspace, cliActor.PrincipalId) == membership,
        "Both configured clients resolve the same active workspace membership.");
    var sameEmail = Auth(original, Sign(header, claims with { sub = "other" }, oldKey));
    Check(sameEmail?.PrincipalId == unrelated && tx.FindMembership(workspace, unrelated) is null,
        "Shared email conveys no linking or membership authority.");
    foreach (var rejected in new[]
    {
        Sign(header with { typ = "JWT" }, claims with { token_use = "id" }, oldKey),
        Sign(header, claims with { iss = "https://other.fixture.invalid/" }, oldKey),
        Sign(header, claims with { exp = now.ToUnixTimeSeconds() }, oldKey),
        Sign(header, claims with { aud = "wrong" }, oldKey),
        Sign(header, claims with { client_id = "untrusted", azp = "untrusted" }, oldKey),
        Sign(header, claims with { scope = "unrelated" }, oldKey),
        Sign(header with { alg = "PS256" }, claims, oldKey),
        Sign(header, claims, newKey),
        Sign(header with { kid = "unpublished" }, claims, oldKey)
    })
        Check(Auth(original, rejected) is null, "Reject a token that violates any verification input.");

    if (issuer == auth0)
        Check(Auth(original, Sign(header, claims with { azp = "cli" }, oldKey)) is null,
            "Conflicting Auth0 client claims cannot authorize the session.");
    var replacement = Sign(header with { kid = "new" }, claims, newKey);
    Check(Auth(original, replacement) is null && Auth(overlap, portal) is not null &&
        Auth(overlap, replacement) is not null && Auth(rotated, replacement) is not null && Auth(rotated, portal) is null,
        "Pinned overlap supports rotation and retirement.");
    Check(strict.Authorize(original, portal, resource, scope, ApiIdentityKind.User, VerifiedPostQuantum) is null,
        "Verified post-quantum transport cannot satisfy the signature requirement.");
}

var config = """
    {"Resource":"https://api.fixture.invalid","MaximumLifetimeSeconds":300,"Transport":"Classical","Signature":"Classical",
     "Issuers":[{"Issuer":"https://auth0.fixture.invalid/","Provider":"auth0","Keys":[{"Id":"old","PublicKeyPem":PEM}],
                "Clients":["portal","cli"]}],
     "Links":[{"Issuer":"https://auth0.fixture.invalid/","Subject":"linked","PrincipalId":"PRINCIPAL","Kind":"User"}]}
    """.Replace("PEM", JsonSerializer.Serialize(oldPin.PublicKeyPem, FixtureJson.Default.String))
       .Replace("PRINCIPAL", primary.ToString("D"));
using (var configuration = new MemoryStream(Encoding.UTF8.GetBytes(config)))
    Check(ManagementIdentity.Load(configuration).SupportsWorkspaceClients, "Workspace config loads a pinned issuer and client allowlist.");
Reject(() =>
{
    using var configuration = new MemoryStream(Encoding.UTF8.GetBytes(config.Replace("auth0", "unknown")));
    ManagementIdentity.Load(configuration);
}, "Unknown configured providers cannot use a fallback adapter.");
var verifiedPq = new EvidenceIssuer(new(custom, subject, resource, ImmutableArray.Create(scope),
    now.AddMinutes(-1), now.AddMinutes(-1), now.AddMinutes(1), VerifiedPostQuantum));
Check(strict.Authorize(verifiedPq, "synthetic-evidence", resource, scope, ApiIdentityKind.User, VerifiedClassical) is null &&
    strict.Authorize(verifiedPq, "synthetic-evidence", resource, scope, ApiIdentityKind.User, VerifiedPostQuantum) is not null,
    "Signature and key establishment are independently mandatory.");
Check(strict.Describe(Unverified, VerifiedClassical) == new ApiCryptoStatus(CryptoPolicyStatus.Unverified, CryptoPolicyStatus.Degraded),
    "Insufficient crypto evidence has a visible reason.");

Check(tx.ChangeMembership(workspace, admin, primary, 2, MembershipChange.Disable) == SchedulingStatus.Applied,
    "An administrator revokes the workspace membership.");
var stillSigned = Sign(new("RS256", "old", "at+jwt"),
    new(auth0, subject, resource, scope, "access", "cli", "cli", now.AddMinutes(-1).ToUnixTimeSeconds(),
        now.AddMinutes(1).ToUnixTimeSeconds(), "shared@fixture.invalid"), oldKey);
Check(Auth(Adapter(auth0, [oldPin]), stillSigned) is { } revoked && !tx.IsActiveMember(workspace, revoked.PrincipalId),
    "A still-valid token cannot supply current workspace authority after revocation.");

var registration = new PublicClientRegistration(new(auth0), new(auth0 + ".well-known/openid-configuration"),
    new(auth0 + "authorize"), new(auth0 + "oauth/token"), "cli", new("http://127.0.0.1:49152/callback/"),
    "audience", resource, scope);
var client = new PublicClientSignIn(registration);
var metadata = """
    {"issuer":"https://auth0.fixture.invalid/","authorization_endpoint":"https://auth0.fixture.invalid/authorize",
     "token_endpoint":"https://auth0.fixture.invalid/oauth/token","code_challenge_methods_supported":["S256"]}
    """;
using var discovery = JsonDocument.Parse(metadata);
client.ValidateDiscovery(discovery.RootElement);
using var wrongDiscovery = JsonDocument.Parse(metadata.Replace("/oauth/token", "/other"));
Reject(() => client.ValidateDiscovery(wrongDiscovery.RootElement), "Discovery cannot replace a pinned endpoint.");
var query = Form(client.AuthorizationUri().Query.TrimStart('?'));
Check(query["code_challenge_method"] == "S256" && query["response_type"] == "code" &&
    query["audience"] == resource && !query.ContainsKey("code_verifier") && !query.ContainsKey("client_secret"),
    "The authorization URI carries a PKCE challenge and no secrets.");
Reject(() => client.Redeem(registration.RedirectUri, "wrong-state", "fixture-code"), "Reject callback state mismatch.");
using var exchange = client.Redeem(registration.RedirectUri, query["state"], "fixture-code");
var form = Form(await exchange.Content!.ReadAsStringAsync());
Check(query["code_challenge"] == Encode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]))) &&
    form["client_id"] == "cli" && !form.ContainsKey("client_secret"), "Redeem only with the same verifier.");
Reject(() => client.Redeem(registration.RedirectUri, query["state"], "fixture-code"), "Reject exchange replay.");
Console.WriteLine("PASS T01IdentityChecks scenario");
return 0;

OfflineRsaApiIssuer Adapter(string issuer, ApiRsaKey[] keys) => issuer switch
{
    cognito => new CognitoApiIssuer(issuer, keys, coreClient),
    auth0 => new Auth0ApiIssuer(issuer, keys, coreClient),
    _ => new CustomIssuer(issuer, keys, coreClient)
};
ApiActor? Auth(IApiIssuerAdapter adapter, string token) =>
    boundary.Authorize(adapter, token, resource, scope, ApiIdentityKind.User, VerifiedClassical);

static string Sign(Header header, Claims claims, RSA key)
{
    var input = Encode(JsonSerializer.SerializeToUtf8Bytes(header, FixtureJson.Default.Header)) + "." +
        Encode(JsonSerializer.SerializeToUtf8Bytes(claims, FixtureJson.Default.Claims));
    return input + "." + Encode(key.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
}
static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
static Dictionary<string, string> Form(string text) => text.Split('&').Select(part => part.Split('=', 2))
    .ToDictionary(parts => Uri.UnescapeDataString(parts[0]), parts => Uri.UnescapeDataString(parts[1]));
static void Check(bool passed, string reason)
{
    if (!passed) throw new InvalidOperationException(reason);
}
static void Reject(Action action, string reason)
{
    try { action(); }
    catch (InvalidOperationException) { return; }
    throw new InvalidOperationException(reason);
}

sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
sealed class FixtureLinks(string[] issuers, Guid primary, Guid unrelated) : IApiIdentityLinks
{
    public ApiIdentityLink? FindVerified(string issuer, string subject) =>
        issuers.Contains(issuer, StringComparer.Ordinal) ? subject switch
        {
            "linked" => new(primary, ApiIdentityKind.User),
            "other" => new(unrelated, ApiIdentityKind.User),
            _ => null
        } : null;
}
sealed class CustomIssuer(string issuer, ApiRsaKey[] keys, string[] clients) : OfflineRsaApiIssuer(issuer, keys, clients)
{
    protected override bool IsAccessToken(JsonElement header, JsonElement claims) =>
        Read(header, "typ") == "at+jwt" && Read(claims, "token_use") == "access";
}
sealed class EvidenceIssuer(VerifiedApiToken token) : IApiIssuerAdapter
{
    public string Issuer => token.Issuer;
    public VerifiedApiToken? VerifyAccessToken(string bearer) => bearer == "synthetic-evidence" ? token : null;
}
internal sealed record Header(string alg, string kid, string typ);
internal sealed record Claims(string iss, string sub, string aud, string scope, string token_use, string client_id,
    string azp, long iat, long exp, string email);
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(Header))]
[JsonSerializable(typeof(Claims))]
internal sealed partial class FixtureJson : JsonSerializerContext
{
}
