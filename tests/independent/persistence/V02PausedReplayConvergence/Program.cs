using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Cli;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Confluxor.Worker.Management;
using Confluxor.Worker.Workflows;
using Npgsql;

if (args is not [var portText, var ca] || !int.TryParse(portText, out var port) ||
    port is not (> 0 and <= 65535) || !Path.IsPathFullyQualified(ca) || !File.Exists(ca))
    throw new ArgumentException("Supply the disposable PostgreSQL port and absolute fixture CA path.");
var password = Console.ReadLine() ?? throw new InvalidOperationException("Missing disposable fixture credential.");
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var token = deadline.Token;
var deployment = PostgreSqlDeploymentIdentity.Orchestrix;
await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration, "v02-core2-migrate"))
{
    var catalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1);
    var applied = await new MigrationRunner(catalog).RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true), token);
    Need(applied.Error == MigrationError.None && applied.Committed.Select(row => (row.Id, row.Checksum))
        .SequenceEqual(catalog.Migrations.Select(row => (row.Id, row.Checksum))), "Apply exact portable migrations.");
}

await using var observer = Connect(PostgreSqlConnectionPurpose.TestRuntime, "v02-core2-observe");
var store = new PostgreSqlOrchestrationPersistence(observer);
var scheduler = new DurableScheduling(store);
var workspace = Guid.NewGuid();
var owner = Guid.NewGuid();
var outsider = Guid.NewGuid();
var run = Guid.NewGuid();
var key = new WorkSourceKey(workspace, Guid.NewGuid(), "disposable-pause");
var now = DateTimeOffset.UtcNow;
now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
Need(await store.BootstrapDeclaredWorkspaceAsync(workspace, owner, token) == SchedulingStatus.Applied,
    "Declare the exact fixture workspace.");
var task = await store.TransactAsync(tx =>
{
    Need(tx.ChangeMemberCredit(workspace, owner, owner,
        new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 0, "Zero-dollar synthetic analysis")) == SchedulingStatus.Applied,
        "Enrol limited zero-dollar fixture policy.");
    foreach (var kind in new[] { ResourceKind.ConcurrentExecutions, ResourceKind.OutputTokens })
    foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
        Need(tx.Configure(new(Guid.NewGuid(), scope, scope == CapacityScope.Provider ? StockEngineeringCatalog.RehearsalProvider : null,
            new(kind), kind == ResourceKind.OutputTokens ? 100000 : 2)).Status == SchedulingStatus.Applied,
            "Configure bounded deterministic fixture resources.");
    tx.ConfigureWorkSources([new(key, "disposable-source", TimeSpan.FromHours(1), [owner])]);
    Need(tx.ApplyWorkSourcePage(key, owner, 0, new([new("1", "FIX-1", "https://fixture.invalid/1",
        now, now, "synthetic-r1", "Regression coverage", "Inspect existing bounds", "open", ["owner"])]), now, null)
        == SchedulingStatus.Applied &&
        tx.SetSourceMapping(key, owner, "owner", owner, tx.ReadWorkSource(key, owner)!.Version) == SchedulingStatus.Applied,
        "Persist an imported task with authoritative requester mapping.");
    return tx.ReadBacklog(workspace, owner, Guid.Empty, 10)!.Value.Single().Id;
}, token);

const string issuer = "https://issuer.invalid/";
const string resource = "https://management.invalid";
const string clientId = "cli-fixture";
const string operatorId = "operator-fixture";
using var signer = RSA.Create(2048);
var identityBytes = JsonSerializer.SerializeToUtf8Bytes(new
{
    Resource = resource, MaximumLifetimeSeconds = 300, Transport = "Classical", Signature = "Classical",
    Issuers = new[] { new { Issuer = issuer, Provider = "auth0", Clients = new[] { clientId, operatorId },
        Keys = new[] { new { Id = "fixture", PublicKeyPem = signer.ExportSubjectPublicKeyInfoPem() } } } },
    Links = new[] { new { Issuer = issuer, Subject = "owner", PrincipalId = owner, Kind = "User" },
        new { Issuer = issuer, Subject = "outsider", PrincipalId = outsider, Kind = "User" } },
});
var git = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(Path.IsPathFullyQualified)
    .Select(folder => Path.Combine(folder, "git")).FirstOrDefault(File.Exists)
    ?? throw new InvalidOperationException("The fixture requires local Git.");
var scratch = Directory.CreateTempSubdirectory("confluxor-v02-core2-").FullName;
if (OperatingSystem.IsMacOS() && (scratch.StartsWith("/var/", StringComparison.Ordinal) ||
    scratch.StartsWith("/tmp/", StringComparison.Ordinal))) scratch = "/private" + scratch;
