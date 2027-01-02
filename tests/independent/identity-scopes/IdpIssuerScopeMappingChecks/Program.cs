using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Clients;
using Confluxor.Worker.Management;

const string resource = "https://worker.fixture.invalid";
const string cognito = "https://cognito.fixture.invalid/pool";
const string auth0 = "https://auth0.fixture.invalid/";
const string client = "fixture-client";
const string subject = "fixture-user";
const string keyId = "fixture-key";
var checks = 0;
using var signingKey = RSA.Create(2048);
ApiRsaKey pin = new(keyId, signingKey.ExportSubjectPublicKeyInfoPem());
var mappings = new Dictionary<string, string>(StringComparer.Ordinal)
{
    ["https://api.fixture.invalid/workspace:read"] = "workspace:read",
    ["https://api.fixture.invalid/workspace:join"] = "workspace:join",
    ["https://api.fixture.invalid/workspace:admin"] = "workspace:admin",
    ["https://api.fixture.invalid/question:answer"] = "question:answer",
    ["https://api.fixture.invalid/identity:read"] = "identity:read",
    ["https://api.fixture.invalid/installation:bootstrap"] = "installation:bootstrap",
    ["https://api.fixture.invalid/governance:exception"] = "governance:exception"
};
var cognitoAdapter = new CognitoApiIssuer(cognito, [pin], [client], mappings);
var mixed = Sign(cognito, signingKey, "https://api.fixture.invalid/workspace:read " +
    "https://api.fixture.invalid/workspace:join https://api.fixture.invalid/workspace:admin " +
    "https://other.fixture.invalid/workspace:read");
var verified = cognitoAdapter.VerifyAccessToken(mixed);
Need(verified?.Scopes.SequenceEqual(["workspace:read", "workspace:join", "workspace:admin"]) == true,
    "Cognito scopes map exactly and other resource-server scopes are discarded.");
var links = new FixtureLinks(cognito, subject);
var boundary = new ScopedApiIdentity(links,
    new(TimeSpan.FromMinutes(3), CryptoRequirement.Classical, CryptoRequirement.Classical), TimeProvider.System);
Need(boundary.Authorize(cognitoAdapter, mixed, resource, "workspace:read", ApiIdentityKind.User,
    CryptoEvidence.VerifiedClassical) is not null, "Mapped workspace:read should authorize.");
Need(boundary.Authorize(cognitoAdapter, mixed, resource, "workspace:join", ApiIdentityKind.User,
    CryptoEvidence.VerifiedClassical) is not null, "Mapped workspace:join should authorize its route.");
Need(boundary.Authorize(cognitoAdapter, mixed, resource, "workspace:admin", ApiIdentityKind.User,
    CryptoEvidence.VerifiedClassical) is not null, "Mapped workspace:admin should authorize its admin route.");
foreach (var mismatch in new[] { "https://api.fixture.invalid/workspace:READ",
             "https://api.fixture.invalid/workspace:read-extra", "https://api.fixture.invalid/workspace:rea" })
    Need(boundary.Authorize(cognitoAdapter, Sign(cognito, signingKey, mismatch), resource, "workspace:read",
        ApiIdentityKind.User, CryptoEvidence.VerifiedClassical) is null,
        "Case, extra-character and missing-character mismatches must deny.");
Need(cognitoAdapter.VerifyAccessToken(Sign(cognito, signingKey, "https://other.fixture.invalid/workspace:read"))?.Scopes.IsEmpty == true,
    "Unmapped scopes must grant nothing.");

var auth0Adapter = new Auth0ApiIssuer(auth0, [pin], [client]);
Need(auth0Adapter.VerifyAccessToken(Sign(auth0, signingKey, "workspace:read", auth0))?.Scopes.Contains("workspace:read") == true,
    "An issuer without a map must preserve pass-through behavior.");
var secondCognito = new CognitoApiIssuer("https://cognito.fixture.invalid/other", [pin], [client],
    new Dictionary<string, string> { ["https://other.api.invalid/workspace:read"] = "workspace:read" });
Need(secondCognito.VerifyAccessToken(Sign(secondCognito.Issuer, signingKey,
    "https://api.fixture.invalid/workspace:read"))?.Scopes.IsEmpty == true,
    "Scope mappings must remain isolated by issuer.");

var principal = Guid.Parse("11111111-1111-4111-8111-111111111111");
Need(InvalidMappingChecks.Rejected(scopes => LoadIdentity(scopes),
    new Dictionary<string, string> { ["provider:read"] = "workspace:unknown" }, "unknown Confluxor scope"),
    "Unknown targets must reject startup with a clear error.");
