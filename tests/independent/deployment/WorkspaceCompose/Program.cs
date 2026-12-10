using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

if (args is ["migrate"])
{
    var password = Console.ReadLine() ?? throw new InvalidOperationException("Missing disposable migration credential.");
    var identity = PostgreSqlDeploymentIdentity.Orchestrix;
    await using var migration = new PostgreSqlConnectionSource(new(PostgreSqlConnectionPurpose.ProductionMigration,
        PostgreSqlTlsMode.VerifyFull, identity, PostgreSqlMigrationLineage.PortableV1)
    {
        Host = "postgres.workspace.internal", Database = identity.Production.Database,
        Username = identity.Production.Migrator, RootCertificateFile = "/fixture/postgres.pem",
        TransportPolicy = PostgreSqlTransportPolicy.Tls13
    }, password);
    var result = await new MigrationRunner(MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1))
        .RunAsync(migration, // A production-shaped role is required to exercise the shipped Compose overlay.
        new(MigrationAction.Apply, AllowMigration: true, AllowProduction: true));
    if (result.Error != MigrationError.None || !result.Committed.Select(row => row.Id).SequenceEqual(Enumerable.Range(1001, 35).Select(id => (long)id)))
        throw new InvalidOperationException($"Disposable workspace migration failed ({result.Error}, stage {result.FailedMigrationId}).");
    Console.WriteLine("Workspace PostgreSQL migration passed.");
    return 0;
}

if (args is not [var mode, var workspace] || !Guid.TryParse(workspace, out _)) return 2;
using var root = X509CertificateLoader.LoadCertificateFromFile("/fixture/ingress.pem");
using var handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false };
handler.ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
{
    if (certificate is null || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None)
        return false;
    using var chain = new X509Chain();
    chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
    chain.ChainPolicy.CustomTrustStore.Add(root);
    chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
    return chain.Build(certificate);
};
using var client = new HttpClient(handler)
{
    BaseAddress = new Uri("https://management.workspace.internal:9443"),
    Timeout = TimeSpan.FromSeconds(8)
};
if (mode == "outage")
{
    await Check("/health/live", HttpStatusCode.OK);
    await Check("/health/ready", HttpStatusCode.ServiceUnavailable);
}
else if (mode == "bad-backend")
{
    await Check("/health/live", HttpStatusCode.BadGateway);
}
else if (mode == "ready")
{
    await Check("/health/ready", HttpStatusCode.OK);
    var endpoint = $"/api/v1/workspaces/{workspace}/membership";
    await Check(endpoint, HttpStatusCode.Unauthorized);
    await Check(endpoint, HttpStatusCode.OK, Console.ReadLine());
    await Check(endpoint, HttpStatusCode.NotFound, Console.ReadLine(), allowUnauthorized: true);
}
else return 2;
Console.WriteLine($"Workspace HTTPS {mode} passed.");
return 0;

async Task Check(string path, HttpStatusCode expected, string? jwt = null, bool allowUnauthorized = false)
{
    using var request = new HttpRequestMessage(HttpMethod.Get, path);
    request.Headers.TryAddWithoutValidation("X-Remote-User", "owner");
    request.Headers.TryAddWithoutValidation("X-Forwarded-Client-Cert", "spoofed");
    if (jwt is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
    using var response = await client.SendAsync(request);
    if (response.StatusCode != expected && !(allowUnauthorized && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
        throw new InvalidOperationException($"Unexpected HTTPS status for {mode}: {(int)response.StatusCode}.");
}