try
{
    var checkout = Path.Combine(scratch, "working");
    var bare = Path.Combine(scratch, "sealed.git");
    var artifacts = Path.Combine(scratch, "artifacts");
    Directory.CreateDirectory(artifacts);
    if (!OperatingSystem.IsWindows())
        File.SetUnixFileMode(artifacts, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    var configuration = Path.Combine(scratch, "catalog.json");
    await Git("init", "-q", "--template=", checkout);
    File.WriteAllText(Path.Combine(checkout, "source.txt"), "Observe this local source as reference data only.\n");
    await Git("-C", checkout, "add", "source.txt");
    await Git("-C", checkout, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "commit", "-qm", "fixture");
    var commit = await Git("-C", checkout, "rev-parse", "HEAD");
    await Git("clone", "-q", "--bare", "--template=", checkout, bare);
    File.WriteAllText(configuration, JsonSerializer.Serialize(new
    {
        version = 1, profile = StockEngineeringCatalog.RehearsalProvider, workspace, connection = key.Connection,
        container = key.Container, repository = "paused-fixture", bareRepository = bare, gitExecutable = git,
        baseRevision = commit, readPaths = new[] { "source.txt" }, writablePaths = Array.Empty<string>(),
        checks = Array.Empty<string>(), outputDirectory = artifacts,
    }));

    var root = $"/api/v1/workspaces/{workspace:D}";
    var route = root + $"/backlog/{task:D}/runs/{run:D}";
    var questionPath = $"/api/v1/runs/{run:D}/clarification/answer";
    var ownerCli = Bearer("owner", clientId);
    var ownerOperator = Bearer("owner", operatorId);
    var foreign = Bearer("outsider", operatorId);
    await HostAsync("v02-core2-first", async origin =>
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
        using var cliTransport = new HttpClient(new FixtureLoopback(origin));
        using var output = new StringWriter();
        var cli = await ClientAsync(cliTransport, output);
        var results = await Task.WhenAll(CliSubmit(cli, output), RequestAsync(client, origin, HttpMethod.Post,
            route + "?mode=Analyze", ownerOperator));
        Need(results.All(row => row.Code == 202), "Two independently authenticated clients must converge on one run.");
        var pause = await ReadPauseAsync();
        var attempted = await RequestAsync(client, origin, HttpMethod.Post, route + "/continue", ownerOperator);
        Need(attempted.Code == 422 && attempted.Body is { } premature &&
            premature.GetProperty("reason").GetString() == "NotEligible" &&
            premature.GetProperty("output").ValueKind == JsonValueKind.Null,
            $"Premature continuation must be ineligible without output. Actual HTTP {attempted.Code}.");
        Need((await ReadPauseAsync()).Id == pause.Id, "A premature wake must not create another question.");
    });
    var beforeRestart = await ReadPauseAsync();
    Console.WriteLine("PASS Concurrent authentic CLI and operator submissions persist one question and no lease or effects");

    await HostAsync("v02-core2-reopened", async origin =>
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
        using var cliTransport = new HttpClient(new FixtureLoopback(origin));
        using var output = new StringWriter();
        var cli = await ClientAsync(cliTransport, output);
        var replay = await Task.WhenAll(CliSubmit(cli, output), RequestAsync(client, origin, HttpMethod.Post,
            route + "?mode=Analyze", ownerOperator));
        Need(replay.All(row => row.Code == 202) && (await ReadPauseAsync()).Id == beforeRestart.Id,
            "Exact post-restart client replay must preserve the same question and checkpoint.");
        var scope = beforeRestart.Inputs.Authority.Scope;
        var version = beforeRestart.Version;
        object Answer(StepInputScope target) => new { version, scope = target,
            values = new Dictionary<string, string> { ["acceptance"] = "regression" } };
        var unauthorized = await RequestAsync(client, origin, HttpMethod.Post, questionPath, foreign, Answer(scope));
        var stale = await RequestAsync(client, origin, HttpMethod.Post, questionPath, ownerOperator,
            Answer(scope with { Revision = "stale-fixture-revision" }));
        Need(unauthorized.Code == 404 && stale.Code is 404 or 409 && (await ReadPauseAsync()).Id == beforeRestart.Id,
            "Wrong principal and wrong source revision cannot release the question after restart.");
        Console.WriteLine("PASS Recreated host accepts exact replay but rejects foreign and stale prerequisite answers");
        var responses = await Task.WhenAll(RequestAsync(client, origin, HttpMethod.Post, questionPath, ownerOperator, Answer(scope)),
            RequestAsync(client, origin, HttpMethod.Post, questionPath, ownerCli, Answer(scope)));
        Need(responses.Count(row => row.Code == 204) == 1 && responses.All(row => row.Code is 204 or 404 or 409),
            "Two duplicate authorized answers must resolve the saved checkpoint once.");
        var concurrent = await Task.WhenAll(RequestAsync(client, origin, HttpMethod.Post, route + "/continue", ownerCli),
            RequestAsync(client, origin, HttpMethod.Post, route + "/continue", ownerOperator));
        Need(concurrent.Count(row => row.Code == 200) == 1 && concurrent.Where(row => row.Code != 200).All(row =>
            row.Code == 404 || row.Code == 422 && row.Body is { } denied &&
            denied.GetProperty("reason").GetString() == "NotEligible" && denied.GetProperty("output").ValueKind == JsonValueKind.Null),
            $"One continuation must produce actual deterministic analysis. HTTP statuses {string.Join(',', concurrent.Select(row => row.Code))}.");
        Need(concurrent.Single(row => row.Code == 200).Body is { } accepted &&
            accepted.GetProperty("output").GetProperty("findings").GetArrayLength() > 0,
            "The single authorized continuation must return the actual structured output.");
    });

    var final = await store.ReadAsync(token);
    var job = final.Jobs.Single();
    Need(job is { State: ScheduledState.Completed, Claims: 1, TerminalConfirmed: true, DispatchId: not null,
            Work.Funding: Confluxor.Core.ExecutionFunding.Local } &&
        final.Clarifications.Count(row => row.JobId == run && row.Kind == ClarificationEventKind.Opened) == 1 &&
        final.Clarifications.Count(row => row.JobId == run && row.Kind == ClarificationEventKind.Answered) == 1 &&
        final.Clarifications.Count(row => row.JobId == run && row.Kind == ClarificationEventKind.Dispatched) == 1 &&
        final.Settlements is [var settlement] && settlement.Evidence.JobId == run &&
        settlement.Evidence.TerminalConfirmed && settlement.Evidence.Observations.Any(row =>
            row.Resource.Kind == ResourceKind.OutputTokens && row.Amount > 0) &&
        settlement.Evidence.Observations.All(row =>
            row.Resource.Kind is not (ResourceKind.MonetarySpend or ResourceKind.PrepaidDebit or ResourceKind.MemberAllowanceUsd) ||
            row.Amount == 0) &&
        final.Reservations.All(row => row.JobId == run && row.Held == 0),
        "Exactly one governed claim, answer, dispatch and positive deterministic token settlement must be durable.");
    await using var queryConnection = await observer.OpenConnectionAsync(token);
    using var query = new NpgsqlCommand("""
        SELECT (SELECT count(*) FROM orchestration.executions) = 1 AND
               EXISTS(SELECT FROM observability.execution_completions WHERE execution_id=$1)
        """, queryConnection);
    query.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = job.DispatchId!.Value });
    Need(await query.ExecuteScalarAsync(token) is true, "Corroborate exactly one actual provider execution and completion.");
    Console.WriteLine("PASS Correct scoped answer resumes once and persists one execution, completion and settlement");
    Console.WriteLine("PASS V02 paused trigger convergence (3 checks)");

    async Task HostAsync(string application, Func<Uri, Task> check)
    {
        await using var database = Connect(PostgreSqlConnectionPurpose.TestRuntime, application);
        var persistence = new PostgreSqlOrchestrationPersistence(database);
        var catalog = StockEngineeringCatalog.Load(configuration, persistence, TimeProvider.System);
        await using var providers = new Confluxor.Core.ProviderRegistry();
        catalog.Register(providers);
        var output = new FileEngineeringCandidateStore(artifacts);
        var service = new EngineeringWorkflowService(persistence, persistence, providers, catalog, catalog,
            TimeProvider.System, outputs: output);
        var identity = ManagementIdentity.Load(new MemoryStream(identityBytes));
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        // Only the fixture supplies verified ingress evidence to these routes. Production identity,
        // scope checks and physical database TLS remain in use.
        WorkspaceApi.Map(app, persistence, identity, _ => CryptoEvidence.VerifiedClassical);
        EngineeringWorkflowApi.Map(app, service, identity, _ => CryptoEvidence.VerifiedClassical);
        new ClarificationApi(persistence, requireMembership: true, requireDurableAuthority: true)
            .Map(app, _ => CryptoEvidence.VerifiedClassical, identity);
        await app.StartAsync(token);
        try { await check(new Uri(app.Urls.Single())); }
        finally { await app.StopAsync(token); }
    }

    async Task<EngineerClient> ClientAsync(HttpClient transport, StringWriter output)
    {
        var client = new EngineerClient(transport, new Uri("https://fixture.invalid/"), output);
        client.SignIn(ownerCli);
        Need(await client.SelectWorkspaceAsync(workspace, token), "The stock CLI must select its authorized workspace.");
        return client;
    }

    async Task<Reply> CliSubmit(EngineerClient cli, StringWriter output)
    {
        var exit = await cli.ExecuteAsync(["run", "start", task.ToString("D"), run.ToString("D"), "Analyze"],
            machine: true, json: true, cancellationToken: token);
        using var result = JsonDocument.Parse(output.ToString());
        var root = result.RootElement;
        Need(exit is 0 or 3, "The stock CLI must recognize its admitted or waiting result.");
        return new(root.GetProperty("httpStatus").GetInt32(), root.GetProperty("data").Clone());
    }
}
finally { Directory.Delete(scratch, recursive: true); }
return 0;