Need(InvalidMappingChecks.Rejected(scopes => LoadIdentity(scopes),
    new Dictionary<string, string> { ["provider:read"] = "workspace:read", ["provider:admin"] = "workspace:read" },
    "unique Confluxor scope targets"), "Duplicate targets must reject startup with a clear error.");
Need(InvalidMappingChecks.Rejected(scopes => LoadIdentity(scopes),
    new Dictionary<string, string> { ["provider scope"] = "workspace:read" },
    "without whitespace or control characters"), "Provider scope whitespace must reject startup.");
Need(InvalidMappingChecks.Rejected(scopes => LoadIdentity(scopes),
    new Dictionary<string, string> { ["provider:read"] = "" },
    "without whitespace or control characters"), "Empty targets must reject startup.");
Need(InvalidMappingChecks.Rejected(scopes => LoadIdentity(scopes),
    new Dictionary<string, string> { ["provider:read"] = "workspace:\u0001read" },
    "without whitespace or control characters"), "Control characters must reject startup.");
Need(InvalidMappingChecks.Rejected(scopes => LoadIdentity(scopes),
    new Dictionary<string, string> { [new string('x', 2049)] = "workspace:read" },
    "without whitespace or control characters"), "Oversized names must reject startup.");
Need(InvalidMappingChecks.Rejected(scopes => LoadIdentity(scopes),
    Enumerable.Range(0, 33).ToDictionary(index => "provider:" + index,
        index => index == 0 ? "workspace:read" : "workspace:join"), "more than 32 entries"),
    "More than 32 mapping entries must reject startup.");

object IdentityConfig(IReadOnlyDictionary<string, string> scopes, string[]? clients = null,
    string? revocationFile = null, OwnerReauthentication? owner = null) => new
{
    Resource = resource,
    MaximumLifetimeSeconds = 180,
    Transport = "Classical",
    Signature = "Classical",
    Issuers = new[] { new { Issuer = cognito, Provider = "cognito", Clients = clients ?? [client], Keys = new[] { pin }, Scopes = scopes } },
    Links = new[] { new { Issuer = cognito, Subject = subject, PrincipalId = principal, Kind = "User" } },
    RevocationFile = revocationFile,
    Owner = owner
};
ManagementIdentity LoadIdentity(IReadOnlyDictionary<string, string> scopes, string[]? clients = null,
    string? revocationFile = null, OwnerReauthentication? owner = null) =>
    ManagementIdentity.Load(new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(
        IdentityConfig(scopes, clients, revocationFile, owner))));
var identity = LoadIdentity(mappings);
Need(identity.Authorize("Bearer " + mixed, "workspace:read", ApiIdentityKind.User,
    CryptoEvidence.VerifiedClassical) is { PrincipalId: var authorizedPrincipal } && authorizedPrincipal == principal,
    "A Cognito bearer token with mapped scopes must authorize the CLI/API read route.");
Need(identity.Authorize("Bearer " + mixed, "workspace:join", ApiIdentityKind.User,
    CryptoEvidence.VerifiedClassical) is not null &&
    identity.Authorize("Bearer " + mixed, "workspace:admin", ApiIdentityKind.User,
        CryptoEvidence.VerifiedClassical) is not null,
    "Cognito bearer tokens must authorize mapped join and admin routes.");
TeamPortalRegistration Registration(string scope) => new(cognito, "https://cognito.fixture.invalid/discovery",
    "https://cognito.fixture.invalid/authorize", "https://cognito.fixture.invalid/token", client,
    "https://console.fixture.invalid/team/callback", "resource", resource, scope);
var providerScope = "https://api.fixture.invalid/workspace:read https://api.fixture.invalid/workspace:join";
var adapted = identity.AdaptPortalRegistration(Registration(providerScope));
Need(adapted.Scope == providerScope &&
    adapted.ScopeMappings?.Count == 2 && adapted.ScopeMappings.ContainsKey("https://api.fixture.invalid/workspace:read") &&
    adapted.ScopeMappings.ContainsKey("https://api.fixture.invalid/workspace:join"),
    "Portal registration must publish only mappings for its requested provider scopes.");
var cliSignIn = new PublicClientSignIn(new(new(cognito), new("https://cognito.fixture.invalid/discovery"),
    new("https://cognito.fixture.invalid/authorize"), new("https://cognito.fixture.invalid/token"), client,
    new("http://127.0.0.1:49152/callback/"), "resource", resource, adapted.Scope));
var cliScope = Uri.UnescapeDataString(cliSignIn.AuthorizationUri().Query.TrimStart('?').Split('&')
    .Single(parameter => Uri.UnescapeDataString(parameter.Split('=', 2)[0]) == "scope").Split('=', 2)[1]);
