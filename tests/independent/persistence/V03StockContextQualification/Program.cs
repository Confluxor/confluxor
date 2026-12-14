using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Confluxor.Worker.Workflows;

if (args is not [var portText, var ca] || !int.TryParse(portText, out var port) ||
    port is not (> 0 and <= 65535) || !Path.IsPathFullyQualified(ca) || !File.Exists(ca))
    throw new ArgumentException("Supply the disposable PostgreSQL port and absolute fixture CA path.");
var password = Console.ReadLine() ?? throw new InvalidOperationException("Missing disposable database password.");
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var token = deadline.Token;
var identity = PostgreSqlDeploymentIdentity.Orchestrix;
await using (var migrator = Connect(PostgreSqlConnectionPurpose.TestMigration, "v03-context-migrate"))
{
    var catalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1);
    var receipt = await new MigrationRunner(catalog).RunAsync(migrator, new(MigrationAction.Apply, AllowMigration: true), token);
    Need(receipt.Error == MigrationError.None && receipt.Committed.Select(row => (row.Id, row.Checksum))
        .SequenceEqual(catalog.Migrations.Select(row => (row.Id, row.Checksum))), "Apply the exact portable migration catalog.");
}

await using var runtime = Connect(PostgreSqlConnectionPurpose.TestRuntime, "v03-context-runtime");
await using var reopenedRuntime = Connect(PostgreSqlConnectionPurpose.TestRuntime, "v03-context-reopened");
var store = new PostgreSqlOrchestrationPersistence(runtime);
var refreshedStore = new PostgreSqlOrchestrationPersistence(reopenedRuntime);
var workspace = Guid.NewGuid();
var requester = Guid.NewGuid();
var key = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
var now = DateTimeOffset.UtcNow;
now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
var clock = new FixtureClock(now);
Need(await store.BootstrapDeclaredWorkspaceAsync(workspace, requester, token) == SchedulingStatus.Applied,
    "Declare one disposable workspace.");
var task = await store.TransactAsync(tx =>
{
    tx.ConfigureWorkSources([new(key, "local-synthetic", TimeSpan.FromHours(1), [requester])]);
    Need(tx.ApplyWorkSourcePage(key, requester, 0, new([new("1", "FIX-1", "https://fixture.invalid/1",
        now, now, "revision-1", "Regression bounds", "Inspect capacity", "open", ["requester"])]), now, null) ==
        SchedulingStatus.Applied, "Store the synthetic imported work item.");
    Need(tx.SetSourceMapping(key, requester, "requester", requester, tx.ReadWorkSource(key, requester)!.Version)
        == SchedulingStatus.Applied, "Bind the source requester through the actual workspace rules.");
    return tx.ReadBacklog(workspace, requester, Guid.Empty, 1)!.Value.Single().Id;
}, token);

var git = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(Path.IsPathFullyQualified)
    .Select(folder => Path.Combine(folder, "git")).FirstOrDefault(File.Exists)
    ?? throw new InvalidOperationException("The fixture requires local Git.");
var trial = Directory.CreateTempSubdirectory("confluxor-v03-context-").FullName;
if (OperatingSystem.IsMacOS() && (trial.StartsWith("/var/", StringComparison.Ordinal) ||
    trial.StartsWith("/tmp/", StringComparison.Ordinal))) trial = "/private" + trial;
