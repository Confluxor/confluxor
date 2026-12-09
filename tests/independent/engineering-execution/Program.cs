using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Inference;
using Orchestrix.Worker.Management;
using Orchestrix.Worker.Workflows;

if (args is not [var git] || !Path.IsPathFullyQualified(git))
    throw new ArgumentException("Supply the local Git executable used by the isolated fixture.");
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
var ct = timeout.Token;
var root = Directory.CreateTempSubdirectory("engineering-execution-");
var actor = Guid.NewGuid();
var workspace = Guid.NewGuid();
var connection = Guid.NewGuid();
var source = new WorkSourceKey(workspace, connection, "fixture-source");
var deployment = Guid.NewGuid();
var primary = Guid.NewGuid();
var alternate = Guid.NewGuid();
var changesProvider = Guid.NewGuid();
var manifest = Path.Combine(root.FullName, "inventory.json");
var grants = Path.Combine(root.FullName, "grants.json");
var activation = InstallationGrantActivation.First;
var store = new FixtureStore();
var scheduler = new BacklogStore();
var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
const string route = "/api/v1/configuration/installation/execution/engineering";
var passed = 0;
try
{
    var work = root.CreateSubdirectory("work");
    var mirror = Path.Combine(root.FullName, "mirror");
    work.CreateSubdirectory("src");
    var paths = new[] { "src/left.py", "src/right.py" };
    await Git(work.FullName, "init", "-q");
    foreach (var file in paths) File.WriteAllText(Path.Combine(work.FullName, file), "value = 1\n");
    await Git(work.FullName, ["add", "--", .. paths]);
    await Git(work.FullName, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "commit", "-qm", "Fixture");
    var commit = await Git(work.FullName, "rev-parse", "HEAD");
    await Git(root.FullName, "clone", "-q", "--bare", "--no-local", work.FullName, mirror);
    var now = DateTimeOffset.UtcNow.AddSeconds(-5);
    await scheduler.TransactAsync(tx =>
    {
        tx.BootstrapWorkspace(workspace, actor);
        tx.ConfigureWorkSources([new(source, "fixture", TimeSpan.FromMinutes(10), [actor])]);
        var issue = new SourceIssue("fixture", "FIX-1", "https://fixture.invalid/issues/1", now, now,
            "fixture-source-revision", "Fixture work", null, "open", ["assignee"]);
        if (tx.ApplyWorkSourcePage(source, actor, 0, new([issue]), now, null) != SchedulingStatus.Applied ||
            tx.SetSourceMapping(source, actor, "assignee", actor, 1) != SchedulingStatus.Applied)
            throw new InvalidOperationException("Fixture backlog seed failed.");
        return true;
    }, ct);
    var snapshot = await scheduler.ReadAsync(ct);
    var task = snapshot.WorkSources.Single().Tasks.Single().Id;
    var authority = await scheduler.TransactAsync(tx => tx.ResolveBacklogAuthority(workspace, task, actor), ct)
        ?? throw new InvalidOperationException("Fixture authority not found.");
    var run = Guid.NewGuid();
    var signed = QualifiedGatewayFixture.Write(Path.Combine(root.FullName, "signed"), now, funding: "local");
    var gateway = QualifiedGateway.Load(signed.Evidence, signed.PublicKey);
    var stock = new StockEngineeringSettings(2, StockEngineeringCatalog.QualifiedProfile, workspace, connection, source.Container,
        "fixture", mirror, git, commit, paths, paths, ["source-sha256"], root.CreateSubdirectory("output").FullName,
        ExpectedSourceSha256: paths.ToDictionary(file => file,
            file => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(work.FullName, file))))),
        Gateways: new([signed.Evidence],
            [new(run, actor, task, authority.Scope.Revision, "Build", gateway.Route.ProviderId, gateway.Route.Model,
                gateway.Funding.ToString(), gateway.Recipient, gateway.EvidenceDigest, 0, gateway.ExpiresAt)]));
    var parallel = stock with { ParallelAuthorPaths = ["src/right.py"] };
    var forbidden = parallel with { Gateways = parallel.Gateways! with { Routing = new("changed-routing") } };
    var inventory = Write(manifest, new { version = 1, deployment, @default = primary, generations = new[]
    {
        new { id = primary, revision = Write(Catalog(primary), stock) },
        new { id = alternate, revision = Write(Catalog(alternate), parallel) },
        new { id = changesProvider, revision = Write(Catalog(changesProvider), forbidden) }
    } });
    Task<EngineeringGenerations> Boot() => EngineeringGenerations.Load(manifest, inventory, deployment, Catalog(primary),
        scheduler, store, false, signed.PublicKey, null, null, ct);
    var startup = await Boot();
    var before = await startup.Running.PrepareAsync(authority, WorkflowMode.Build, run, ct);
    Check(before != null && before.Step.StageGraph == null, "initial admitted stock Build has no coauthor graph");

    var names = new[] { InstallationManagementApi.ExecutionRead, InstallationManagementApi.ExecutionManage };
    var seal = Write(grants, new { version = 1, deployment, grants = names.Select(operation => new { principal = actor, operation }) });
    activation = InstallationGrantActivation.Activate(grants, deployment, activation, seal).ToString("D");
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", grants);
    var issuer = new FixtureIdentity(actor);
    var identity = new ManagementIdentity(new(issuer, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical),
        TimeProvider.System), [issuer], "management");
    var config = ManagementOperationalConfiguration.Read(key => key.EndsWith("DEPLOYMENT_ID", StringComparison.Ordinal)
        ? deployment.ToString("D") : null);
    var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(options => { options.Limits.MaxRequestBodySize = 0; options.Listen(IPAddress.Loopback, 0); });
    await using var app = builder.Build();
    InstallationManagementApi.MapWithGenerations(app, identity, store, config, null, _ => Task.FromResult(true),
        _ => CryptoEvidence.VerifiedClassical, null, _ => null, startup);
    await app.StartAsync(ct);
    using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress =
        new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
    async Task<(int Status, JsonElement Data)> Call(string suffix = "", object? body = null, string bearer = "operator")
    {
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, route + suffix);
        request.Headers.Authorization = new("Bearer", bearer);
        if (body != null)
        {
            request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
            request.Content.Headers.ContentType = new("application/json");
        }
        using var response = await http.SendAsync(request, ct);
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        return ((int)response.StatusCode, bytes.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(bytes));
    }
    object Request(Guid operation, long expectedVersion, Guid expectedBase, Guid target, Guid? declaration = null, long? sourceVersion = null) =>
        new { version = 1, operation, expectedVersion, expectedInventory = inventory, expectedBase, target, declaration, sourceVersion };

    Check((await Call(bearer: "provider-only")).Status == 401 && (await Call(bearer: "read-only")).Status == 200,
        "existing provider registration authority cannot read the execution profile");
    var state = (await Call()).Data;
    var choices = state.GetProperty("choices").EnumerateArray().ToArray();
    Check(choices.Length == 1 && choices[0].GetProperty("generation").GetGuid() == alternate &&
        state.GetProperty("managementReady").GetBoolean() && !state.GetRawText().Contains("right.py"),
        "execution read separates management readiness and offers only the approved partition without paths");
    var declare = Guid.NewGuid();
    var command = Request(declare, 0, primary, alternate);
    Check((await Call("/declare", command, "read-only")).Status == 401 &&
        (await Call("/declare", Request(Guid.NewGuid(), 0, primary, changesProvider))).Status == 409,
        "read-only authority and a changed routing policy cannot select execution");
    Check((await Call("/declare", command)).Status == 201 && (await Call("/declare", command)).Status == 200 &&
        (await Call("/activate", Request(Guid.NewGuid(), 1, primary, alternate, Guid.NewGuid(), 1))).Status == 409,
        "execution declaration replays exactly and refuses substituted consent");
    Check((await Call("/declare", Request(Guid.NewGuid(), 0, primary, alternate))).Status == 409,
        "a distinct stale operation cannot change the canonical version");
    using var cliTransport = new HttpClient(new Relay(http));
    var output = new StringWriter();
    var cli = new EngineerClient(cliTransport, new Uri("https://management.invalid/"), output);
    cli.SignIn("operator");
    var activate = Guid.NewGuid();
    Check(await cli.ExecuteAsync(["platform", "execution", "activate", activate.ToString("D"), "1", inventory,
        primary.ToString("D"), alternate.ToString("D"), declare.ToString("D"), "1"], true, true) == 0 &&
        JsonSerializer.Deserialize<JsonElement>(output.ToString()).GetProperty("data").GetProperty("restartRequired").GetBoolean(),
        "the headless CLI activates the same declaration with a restart receipt");
    Check((await Call()).Data.GetProperty("runningGeneration").GetGuid() == primary,
        "selected execution remains distinct from the running Worker until restart");
    var replay = await Call("/activate", Request(activate, 1, primary, alternate, declare, 1));
    Check(replay.Status == 200 && replay.Data.GetProperty("generationVersion").GetInt64() == 2,
        "API replays the exact activation performed by the headless client");
    var restarted = await Boot();
    var admitted = await restarted.Running.PrepareAsync(authority, WorkflowMode.Build, run, ct);
    var execution = await restarted.Running.ResolveBuildPolicyAsync(authority, run, ct);
    Check(restarted.LoadedVersion == 2 && admitted?.Step.StageGraph?.ParallelAuthors == true &&
        admitted.Step.StageGraph.Find("coauthor") != null && execution?.ParallelAuthorPaths.SetEquals(["src/right.py"]) == true,
        "stock Build admission and execution policy use the new coauthor graph and exact approved partition after restart");
    var races = await Task.WhenAll(Call("/declare", Request(Guid.NewGuid(), 2, alternate, primary)),
        Call("/declare", Request(Guid.NewGuid(), 2, alternate, primary)));
    Check(races.Select(result => result.Status).Order().SequenceEqual([201, 409]),
        "competing execution declarations have exactly one version winner");
    var restored = Guid.NewGuid();
    output.GetStringBuilder().Clear();
    Check(await cli.ExecuteAsync(["platform", "execution", "declare", restored.ToString("D"), "3", inventory,
        alternate.ToString("D"), primary.ToString("D")], true, true) == 0 &&
        (await Call("/activate", Request(Guid.NewGuid(), 4, alternate, primary, restored, 4))).Status == 201 &&
        (await (await Boot()).Running.ResolveBuildPolicyAsync(authority, run, ct))?.ParallelAuthorPaths.Count == 0,
        "an authorized reverse selection restores the single-author execution policy after restart");
}
finally
{
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", null);
    root.Delete(recursive: true);
}
Console.WriteLine($"Engineering execution checks: {passed} passed, 0 failed, 0 skipped.");