Need(cliScope == providerScope, "CLI Cognito sign-in must request the provider's configured full scope names unchanged.");
var owner = identity.AdaptPortalRegistration(Registration("https://api.fixture.invalid/installation:bootstrap"));
var exception = identity.AdaptPortalRegistration(Registration("https://api.fixture.invalid/governance:exception"));
Need(owner.Scope == "https://api.fixture.invalid/installation:bootstrap" &&
    exception.Scope == "https://api.fixture.invalid/governance:exception",
    "Owner bootstrap and exception registrations must preserve configured Cognito scope names.");
Need(owner.ScopeMappings?.Count == 1 && owner.ScopeMappings.ContainsKey(owner.Scope) &&
    exception.ScopeMappings?.Count == 1 && exception.ScopeMappings.ContainsKey(exception.Scope),
    "Owner registrations must publish only the mapping required by each owner scope.");
var exceptionFromBootstrap = identity.AdaptPortalRegistration(
    Registration("https://api.fixture.invalid/installation:bootstrap"), "governance:exception");
Need(exceptionFromBootstrap.Scope == "https://api.fixture.invalid/governance:exception" &&
    exceptionFromBootstrap.ScopeMappings?.Count == 1 &&
    exceptionFromBootstrap.ScopeMappings.ContainsKey(exceptionFromBootstrap.Scope),
    "The generated exception owner response must replace bootstrap scope and retain only the exception mapping.");
Need(mappings[owner.Scope] == "installation:bootstrap",
    "The configured provider owner scope must map to the canonical bootstrap authority.");
Need(ApiScopeMappings.ToProviderScope("governance:exception", mappings) == exception.Scope,
    "The Worker-generated exception registration must use Cognito's full provider scope name.");

var unrelatedTargets = new[]
{
    "platform:configuration:activate", "platform:configuration:plan", "platform:configuration:rollback",
    "platform:configuration:stage", "platform:credentials:read", "platform:credentials:validate",
    "platform:credentials:verify-custody", "platform:engineering:activate", "platform:engineering:read",
    "platform:engineering:rollback", "platform:engineering:stage", "platform:execution:manage",
    "platform:execution:read", "platform:finance:allocations:manage", "platform:finance:allocations:read",
    "platform:finance:manage", "platform:finance:read"
};
var largeIssuerMap = new Dictionary<string, string>(mappings, StringComparer.Ordinal);
for (var index = 0; index < unrelatedTargets.Length; index++)
    largeIssuerMap.Add("https://api.fixture.invalid/" + new string('x', 980) + index, unrelatedTargets[index]);
var largeMapRegistration = LoadIdentity(largeIssuerMap).AdaptPortalRegistration(Registration(providerScope));
Need(largeIssuerMap.Count == 24 && largeMapRegistration.ScopeMappings?.Count == 2 &&
    largeMapRegistration.ScopeMappings.Keys.All(key => key is "https://api.fixture.invalid/workspace:read" or
        "https://api.fixture.invalid/workspace:join"),
    "A large issuer map must exclude unrelated provider scopes from the portal response.");

TeamPortalRegistration AtResponseSize(TeamPortalRegistration value, int size, bool ownerResponse = false)
{
    const string discoveryPrefix = "https://cognito.fixture.invalid/";
    var baseValue = value with { Discovery = discoveryPrefix };
    var baseSize = ownerResponse
        ? ConsolePortal.SerializeOwnerRegistrationResponse(baseValue, "urn:assurance:owner").Length
        : ConsolePortal.SerializeRegistrationResponse(baseValue).Length;
    if (size < baseSize) throw new InvalidOperationException("The requested fixture response size is too small.");
    return baseValue with { Discovery = discoveryPrefix + new string('x', size - baseSize) };
}
var sessionAtLimit = ConsolePortal.SerializeRegistrationResponse(
    AtResponseSize(adapted, ConsolePortal.MaximumRegistrationResponseBytes));
Need(sessionAtLimit.Length == ConsolePortal.MaximumRegistrationResponseBytes,
    "Session registration responses at 16,384 UTF-8 bytes must be accepted.");
var sessionBelowLimit = ConsolePortal.SerializeRegistrationResponse(
    AtResponseSize(adapted, ConsolePortal.MaximumRegistrationResponseBytes - 1));
Need(sessionBelowLimit.Length == ConsolePortal.MaximumRegistrationResponseBytes - 1,
    "Session registration responses below 16,384 UTF-8 bytes must be accepted.");
var sessionOverLimitRejected = false;
try
{
    _ = ConsolePortal.SerializeRegistrationResponse(AtResponseSize(adapted,
        ConsolePortal.MaximumRegistrationResponseBytes + 1));
}
catch (InvalidOperationException error) when (error.Message.Contains("exceeds 16384 bytes", StringComparison.Ordinal))
{ sessionOverLimitRejected = true; }
Need(sessionOverLimitRejected, "Session registration responses at 16,385 UTF-8 bytes must be rejected.");
var ownerAtLimit = ConsolePortal.SerializeOwnerRegistrationResponse(
    AtResponseSize(owner, ConsolePortal.MaximumRegistrationResponseBytes, true), "urn:assurance:owner");