async Task<ClarificationEvent> ReadPauseAsync()
{
    var paused = await store.ReadAsync(token);
    Need(paused.Jobs is [{ State: ScheduledState.AwaitingClarification, Lease: null, Claims: 0, DispatchId: null, EligibleAt: null }] &&
        paused.Reservations.IsEmpty && paused.Settlements.IsEmpty &&
        (await scheduler.EligibleAsync(token: token)).IsEmpty,
        "Awaiting clarification must have no lease, eligibility, claim, reservation, dispatch or settlement.");
    await using var queryConnection = await observer.OpenConnectionAsync(token);
    using var query = new NpgsqlCommand("SELECT NOT EXISTS(SELECT FROM orchestration.executions)", queryConnection);
    Need(await query.ExecuteScalarAsync(token) is true, "A paused run must not have invoked the provider.");
    return paused.Clarifications.Single(row => row.JobId == run && row.Kind == ClarificationEventKind.Opened);
}

async Task<Reply> RequestAsync(HttpClient client, Uri origin, HttpMethod method, string route, string bearer, object? body = null)
{
    using var request = new HttpRequestMessage(method, new Uri(origin, route));
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
    if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
    using var response = await client.SendAsync(request, token);
    var bytes = await response.Content.ReadAsByteArrayAsync(token);
    if (bytes.Length == 0) return new((int)response.StatusCode, null);
    using var json = JsonDocument.Parse(bytes);
    return new((int)response.StatusCode, json.RootElement.Clone());
}

