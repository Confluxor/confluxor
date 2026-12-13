using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Confluxor.Worker.WorkSources;

if (!OperatingSystem.IsMacOS()) return 77;
return await Run(args);

[UnsupportedOSPlatform("windows")]
static async Task<int> Run(string[] args)
{
    if (args is not [var portText, var anchor] || !int.TryParse(portText, out var port) ||
        Environment.GetEnvironmentVariable("V09_SYNC_ENDPOINT") is not { } endpointFile)
        throw new ArgumentException("Provide a disposable PostgreSQL endpoint, TLS anchor, and pinned SCM fixture.");
    var password = Console.ReadLine() ?? throw new ArgumentException("Provide the disposable database password.");
    string? Selection(string name) => name switch
    {
        "CONFLUXOR_MANAGEMENT_WORK_SOURCE_TLS_BACKEND" => "platform",
        "CONFLUXOR_MANAGEMENT_WORK_SOURCES" => "configured",
        _ => null,
    };
    string? Strict(string name) => name == "CONFLUXOR_WORK_SOURCE_HTTPS_POLICY" ? "hybrid-required" : Selection(name);
    string? Absent(string name) => name == "CONFLUXOR_MANAGEMENT_WORK_SOURCES" ? null : Selection(name);
    Check(AppContext.TryGetSwitch("System.Net.Security.UseNetworkFramework", out var enabled) && enabled &&
          !WorkSourceConfiguration.SelectMacTlsBackend(Strict) && !WorkSourceConfiguration.SelectMacTlsBackend(Absent) &&
          AppContext.TryGetSwitch("System.Net.Security.UseNetworkFramework", out enabled) && enabled,
          "incompatible or absent work-source configuration leaves the default intact");
    Check(WorkSourceConfiguration.SelectMacTlsBackend(Selection) &&
          AppContext.TryGetSwitch("System.Net.Security.UseNetworkFramework", out enabled) && !enabled,
          "compatible Worker selection runs before PostgreSQL and SCM TLS initialize");
    using var descriptor = JsonDocument.Parse(File.ReadAllBytes(endpointFile));
    var peer = descriptor.RootElement;
    var path = Path.Combine(Path.GetDirectoryName(endpointFile)!, "selection.json");
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new {
        version=1,origin=peer.GetProperty("uri").GetString(),certificatePath=peer.GetProperty("cert").GetString(),
        certificateSha256=peer.GetProperty("pin").GetString() });
    File.WriteAllBytes(path,bytes);
    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    Environment.SetEnvironmentVariable("CONFLUXOR_MANAGEMENT_WORK_SOURCE_FIXTURE_FILE",path);
    using var selected = new WorkSourceLoopbackFixture(path,Convert.ToHexStringLower(SHA256.HashData(bytes)));
    using var http = WorkSourceConfiguration.CreateFixtureClient(selected);
    var database = PostgreSqlDeploymentIdentity.Orchestrix;
    PostgreSqlConnectionSource Open(PostgreSqlConnectionPurpose purpose) =>
        new(new(purpose,PostgreSqlTlsMode.VerifyFull,database,PostgreSqlMigrationLineage.PortableV1) {
            Host="127.0.0.1",Port=port,Database=database.Test.Database,RootCertificateFile=anchor,
            Username=purpose==PostgreSqlConnectionPurpose.TestMigration?database.Test.Migrator:database.Test.Runtime},password);
    await using(var migration=Open(PostgreSqlConnectionPurpose.TestMigration))
    {
        var outcome=await new MigrationRunner(MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1))
            .RunAsync(migration,new(MigrationAction.Apply,AllowMigration:true));
        if(outcome.Error!=MigrationError.None)return 2;
    }
    await using var runtime=Open(PostgreSqlConnectionPurpose.TestRuntime);
    var store=new PostgreSqlOrchestrationPersistence(runtime);
    var workspace=Guid.NewGuid();
    var admin=Guid.NewGuid();
    var key=new WorkSourceKey(workspace,Guid.NewGuid(),"9281");
    var registration=new WorkSourceRegistration(key,"v09-repro",TimeSpan.FromMinutes(60),[admin]);
    var auth=new AuthenticationHeaderValue("Bearer",File.ReadAllText(peer.GetProperty("workSourceCredential").GetString()!).Trim());
    using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(35));
    var token=deadline.Token;
    await store.TransactAsync(tx=>tx.BootstrapWorkspace(workspace,admin),token);
    var backlog=new WorkSourceBacklog(store,[new(registration,new GitHubIssueSource(http,auth,TimeProvider.System,"team","source","9281"))],
        TimeProvider.System){RequireInvocationAuthority=true};
    await backlog.InitializeAsync(token);
    await store.TransactAsync(tx=>tx.SetSourceMapping(key,admin,"42",admin,0),token);
    var before = await store.ReadWorkSourceCheckpointAsync(key, admin, registration.Binding, token)
        ?? throw new InvalidOperationException("Missing source checkpoint after mapping.");
    var outcomeSync = await backlog.SyncAsync(key, admin, token);
    var checkpoint = await store.ReadWorkSourceCheckpointAsync(key, admin, registration.Binding, token);
    var requests = File.ReadAllLines(peer.GetProperty("requests").GetString()!);
    Check(outcomeSync is { Status: SchedulingStatus.Applied, More: false, Unavailable: false } &&
          checkpoint is { Availability: IssueAvailability.Visible } && checkpoint.Version == before.Version + 1 &&
          requests.SequenceEqual(["GET /repos/team/source", "GET /repos/team/source/issues", "GET /repos/team/source"]),
          "three guarded HTTPS requests import one source page through production PostgreSQL");
    Console.WriteLine("Managed work-source transport: 3 passed, 0 failed, 0 skipped.");
    return 0;
}

static void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    Console.WriteLine($"PASS {label}");
}