Need(ownerAtLimit.Length == ConsolePortal.MaximumRegistrationResponseBytes,
    "Owner registration responses at 16,384 UTF-8 bytes must be accepted.");
var ownerOverLimitRejected = false;
try
{
    _ = ConsolePortal.SerializeOwnerRegistrationResponse(AtResponseSize(owner,
        ConsolePortal.MaximumRegistrationResponseBytes + 1, true), "urn:assurance:owner");
}
catch (InvalidOperationException error) when (error.Message.Contains("exceeds 16384 bytes", StringComparison.Ordinal))
{ ownerOverLimitRejected = true; }
Need(ownerOverLimitRejected, "Owner registration responses at 16,385 UTF-8 bytes must be rejected.");
var missingScopeRejected = false;
try { _ = identity.AdaptPortalRegistration(Registration("https://api.fixture.invalid/workspace:unknown")); }
catch (InvalidOperationException error) when (
    error.Message == "Portal registration requests a provider scope absent from its issuer mapping.")
{ missingScopeRejected = true; }
Need(missingScopeRejected, "A missing portal scope mapping must stop startup with a clear error.");

TeamPortal.Validate(adapted with { RedirectUri = "https://console.fixture.invalid/team/callback" });
Need(true, "The published registration must satisfy the portal's registration contract.");
var wire = ConsolePortal.SerializeRegistrationResponse(adapted);
var roundTrip = JsonSerializer.Deserialize(wire, TeamPortalJson.Default.TeamPortalRegistration);
Need(roundTrip?.ScopeMappings?.Count == 2, "The portal registration response must carry its filtered map.");

var duplicate = $$$"""
    {"Resource":{{{JsonSerializer.Serialize(resource)}}},"MaximumLifetimeSeconds":180,"Transport":"Classical","Signature":"Classical",
     "Issuers":[{"Issuer":{{{JsonSerializer.Serialize(cognito)}}},"Provider":"cognito","Clients":[{{{JsonSerializer.Serialize(client)}}}],
     "Keys":[{{{JsonSerializer.Serialize(pin)}}}],"Scopes":{"https://api.fixture.invalid/workspace:read":"workspace:read",
     "https://api.fixture.invalid/workspace:read":"workspace:join"}}],"Links":[]}
    """;
try
{
    _ = ManagementIdentity.Load(new MemoryStream(Encoding.UTF8.GetBytes(duplicate)));
    throw new InvalidOperationException("Duplicate provider scope keys were accepted.");
}
catch (JsonException error)
{
    Need(!string.IsNullOrWhiteSpace(error.Message), "Duplicate mapping keys must fail with a clear JSON error.");
}

Console.WriteLine($"IDP issuer scope mapping checks: {checks} passed; 0 failed.");
return;

string Sign(string issuer, RSA key, string scope, string? tokenIssuer = null)
{
    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    var header = Encode(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", kid = keyId, typ = "at+jwt" }));
    var claims = Encode(JsonSerializer.SerializeToUtf8Bytes(new
    {
        iss = tokenIssuer ?? issuer, sub = subject, aud = resource, client_id = client,
        token_use = "access", scope, iat = now - 1, exp = now + 120
    }));
    var unsigned = header + "." + claims;
    return unsigned + "." + Encode(key.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256,
        RSASignaturePadding.Pkcs1));
}

static string Encode(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
void Need(bool value, string message)
{
    if (!value) throw new InvalidOperationException(message);
    checks++;
}
sealed class FixtureLinks(string issuer, string subject) : IApiIdentityLinks
{
    private static readonly Guid Principal = Guid.Parse("11111111-1111-4111-8111-111111111111");
    public ApiIdentityLink? FindVerified(string candidateIssuer, string candidateSubject) =>
        candidateIssuer == issuer && candidateSubject == subject ? new(Principal, ApiIdentityKind.User) : null;
}

static class InvalidMappingChecks
{
    public static bool Rejected(Func<IReadOnlyDictionary<string, string>, ManagementIdentity> load,
        IReadOnlyDictionary<string, string> scopes, string expectedMessage)
    {
        try { _ = load(scopes); }
        catch (ArgumentException error)
        {
            if (!error.Message.Contains(expectedMessage, StringComparison.Ordinal))
                throw new InvalidOperationException($"Invalid scope map error did not explain {expectedMessage}.");
            return true;
        }
        return false;
    }
}
