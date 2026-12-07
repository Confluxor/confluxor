using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Orchestrix.Core.Observability;
using Orchestrix.Worker.Management;

const string issuer = "https://issuer.invalid", resource = "exception-policy", acr = "fixture-user-presence";
using var key = RSA.Create(2048);
var owner = Guid.NewGuid();
var folder = Directory.CreateTempSubdirectory("ox-owner-proof-");
try
{
    var revoked = Path.Combine(folder.FullName, "withdrawn.json");
    void Revoke(Guid[] principals) => File.WriteAllText(revoked, JsonSerializer.Serialize(new
        { Version = 1, Issuers = Array.Empty<string>(), Keys = Array.Empty<object>(), Principals = principals }));
    Revoke([]);
    var config = JsonSerializer.SerializeToUtf8Bytes(new {
        Resource = "ordinary", MaximumLifetimeSeconds = 300, Transport = "Classical", Signature = "Classical",
        RevocationFile = revoked,
        Owner = new { Principal = owner, Issuer = issuer, Client = "owner-client", Resource = resource,
            AuthenticationContext = acr, MaximumAgeSeconds = 60 },
        Issuers = new[] { new { Issuer = issuer, Provider = "auth0", Clients = new[] { "owner-client", "ordinary-client" },
            Keys = new[] { new { Id = "fixture", PublicKeyPem = key.ExportSubjectPublicKeyInfoPem() } } } },
        Links = new[] { new { Issuer = issuer, Subject = "owner", PrincipalId = owner, Kind = "User" },
            new { Issuer = issuer, Subject = "admin", PrincipalId = Guid.NewGuid(), Kind = "User" },
            new { Issuer = issuer, Subject = "agent", PrincipalId = Guid.NewGuid(), Kind = "Service" } }
    });
    var identity = ManagementIdentity.Load(new MemoryStream(config));
    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    string Token(string subject = "owner", string client = "owner-client", string audience = resource,
        string context = acr, long? authenticationTime = null, string scope = "governance:exception")
    {
        var header = Encode(JsonSerializer.SerializeToUtf8Bytes(new { typ = "at+jwt", alg = "RS256", kid = "fixture" }));
        var payload = Encode(JsonSerializer.SerializeToUtf8Bytes(new { iss = issuer, sub = subject, client_id = client,
            aud = audience, scope, acr = context, auth_time = authenticationTime, iat = now, nbf = now, exp = now + 90 }));
        var data = System.Text.Encoding.ASCII.GetBytes(header + "." + payload);
        return "Bearer " + header + "." + payload + "." + Encode(key.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }
    static string Encode(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+','-').Replace('/','_');
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel();
    await using var app = builder.Build();
    var audit = new Audit();
    GuardrailExceptionApi.Map(app, identity, audit, _ => CryptoEvidence.VerifiedClassical);
    var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).ToArray();
    async Task<int> Request(string method, string rule, string token)
    {
        var handler = routes.Single(e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Contains(method));
        var ctx = new DefaultHttpContext { RequestServices = app.Services };
        ctx.Request.RouteValues["rule"] = rule;
        ctx.Request.Headers.Authorization = token;
        ctx.Response.Body = new MemoryStream();
        await handler.RequestDelegate!(ctx);
        return ctx.Response.StatusCode;
    }
    var good = Token(authenticationTime: now);
    foreach (var invalid in new[] { Token(), Token(authenticationTime: now - 61), Token(authenticationTime: now + 3),
        Token("agent", authenticationTime: now), Token("admin", authenticationTime: now),
        Token(client: "ordinary-client", authenticationTime: now), Token(audience: "ordinary", authenticationTime: now),
        Token(context: "password", authenticationTime: now), Token(scope: "workspace:admin", authenticationTime: now) })
        Check(await Request("POST", "tenant-isolation", invalid) == 401);
    foreach (var rule in new[] { "tenant-isolation", "credential-isolation", "audit-integrity", "privileged-exception-integrity" })
    {
        Check(await Request("GET", rule, good) == 200);
        Check(await Request("POST", rule, good) == 422);
    }
    Check(await Request("POST", "*", good) == 404);
    var replay = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Request("POST", "audit-integrity", good)));
    Check(replay.All(status => status == 422) && audit.Count == 9);
    audit.Unavailable = true;
    try
    {
        await Request("POST", "credential-isolation", good);
        throw new InvalidOperationException("Missing mandatory audit did not fail closed.");
    }
    catch (IOException) { }
    audit.Unavailable = false;
    Revoke([owner]);
    Check(await Request("GET", "audit-integrity", good) == 401);
    Console.WriteLine("PASS signed owner authentication, audience and privilege separation");
    Console.WriteLine("PASS foundational-rule denials and unknown-rule denial");
    Console.WriteLine("PASS current revocation and durable denial handoff");
}
finally { folder.Delete(true); }
await AdmissionJournal.VerifyAsync();
static void Check(bool condition) { if (!condition) throw new InvalidOperationException("Guardrail authority check failed."); }
sealed class Audit : IOperationalSecurityStore
{
    private int count;
    public int Count => Volatile.Read(ref count);
    public bool Unavailable { get; set; }
    public Task RecordSystemDecisionAsync(SecurityDecision decision, CancellationToken token)
    {
        if (decision != SecurityDecision.AuthorityDenied) throw new InvalidOperationException("Invalid classification.");
        if (Unavailable) throw new IOException("Synthetic mandatory journal unavailable.");
        Interlocked.Increment(ref count);
        return Task.CompletedTask;
    }
}
