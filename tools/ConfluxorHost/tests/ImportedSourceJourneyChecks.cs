#!/usr/bin/env dotnet
#:property PublishAot=false
#:property AssemblyName=Confluxor.Workflows.Tests
#:project ../../../src/Confluxor.Worker/Confluxor.Worker.csproj

using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Confluxor.Worker.Workflows;
using Confluxor.Worker.WorkSources;

if (!OperatingSystem.IsMacOS()) return 77;
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
return await Run(args);

[UnsupportedOSPlatform("windows")]
static async Task<int> Run(string[] args)
{
    if (args is not [var portText, var anchor, var endpointFile, var gitExecutable] ||
        !int.TryParse(portText, out var port) || port is < 1024 or > 65535 or 60012 ||
        !Path.IsPathFullyQualified(anchor) || !Path.IsPathFullyQualified(endpointFile) ||
        !Path.IsPathFullyQualified(gitExecutable) || Console.ReadLine() is not { Length: >= 24 } password)
        throw new ArgumentException("Provide the disposable PostgreSQL port, TLS anchor, pinned SCM fixture and Git executable.");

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
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new
    {
        version = 1,
        origin = peer.GetProperty("uri").GetString(),
        certificatePath = peer.GetProperty("cert").GetString(),
        certificateSha256 = peer.GetProperty("pin").GetString()
    });
    File.WriteAllBytes(path, bytes);
    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    Environment.SetEnvironmentVariable("CONFLUXOR_MANAGEMENT_WORK_SOURCE_FIXTURE_FILE", path);
    using var selected = new WorkSourceLoopbackFixture(path, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    using var http = WorkSourceConfiguration.CreateFixtureClient(selected);
    var database = PostgreSqlDeploymentIdentity.Orchestrix;
    PostgreSqlConnectionSource Open(PostgreSqlConnectionPurpose purpose) =>
        new(new(purpose, PostgreSqlTlsMode.VerifyFull, database, PostgreSqlMigrationLineage.PortableV1)
        {
            Host = "127.0.0.1",
            Port = port,
            Database = database.Test.Database,
            RootCertificateFile = anchor,
            Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? database.Test.Migrator : database.Test.Runtime
        }, password);
    await using (var migration = Open(PostgreSqlConnectionPurpose.TestMigration))
    {
        var outcome = await new MigrationRunner(MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1))
            .RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true));
        if (outcome.Error != MigrationError.None) throw new InvalidOperationException("Disposable migration failed.");
    }
    await using var runtime = Open(PostgreSqlConnectionPurpose.TestRuntime);
    var store = new PostgreSqlOrchestrationPersistence(runtime);
    var workspace = Guid.NewGuid();
    var admin = Guid.NewGuid();
    var key = new WorkSourceKey(workspace, Guid.NewGuid(), "9281");
    var registration = new WorkSourceRegistration(key, "fixture-source", TimeSpan.FromMinutes(60), [admin]);
    var auth = new AuthenticationHeaderValue("Bearer", File.ReadAllText(peer.GetProperty("workSourceCredential").GetString()!).Trim());
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(70));
    var token = deadline.Token;
    await store.TransactAsync(tx => tx.BootstrapWorkspace(workspace, admin), token);
    var issueSource = new GitHubIssueSource(http, auth, TimeProvider.System, "team", "source", "9281");
    var backlog = new WorkSourceBacklog(store, [new(registration, issueSource)], TimeProvider.System)
        { RequireInvocationAuthority = true };
    await backlog.InitializeAsync(token);
    await store.TransactAsync(tx => tx.SetSourceMapping(key, admin, "42", admin, 0), token);
    var before = await store.ReadWorkSourceCheckpointAsync(key, admin, registration.Binding, token)
        ?? throw new InvalidOperationException("Missing source checkpoint after mapping.");
    var outcomeSync = await backlog.SyncAsync(key, admin, token);
    var checkpoint = await store.ReadWorkSourceCheckpointAsync(key, admin, registration.Binding, token);
    var requests = File.ReadAllLines(peer.GetProperty("requests").GetString()!);
    Check(outcomeSync is { Status: SchedulingStatus.Applied, More: false, Unavailable: false } &&
          checkpoint is { Availability: IssueAvailability.Visible } && checkpoint.Version == before.Version + 1 &&
          requests.SequenceEqual(["GET /repos/team/source", "GET /repos/team/source/issues", "GET /repos/team/source"]),
          "three guarded HTTPS requests import one source page through production PostgreSQL");
    await SealImportedSource(store, workspace, admin, key, registration, peer, endpointFile, gitExecutable, token);
    Console.WriteLine("Imported source journey: 11 passed, 0 failed, 0 skipped.");
    return 0;
}

static void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    Console.WriteLine($"PASS {label}");
}

