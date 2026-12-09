using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Orchestrix.Core.Observability;
using Orchestrix.Worker.Management;

const string op = "installation.configuration.plan";
var admin = Guid.NewGuid();
var deployment = Guid.NewGuid();
var root = Directory.CreateTempSubdirectory("stop-plan-");
var file = Path.Combine(root.FullName, "grants.json");
var journal = new Journal();
var count = 0;
var activeRevision = InstallationGrantActivation.First;
void Grant(bool allow = true, bool read = true)
{
    var entries = (allow ? new[] { op } : []).Concat(read ? ["installation.configuration.read"] : [])
        .Select(operation => new { principal = admin, operation });
    var temp = file + ".next";
    File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment, grants = entries }));
    File.Move(temp, file, true);
    var next = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
    activeRevision = InstallationGrantActivation.Activate(file, deployment, activeRevision, next).ToString("D");
}
try
{
    Grant();
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", file);
    var config = ManagementOperationalConfiguration.Read(key => key switch {
        "ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID" => deployment.ToString("D"),
        "ORCHESTRIX_MANAGEMENT_DISABLED_PROVIDERS" => "beta,alpha",
        _ => null });
    var revision = config.PolicyDigest();
    var identity = new ManagementIdentity(new(new Links(admin), new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical,
        CryptoRequirement.Classical), TimeProvider.System), [new FixtureIssuer()], "management");
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(options =>
    {
        options.Listen(System.Net.IPAddress.Loopback, 0);
        options.Limits.MaxRequestBodySize = 0;
    });
    await using var app = builder.Build();
    InstallationManagementApi.Map(app, identity, journal, config, null, _ => Task.FromResult(true),
        _ => CryptoEvidence.VerifiedClassical, null, _ => null);
    var endpoint = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
        .Single(e => e.RoutePattern.RawText == "/api/v1/platform/configuration/plan");
    if (!endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.SequenceEqual(["POST"])) throw new InvalidDataException("Method.");

    async Task<string> Call(string request, int expected, string? bearer = "admin", bool chunked = false)
    {
        var bytes = Encoding.UTF8.GetBytes(request);
        var ctx = new DefaultHttpContext { RequestServices = app.Services };
        ctx.Request.Method = "POST";
        ctx.Request.ContentType = "application/json";
        ctx.Request.ContentLength = bytes.Length;
        if (bearer != null) ctx.Request.Headers.Authorization = "Bearer " + bearer;
        if (chunked) ctx.Request.Headers.TransferEncoding = "chunked";
        using var input = new MemoryStream(bytes);
        ctx.Request.Body = input;
        using var output = new MemoryStream();
        ctx.Response.Body = output;
        await endpoint.RequestDelegate!(ctx);
        if (ctx.Response.StatusCode != expected || expected != 200 && output.Length != 0)
            throw new InvalidDataException($"Expected {expected} with bounded output, got {ctx.Response.StatusCode}.");
        if (config.PolicyDigest() != revision) throw new InvalidDataException("Planning changed running configuration.");
        count++;
        return Encoding.UTF8.GetString(output.ToArray());
    }
    var request = JsonSerializer.Serialize(new {version=1, expectedRevision=revision, proposed = new {
        admissionEnabled=false, dispatchEnabled=true, publicationEnabled=true, disabledProviders=new[] {"alpha", "new"} }});
    var grantsBefore = File.ReadAllBytes(file);
    using var changed = JsonDocument.Parse(await Call(request, 200));
    var reply = changed.RootElement;
    if (!reply.GetProperty("changedFields").EnumerateArray().Select(x => x.GetString()).SequenceEqual(["admissionEnabled","disabledProviders"]) ||
        reply.GetProperty("current").GetProperty("revision").GetString() != revision ||
        reply.GetProperty("proposed").GetProperty("revision").GetString() == revision || !reply.GetProperty("requiresRestart").GetBoolean() ||
        !grantsBefore.SequenceEqual(File.ReadAllBytes(file))) throw new InvalidDataException("Wrong diff or changed grant declaration.");
    if (journal.Decisions.Count != 3 || journal.Decisions.Any(d => d.Actor != admin || d.Deployment != deployment) ||
        journal.Decisions.Select(x => x.Request).Distinct().Count() != 1 ||
        journal.Decisions[^1].Outcome != GovernanceOutcome.Resolved ||
        journal.Decisions[^1].ArtifactDigest != Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(changed.RootElement.GetRawText()))))
        throw new InvalidDataException("Plan bytes lack correlated actor, delivery and outcome evidence.");
    await app.StartAsync();
    try
    {
        var addresses = app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>().Features
            .Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!.Addresses;
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy=false, AllowAutoRedirect=false })
        { BaseAddress = new Uri(addresses.Single()), Timeout = TimeSpan.FromSeconds(5) };
        client.DefaultRequestHeaders.Authorization = new("Bearer", "admin");
        using var actual = await client.PostAsync("/api/v1/platform/configuration/plan", new StringContent(request, Encoding.UTF8, "application/json"));
        if (actual.StatusCode != System.Net.HttpStatusCode.OK ||
            await actual.Content.ReadAsStringAsync() != changed.RootElement.GetRawText())
            throw new InvalidDataException($"Stock Kestrel request-body contract returned {actual.StatusCode}.");
        using var oversized = await client.PostAsync("/api/v1/platform/configuration/plan", new StringContent(new string(' ',16385), Encoding.UTF8, "application/json"));
        if (oversized.StatusCode != System.Net.HttpStatusCode.BadRequest || (await oversized.Content.ReadAsByteArrayAsync()).Length != 0)
            throw new InvalidDataException("Oversized request reached the configuration planner.");
        count += 2;
    }
    finally { await app.StopAsync(); }
    var noOp = request.Replace("false", "true").Replace("\"new\"", "\"beta\"");
    using var none = JsonDocument.Parse(await Call(noOp, 200));
    if (none.RootElement.GetProperty("requiresRestart").GetBoolean() ||
        none.RootElement.GetProperty("changedFields").GetArrayLength() != 0) throw new InvalidDataException("Order-only change.");
    await Call(request.Replace(revision, new string('0',64)), 409);
    if (journal.Decisions[^1].Outcome != GovernanceOutcome.Conflict) throw new InvalidDataException("Unrecorded conflict.");
    foreach (var invalid in new[] { "{", "{}", request.Replace("\"version\":1", "\"version\":2"),
        request.Replace("\"version\":1", "\"version\":1,\"version\":1"),
        request.Replace("\"admissionEnabled\":false,", ""), request.Replace("false", "null"),
        request.Replace("\"new\"", "\"alpha\""), request.Replace("\"new\"", "\"a,b\""),
        request.Replace("\"new\"", "\" a\""), request.Replace("\"new\"", "null"),
        request.Replace("\"version\":1", "\"credential\":\"synthetic\",\"version\":1"), new string(' ',16385)})
        await Call(invalid, 400);
    await Call(request, 400, chunked:true);
    await Call(request, 401, null);
    await Call(request, 401, "read-only");
    await Call(request, 403, "plan-only");
    Grant(read:false);
    await Call(request, 403);
    Grant(false);
    await Call(request, 403);
    Grant();
    journal.Withdraw = () => Grant(false);
    await Call(request, 403);
    Grant();
    journal.Offline = true;
    await Call(request, 503);
    journal.Offline = false;
    File.WriteAllText(file, JsonSerializer.Serialize(new { version=1, deployment,
        grants=new[] {new { principal=admin, operation="installation.unregistered" }} }));
    await Call(request, 503);
    Console.WriteLine($"Stop policy plan checks: {count} passed, 0 failed, 0 skipped.");
}
finally
{
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", null);
    root.Delete(true);
}

sealed class Links(Guid principal) : IApiIdentityLinks
{
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == "fixture" && subject == "owner"
        ? new(principal, ApiIdentityKind.User) : null;
}
sealed class FixtureIssuer : IApiIssuerAdapter
{
    public string Issuer => "fixture";
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return new(Issuer,"owner","management",bearer switch { "admin" => ["platform:configuration:plan", "platform:configuration:read"],
                "plan-only" => ["platform:configuration:plan"], _ => ["platform:configuration:read"] },
            now,now,now.AddMinutes(1), CryptoEvidence.VerifiedClassical);
    }
}
sealed class Journal : IGovernanceDecisionJournal
{
    public List<GovernanceAttribution> Decisions { get; } = [];
    public Action? Withdraw { get; set; }
    public bool Offline { get; set; }
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution d, SecurityDecision decision, CancellationToken token)
    {
        if (Offline) throw new IOException("Synthetic outage.");
        Decisions.Add(d);
        if (d.Outcome == GovernanceOutcome.Unconfirmed && Withdraw is { } action) { Withdraw = null; action(); }
        return Task.CompletedTask;
    }
}