try
{
    const string mandatory = "src/required.txt";
    const string oversized = "docs/large.md";
    const string alpha = "docs/alpha.md";
    const string beta = "docs/beta.md";
    const string privateNote = "docs/private.md";
    const string priorText = "Regression reference Ω🙂";
    const string freshText = "Regression replacement Ω🙂";
    const string retainedText = "Regression second reference café";
    const int maximum = 2400;

    var output = Path.Combine(trial, "output");
    var checkout = Path.Combine(trial, "checkout");
    var bare = Path.Combine(trial, "sealed.git");
    var settingsFile = Path.Combine(trial, "catalog.json");
    await Git("init", "-q", "--template=", checkout);
    Write(mandatory, "This source must remain in the request.");
    Write(oversized, "Analyze regression bounds inspect capacity " + new string('x', 5000));
    Write(alpha, priorText);
    Write(beta, retainedText);
    Write(privateNote, "Regression Authorization: Bearer fixture-sentinel-hidden");
    await Commit("initial");
    var priorPin = await Git("-C", checkout, "rev-parse", "HEAD");
    var oldAlphaBlob = await Git("-C", checkout, "rev-parse", $"{priorPin}:{alpha}");
    var betaBlob = await Git("-C", checkout, "rev-parse", $"{priorPin}:{beta}");
    await Git("clone", "--bare", "--template=", "-q", checkout, bare);

    var run = Guid.NewGuid();
    var first = await Resolve(store, Pin(priorPin, maximum, StockEngineeringCatalog.RehearsalProvider,
        [beta, oversized, privateNote, alpha]), run)
        ?? throw new InvalidOperationException("Under-budget authored context was denied.");
    var priorSlices = References(first);
    Need(priorSlices.SequenceEqual(new[] { (alpha, oldAlphaBlob, priorText), (beta, betaBlob, retainedText) }),
        "When the most relevant source does not fit, only complete eligible sources should survive with exact Git provenance.");
    AssertEnvelope(first, priorPin, maximum, mandatory);
    var rebuilt = await Resolve(refreshedStore, StockEngineeringCatalog.Load(settingsFile, refreshedStore, clock), run);
    Need(rebuilt is not null && rebuilt.Prompt == first.Prompt &&
        rebuilt.ContextReceipt?.PromptSha256 == first.ContextReceipt?.PromptSha256 &&
        rebuilt.ContextReceipt!.Sources.SequenceEqual(first.ContextReceipt!.Sources),
        "Recreating the catalog and connection from the same pin must reconstruct the same prompt and sources.");
    Console.WriteLine("PASS Stock context preserves whole deterministic ranked sources and a stable prompt seal");

    Write(alpha, freshText);
    await Commit("replace context");
    var freshPin = await Git("-C", checkout, "rev-parse", "HEAD");
    var changedBlob = await Git("-C", checkout, "rev-parse", $"{freshPin}:{alpha}");
    await Git("-C", bare, "fetch", "-q", "--no-tags", checkout, "HEAD");
    var stillPinned = await Resolve(refreshedStore, Pin(priorPin, maximum, StockEngineeringCatalog.RehearsalProvider,
        [beta, oversized, privateNote, alpha]), run);
    Need(stillPinned?.Prompt == first.Prompt, "Fetching a new Git object cannot update the frozen old catalog.");
    var changed = await Resolve(refreshedStore, Pin(freshPin, maximum, StockEngineeringCatalog.RehearsalProvider,
        [beta, oversized, privateNote, alpha]), run)
        ?? throw new InvalidOperationException("New authorized pin did not resolve.");
    Need(changedBlob != oldAlphaBlob &&
        References(changed).SequenceEqual(new[] { (alpha, changedBlob, freshText), (beta, betaBlob, retainedText) }) &&
        changed.ContextReceipt?.PromptSha256 != first.ContextReceipt!.PromptSha256 && !changed.Prompt.Contains(oldAlphaBlob),
        "An authorized new pin must use only the exact new Git version while retaining unchanged sources.");
    AssertEnvelope(changed, freshPin, maximum, mandatory);
    Console.WriteLine("PASS Stock context binds changed source evidence and preserves unaffected references across repin");

    var withheld = await Resolve(store, Pin(freshPin, maximum, "other-exact-recipient", [alpha, beta]), run);
    Need(withheld is not null && References(withheld).Length == 0 &&
        !withheld.Prompt.Contains(priorText) && !withheld.Prompt.Contains(freshText),
        "A different recipient must receive no enhanced context.");
    AssertEnvelope(withheld!, freshPin, maximum, mandatory);
    Need(await Resolve(store, Pin(freshPin, maximum, StockEngineeringCatalog.RehearsalProvider,
        [alpha, beta, "docs/missing.md"]), run) is null,
        "A missing configured document must fail closed instead of emitting a partial configured snapshot.");
    Need(await Resolve(store, Pin(freshPin, 256, StockEngineeringCatalog.RehearsalProvider, [alpha, beta]), run) is null,
        "A budget too small for mandatory source and framing must fail closed rather than remove required evidence.");
    Console.WriteLine("PASS Stock context denies mismatched disclosure and refuses invalid mandatory or configured input");
    Console.WriteLine("PASS V03 stock context qualification (3 checks)");

    StockEngineeringCatalog Pin(string revision, int limit, string recipient, string[] paths)
    {
        File.WriteAllText(settingsFile, JsonSerializer.Serialize(new
        {
            version = 1, profile = StockEngineeringCatalog.RehearsalProvider, workspace,
            connection = key.Connection, container = key.Container, repository = "local-context-fixture",
            bareRepository = bare, gitExecutable = git, baseRevision = revision, readPaths = new[] { mandatory },
            writablePaths = Array.Empty<string>(), checks = Array.Empty<string>(), outputDirectory = output,
            context = new { documentPaths = paths, recipients = new[] { recipient }, maximumInputBytes = limit },
        }));
        return StockEngineeringCatalog.Load(settingsFile, store, clock);
    }

    void Write(string relative, string text)
    {
        var file = Path.Combine(checkout, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    async Task Commit(string label)
    {
        await Git("-C", checkout, "add", "docs", "src");
        await Git("-C", checkout, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
            "commit", "-qm", label);
    }
}
finally
{
    Directory.Delete(trial, recursive: true);
}
return 0;

async Task<Confluxor.Core.ExecutionRequest?> Resolve(PostgreSqlOrchestrationPersistence persistence,
    StockEngineeringCatalog stock, Guid run)
{
    var authority = await persistence.TransactAsync(tx => tx.ResolveBacklogAuthority(workspace, task, requester), token)
        ?? throw new InvalidOperationException("The persisted requester has no current task authority.");
    var plan = await stock.PrepareAsync(authority, WorkflowMode.Analyze, run, token);
    Need(plan is not null, "The production catalog must authorize the ordinary deterministic plan.");
    var input = new StepInputEvidence(authority.Scope, "acceptance", "regression",
        new(ContextOrigin.OwnerDecision, "question-answer", now, "answer-v1"));
    var result = await stock.ResolveAsync(plan!.Work, new(plan.Step.Inputs, authority, "checkpoint", [input]), token);
    return result?.Execution.Execution;
}

async Task<string> Git(params string[] flags)
{
    var spec = new ProcessStartInfo(git) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    spec.Environment.Clear();
    spec.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
    spec.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
    spec.Environment["GIT_ALLOW_PROTOCOL"] = "file";
    foreach (var argument in flags) spec.ArgumentList.Add(argument);
    using var process = Process.Start(spec) ?? throw new InvalidOperationException("Local Git did not start.");
    var output = process.StandardOutput.ReadToEndAsync(token);
    var error = process.StandardError.ReadToEndAsync(token);
    await process.WaitForExitAsync(token);
    var detail = await error;
    Need(process.ExitCode == 0, $"The disposable Git fixture failed (exit {process.ExitCode}): {detail}");
    return (await output).TrimEnd();
}

PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose, string application) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, identity, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, RootCertificateFile = ca, Database = identity.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime,
    RequireDecisionRetention = purpose == PostgreSqlConnectionPurpose.TestRuntime, ApplicationName = application,
}, password);

static (string Path, string Version, string Text)[] References(Confluxor.Core.ExecutionRequest request)
{
    using var prompt = JsonDocument.Parse(request.Prompt);
    return prompt.RootElement.GetProperty("context").GetProperty("references").EnumerateArray()
        .Select(row => (row.GetProperty("sourceId").GetString()!, row.GetProperty("version").GetString()!,
            row.GetProperty("text").GetString()!)).ToArray();
}

static void AssertEnvelope(Confluxor.Core.ExecutionRequest request, string revision, int budget, string mandatory)
{
    var bytes = Encoding.UTF8.GetBytes(request.Prompt);
    Need(bytes.Length <= budget && request.ContextBudget?.Fits(request.Prompt) == true &&
        request.ContextReceipt is { } receipt && receipt.RepositoryRevision == revision &&
        receipt.PromptSha256 == Convert.ToHexString(SHA256.HashData(bytes)) &&
        receipt.Sources.Any(row => row.SourceId == mandatory && row.Version.Length is 40 or 64) &&
        !request.Prompt.Contains("fixture-sentinel-hidden"),
        "The full UTF-8 prompt must fit, include mandatory source, exclude credential material and retain the exact seal.");
}

static void Need(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