string Bearer(string subject, string client)
{
    var at = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    var first = Encode(JsonSerializer.SerializeToUtf8Bytes(new { typ = "at+jwt", alg = "RS256", kid = "fixture" }));
    var claims = Encode(JsonSerializer.SerializeToUtf8Bytes(new { iss = issuer, sub = subject, client_id = client,
        aud = resource, scope = "workspace:read workflow:run question:read question:answer", iat = at - 1, exp = at + 240 }));
    var signed = first + "." + claims;
    return signed + "." + Encode(signer.SignData(Encoding.ASCII.GetBytes(signed), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
}

async Task<string> Git(params string[] flags)
{
    var info = new ProcessStartInfo(git) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    info.Environment.Clear();
    info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
    info.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
    info.Environment["GIT_ALLOW_PROTOCOL"] = "file";
    foreach (var flag in flags) info.ArgumentList.Add(flag);
    using var process = Process.Start(info) ?? throw new InvalidOperationException("Fixture Git did not start.");
    var output = process.StandardOutput.ReadToEndAsync(token);
    var error = process.StandardError.ReadToEndAsync(token);
    await process.WaitForExitAsync(token);
    var diagnostic = await error;
    Need(process.ExitCode == 0, $"Fixture Git failed (exit {process.ExitCode}): {diagnostic}");
    return (await output).TrimEnd();
}

PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose, string application) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, deployment, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, RootCertificateFile = ca, Database = deployment.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? deployment.Test.Migrator : deployment.Test.Runtime,
    RequireDecisionRetention = purpose == PostgreSqlConnectionPurpose.TestRuntime, ApplicationName = application,
}, password);

static string Encode(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

static void Need(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
}

sealed record Reply(int Code, JsonElement? Body);

sealed class FixtureLoopback(Uri local) : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.RequestUri = new Uri(local, request.RequestUri!.PathAndQuery);
        return base.SendAsync(request, cancellationToken);
    }
}