string Catalog(Guid generation) => Path.Combine(root.FullName, generation.ToString("N") + ".json");
string Write(string path, object value)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(value, web);
    File.WriteAllBytes(path, bytes);
    return Convert.ToHexStringLower(SHA256.HashData(bytes));
}
async Task<string> Git(string path, params string[] arguments)
{
    var start = new ProcessStartInfo(git) { WorkingDirectory = path, RedirectStandardOutput = true, RedirectStandardError = true };
    start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
    start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(root.FullName, "no-global-config");
    foreach (var argument in arguments) start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Local Git did not start.");
    var finished = await process.StandardOutput.ReadToEndAsync(ct);
    await process.WaitForExitAsync(ct);
    if (process.ExitCode != 0) throw new InvalidOperationException(await process.StandardError.ReadToEndAsync(ct));
    return finished.Trim();
}
void Check(bool accepted, string name)
{
    if (!accepted) throw new InvalidDataException(name);
    passed++;
    Console.WriteLine("PASS " + name);
}

sealed class BacklogStore : IAtomicSchedulingStorage
{
    private SchedulingSnapshot snapshot = SchedulingSnapshot.Empty;
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(snapshot);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> mutate, CancellationToken token = default)
    {
        var tx = SchedulingTransaction.ReadAtCurrentTime(snapshot, TimeProvider.System);
        var result = mutate(tx);
        snapshot = tx.Snapshot;
        return Task.FromResult(result);
    }
}