[UnsupportedOSPlatform("windows")]
static async Task SealImportedSource(PostgreSqlOrchestrationPersistence store, Guid workspace, Guid owner, WorkSourceKey key,
    WorkSourceRegistration registration, JsonElement peer, string endpoint, string gitExecutable, CancellationToken token)
{
    var sourceRow = (await store.ReadAsync(token)).WorkSources.Single(source => source.Registration.Key == key);
    var imported = sourceRow.Tasks.Single();
    var authority = await store.ReadBacklogAuthorityAsync(workspace, imported.Id, owner, token);
    Check(authority?.Owner == owner && authority.Scope.Revision != imported.Issue.Revision,
        "durable issue mapping yields the exact composite Build revision");
    var project = (await store.CreateEngineeringProjectAsync(workspace, owner, Guid.NewGuid(), "Fixture source capture",
        EngineeringProjectVisibility.Personal, () => true, token)).Project!;
    var repository = Guid.NewGuid();
    var root = Path.GetDirectoryName(endpoint)!;
    var policies = Directory.CreateDirectory(Path.Combine(root, "policies")).FullName;
    var artifacts = Directory.CreateDirectory(Path.Combine(root, "artifacts")).FullName;
    string Read(string name) => peer.GetProperty(name).GetString()!;
    var config = JsonSerializer.SerializeToUtf8Bytes(new
    {
        version = 1, repository, repositoryId = peer.GetProperty("repositoryId").GetInt64(), repositoryName = "team/source",
        principal = owner, scmActorId = 42, branch = "main", commit = Read("commit"), files = new[] { "src/range.py" },
        absentPaths = new[] { "tests/independent/range/test_new.py" }, gitExecutable,
        apiCredential = Read("apiCredential"), gitCredential = Read("gitCredential"), credentialExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
        gitPublicKeyPin = Read("gitPublicKeyPin"), fixtureApiOrigin = Read("uri"), fixtureGitOrigin = Read("uri"),
        fixtureCa = Read("cert"), fixtureCaSha256 = Read("pin")
    });
    var pin = Convert.ToHexStringLower(SHA256.HashData(config));
    var policyFile = Path.Combine(policies, pin + ".json");
    await File.WriteAllBytesAsync(policyFile, config, token);
    File.SetUnixFileMode(policyFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    var policy = new EngineeringProfilePolicy(new(Guid.NewGuid(), pin), repository, "remote-git", pin, new string('b', 64), key);
    var profile = (await store.SaveEngineeringCodeProfileAsync(workspace, project.Id, owner, null, Guid.NewGuid(), 0,
        "Fixture Build", policy.Binding, false, () => true, token)).Profile!;
    var request = new EngineeringRunIntentRequest(Guid.NewGuid(), project.Id, profile.Id, profile.Revision, WorkflowMode.Build,
        imported.Id, authority!.Scope.Revision, null);
    var stale = await store.CreateEngineeringRunIntentAsync(workspace, owner,
        request with { ExpectedTaskRevision = imported.Issue.Revision }, _ => policy, () => true, token);
    Check(stale.Intent is null, "raw upstream revision cannot authorize a Build intent");
    var intent = (await store.CreateEngineeringRunIntentAsync(workspace, owner, request, _ => policy, () => true, token)).Intent!;
    Check(intent is { Imported: true } && intent.TaskRevision == authority.Scope.Revision,
        "imported work creates an exact server-owned Build intent");
    EngineeringProfilePolicy? Resolve(Guid id, EngineeringProfileBinding binding) =>
        id == project.Id && binding == policy.Binding ? policy : null;
    async Task<bool> Current(CancellationToken ct) =>
        (await store.ReadEngineeringSourceAcquisitionAsync(workspace, owner, intent.Operation, Resolve, () => true, ct))?.Intent == intent;
    var capture = new LocalDirectorySourceCapture(policies, artifacts);
    var baseline = await capture.CaptureRemoteAsync(intent, true, Current, token);
    Check(baseline is { Valid: true } && await store.SealEngineeringSourceAsync(intent, baseline, Resolve, () => true, token) == baseline,
        "durable intent seals the exact pinned HTTPS Git source");
    var sealedSnapshot = await capture.ReadAsync(baseline!, token);
    Check(sealedSnapshot?.Remote is { } git && git.Commit == Read("commit") && git.Tree == Read("tree") &&
        sealedSnapshot.AbsentPaths is ["tests/independent/range/test_new.py"],
        "source artifact binds the Git commit tree and additive path grant");
    Check(await store.ReadEngineeringIntentPromptAsync(intent, baseline!, token) == imported.Issue.Description,
        "Build reads the exact imported instruction under the sealed revision");
    var before = await store.ReadWorkSourceCheckpointAsync(key, owner, registration.Binding, token);
    Check(await store.TransactAsync(tx => tx.SetSourceMapping(key, owner, "42", null, before!.Version), token) == SchedulingStatus.Applied,
        "disposable assignment revocation commits");
    Check(!await Current(token) && await store.ReadEngineeringIntentPromptAsync(intent, baseline!, token) is null &&
          await store.SealEngineeringSourceAsync(intent, baseline!, Resolve, () => true, token) is null,
        "revocation fences the exact sealed intent and Build instruction");
}
