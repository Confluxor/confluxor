using System.Collections.Immutable;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Confluxor.Worker.WorkSources;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Confluxor.Worker.Workflows;

if (args is ["prepare-archive-expectation", var expectationRoot])
{
    try
    {
        if (JsonSerializer.IsReflectionEnabledByDefault)
            throw new InvalidDataException("Archive expectations require the generated serializers.");
        PrepareArchiveExpectation(expectationRoot);
        Console.WriteLine("PASS prepare-archive-expectation");
    }
    catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException
        or InvalidOperationException or FormatException or ArgumentException)
    {
        Console.Error.WriteLine("Archive expectation refused.");
        Environment.ExitCode = 2;
    }
    return;
}

var phase = args[0];
var port = int.Parse(args[1]);
var root = args[2];
var assets = args[3];
var password = Console.ReadLine() ?? throw new Exception("Missing synthetic fixture credential");
var checks = 0;
Check(!JsonSerializer.IsReflectionEnabledByDefault, "reflection remains disabled");
var identity = new PostgreSqlDeploymentIdentity(
    new("t07_unused", "t07_unused_owner", "t07_unused_migrator", "t07_unused_runtime"),
    new("t07_pilot_test", "t07_pilot_owner", "t07_pilot_migrator", "t07_pilot_runtime"));
PostgreSqlConnectionOptions Options(PostgreSqlConnectionPurpose purpose) => new(purpose,
    PostgreSqlTlsMode.DisableOnLoopback, identity, PostgreSqlMigrationLineage.PortableV1)
    { Host = "127.0.0.1", Port = port, Database = identity.Test.Database,
        Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime };
if (phase == "initial")
{
    await using var migration = new PostgreSqlConnectionSource(Options(PostgreSqlConnectionPurpose.TestMigration), password);
    var applied = await new MigrationRunner(MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1))
        .RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true));
    Check(applied.Error == MigrationError.None && applied.Committed.Select(row => row.Id).SequenceEqual(Enumerable.Range(1001, 51).Select(id => (long)id)), "portable migrations applied");
}
await using var connection = new PostgreSqlConnectionSource(Options(PostgreSqlConnectionPurpose.TestRuntime), password);
var store = new PostgreSqlOrchestrationPersistence(connection);
var scheduler = new DurableScheduling(store);
var workspace = Guid.Parse("10000000-0000-0000-0000-000000000001");
var admin = Guid.Parse("20000000-0000-0000-0000-000000000002");
var owner = Guid.Parse("30000000-0000-0000-0000-000000000003");
var run = Guid.Parse("40000000-0000-0000-0000-000000000004");
var key = new WorkSourceKey(workspace, Guid.Parse("50000000-0000-0000-0000-000000000005"), "42");
var output = new ResourceKey(ResourceKind.OutputTokens);
var git = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Select(p => Path.Combine(p, "git")).First(File.Exists);
var mirror = Path.Combine(assets, "mirror.git");
var working = Path.Combine(root, "working");
var anchorFile = Path.Combine(root, "anchor.txt");
if (phase == "initial")
{
    var at = DateTimeOffset.UtcNow;
    at = at.AddTicks(-(at.Ticks % TimeSpan.TicksPerMicrosecond));
    File.WriteAllText(anchorFile, at.ToString("O"));
    Git("init", "-q", "-b", "main", working);
    File.WriteAllText(Path.Combine(working, "example.txt"), "T07_CODE_BEFORE_SENTINEL");
    Git("-C", working, "add", "example.txt");
    Commit("base");
    Git("clone", "-q", "--bare", working, mirror);
    File.WriteAllText(Path.Combine(working, "example.txt"), "T07_CODE_AFTER_SENTINEL");
    Git("-C", working, "add", "example.txt");
    Commit("candidate");
    Git("--git-dir", mirror, "fetch", "-q", working, "HEAD:refs/orchestrix/candidates/" + run.ToString("N"));
}
var now = DateTimeOffset.Parse(File.ReadAllText(anchorFile));
var baseId = Git("--git-dir", mirror, "rev-parse", "refs/heads/main");
var candidateId = Git("--git-dir", mirror, "rev-parse", "refs/orchestrix/candidates/" + run.ToString("N"));
if (phase == "initial")
{
    await store.TransactAsync(tx =>
    {
        Check(tx.BootstrapWorkspace(workspace, admin) == SchedulingStatus.Applied, "bootstrap");
        Check(tx.ChangeMembership(workspace, admin, owner, 0, MembershipChange.Invite) == SchedulingStatus.Applied &&
            tx.ChangeMembership(workspace, owner, owner, 1, MembershipChange.Accept) == SchedulingStatus.Applied, "member activated");
        Check(tx.ChangeMemberCredit(workspace, admin, owner,
            new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 10, "Synthetic rehearsal allowance")) == SchedulingStatus.Applied, "funded request allowance");
        var concurrency = new ResourceKey(ResourceKind.ConcurrentExecutions);
        tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, concurrency, 4));
        tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, "fixture", concurrency, 4));
        tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, output, 512));
        return true;
    });
    using var transport = new GitHubFixture();
    using var http = new HttpClient(transport);
    var importer = new WorkSourceBacklog(store, [new(new(key, "github-fixture", TimeSpan.FromHours(1), [owner]),
        new GitHubIssueSource(http, new("Bearer", "T07_GITHUB_CREDENTIAL_SENTINEL"), new FixtureClock(now),
            "fixture", "repo", "42"))], new FixtureClock(now));
    await importer.InitializeAsync(default);
    var imported = await importer.SyncAsync(key, admin, default);
    Check(imported.Status == SchedulingStatus.Applied && !imported.Unavailable && transport.Calls == 3,
        "actual GitHub adapter imported through three pinned synthetic HTTP reads");
    Check(await store.TransactAsync(tx => tx.SetSourceMapping(key, admin, "401", owner,
        tx.ReadWorkSource(key, admin)!.Version)) == SchedulingStatus.Applied, "verified source owner mapped");
}
var task = await store.TransactAsync(tx => tx.ReadBacklog(workspace, owner, Guid.Empty, 10)!.Value.Single());
var work = new ScheduledWork(run, "fixture", task.Id.ToString("D"), null, "fixture", task.Revision,
    ExecutionFunding.Local, [new(output, 32)], now);
var step = new EngineeringWorkflowStep(new(1, "v1", "build", WorkflowMode.Build,
    [WorkflowBoundary.Enqueue, WorkflowBoundary.Resume, WorkflowBoundary.Dispatch, WorkflowBoundary.Retry, WorkflowBoundary.PreparePublication],
    [new("acceptance", "Apply the reviewed synthetic change?", TimeSpan.FromMinutes(20),
        [new(ContextOrigin.OwnerDecision, "question-answer")], ["yes"])]), Set("repo"), [], Set("fixture"), [], 32, 20, Set("unit"));
var files = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add("example.txt", [.. "T07_CODE_BEFORE_SENTINEL"u8]);
var buildJob = new EngineeringBuildJob(run, task.Revision, ImmutableDictionary<string, string>.Empty.Add("repo", baseId),
    files, files.SetItem("example.txt", [.. "T07_CODE_AFTER_SENTINEL"u8]), Set("unit"), TimeSpan.FromSeconds(10));
var action = new EngineeringWorkflowAction(WorkflowMode.Build, "fixture", ExecutionMode.PureInference, Set("repo"), [], Set("unit"), 32, true, false)
    { BuildInputDigest = EngineeringBuild.InputDigest(buildJob) };
var plans = new FixtureWorkflowPlans(now);
plans.Proposals.Add(run, new(work, step, action, []));
var estimate = new Estimate(new("fixture-quote", now, now.AddMinutes(15), 5, true));
var backend = new RehearsalBackend(store, workspace, owner, Path.Combine(root, "check-count.txt"));
await using var registry = Registry(true);
await using var disabledRegistry = Registry(false);
var publisher = new LostResponsePublisher(Path.Combine(root, "external-receipt.txt"));
var workflow = Compose(registry);
EngineeringWorkflowService Compose(ProviderRegistry selected) => new(store, store, selected, estimate, plans, new FixtureClock(now),
    new(scheduler, backend, new BuildPlans(new(buildJob, step, action)), new FileEngineeringCandidateStore(assets), selected), backend,
    new LocalGitReviewBindings(git, [new(workspace, "repo", "42", "fixture/repo", "main", mirror, [owner])]), publisher);
if (phase == "initial")
{
    var submitted = await workflow.SubmitAsync(workspace, task.Id, owner, run, WorkflowMode.Build, default);
    Check(submitted.Status == SchedulingStatus.Deferred && submitted.Job?.State == ScheduledState.AwaitingClarification,
        "missing acceptance pauses funded work");
    var snapshot = await store.ReadAsync();
    var question = snapshot.Clarifications.Last(e => e.JobId == run);
    File.WriteAllText(Path.Combine(root, "question.txt"), question.Id.ToString("D"));
    Check(snapshot.Reservations.All(r => r.Held == 0) && snapshot.DraftIntents.IsEmpty && backend.Calls == 0,
        "waiting work acquires no funds or checks and grants no publication");
    File.WriteAllText(Path.Combine(root, "waiting.sha256"), Fingerprint(snapshot));
}
else if (phase == "resumed")
{
    var snapshot = await store.ReadAsync();
    Check(Fingerprint(snapshot) == File.ReadAllText(Path.Combine(root, "waiting.sha256")), "restart preserved complete waiting snapshot");
    var question = snapshot.Clarifications.Last(e => e.JobId == run);
    Check(question.Id.ToString("D") == File.ReadAllText(Path.Combine(root, "question.txt")) && question.Inputs.Authority.Owner == owner,
        "restart preserves exact question and owner");
    Check((await Compose(disabledRegistry).SubmitAsync(workspace, task.Id, owner, run, WorkflowMode.Build, default)).Status == SchedulingStatus.Denied && backend.Calls == 0,
        "disabled provider prevents replay acquisition");
    var duplicate = await workflow.SubmitAsync(workspace, task.Id, owner, run, WorkflowMode.Build, default);
    Check(duplicate.Status == SchedulingStatus.AlreadyApplied && (await store.ReadAsync()).Jobs.Length == 1,
        "durable request identity deduplicates after restart");
    await store.TransactAsync(tx => tx.ChangeMemberCredit(workspace, admin, owner,
        new(Guid.NewGuid(), MemberCreditChange.SetCeiling, 1, "Synthetic quota failure")));
    var limited = await store.TransactAsync(tx => tx.AnswerQuestion(run, question.Version, question.Inputs.Authority.Scope,
        owner, new Dictionary<string, string> { ["acceptance"] = "yes" }));
    Check(limited.Status == SchedulingStatus.Deferred && backend.Calls == 0 &&
        (await store.ReadAsync()).Reservations.All(r => r.Held == 0), "insufficient allowance denies acquisition and retains decision");
    await store.TransactAsync(tx => tx.ChangeMemberCredit(workspace, admin, owner,
        new(Guid.NewGuid(), MemberCreditChange.SetCeiling, null, "Synthetic quota recovery")));
    var current = (await store.ReadAsync()).Clarifications.Last(e => e.JobId == run);
    Check((await store.TransactAsync(tx => tx.AnswerQuestion(run, current.Version, current.Inputs.Authority.Scope, owner,
        new Dictionary<string, string>()))).Status == SchedulingStatus.Applied, "scoped answer resumes once capacity permits");
    Check((await Compose(disabledRegistry).ContinueAsync(workspace, task.Id, owner, run, default)).Status.Status == SchedulingStatus.Denied &&
        backend.Calls == 0 && (await store.ReadAsync()).Reservations.All(r => r.Held == 0),
        "disabled provider also stops queued continuation before reservation or checks");
    var built = await workflow.ContinueAsync(workspace, task.Id, owner, run, default);
    Check(built.Status.Status == SchedulingStatus.Applied && built.Status.Job?.State == ScheduledState.Completed && backend.Calls == 1,
        "one check attempt accepted a candidate");
    _ = await workflow.ContinueAsync(workspace, task.Id, owner, run, default);
    Check(backend.Calls == 1 && (await store.ReadAsync()).Jobs.Single().Claims == 1, "duplicate resume cannot execute twice");
    var review = await workflow.ReadReviewAsync(workspace, task.Id, owner, run, default);
    var manifest = await workflow.PrepareDraftAsync(workspace, task.Id, owner, run, default);
    Check(review is not null && manifest is not null && review.ReportDigest == manifest.ReportDigest &&
        review.Candidate.RequiredChecksPassed(Set("unit")) && manifest.Git.CandidateCommit == candidateId,
        "review and exact Git manifest agree");
    Check((await workflow.ApproveDraftAsync(workspace, task.Id, owner, run, new string('0', 64), default)).Status == SchedulingStatus.Conflict,
        "different digest cannot approve");
    var digest = manifest!.Seal();
    Check((await workflow.ApproveDraftAsync(workspace, task.Id, owner, run, digest, default)).Status == SchedulingStatus.Applied,
        "explicit exact approval is durable");
    var lost = await workflow.PublishApprovedAsync(workspace, task.Id, owner, run, digest, default);
    Check(lost.State == DraftPublishState.Retry && (await store.ReadAsync()).DraftEvents is [{ Receipt: null }],
        "lost simulated response leaves claim without invented receipt");
    var balance = await store.TransactAsync(tx => tx.ReadMemberCredit(workspace, owner, owner));
    Check(balance is { AvailableUsd: 10, ReservedUsd: 0, SettledUsd: 0, UnresolvedUsd: 0 },
        "local checks release verified allowance; no inference charge fabricated");
    File.WriteAllText(Path.Combine(root, "completed.sha256"), Fingerprint(await store.ReadAsync()));
}
else if (phase is "restored" or "restored-cross-version")
{
    var snapshot = await store.ReadAsync();
    if (phase == "restored-cross-version")
    {
        if (args.Length != 6) throw new InvalidDataException("Expected both pre-backup evidence digests.");
        var legacy = ReadArchiveEvidence(root, "source-legacy.json");
        var expected = ReadArchiveEvidence(root, "source-current.json");
        Check(Digest(legacy) == args[4] && Digest(expected) == args[5],
            "restore uses only the independently sealed pre-backup snapshots");
        byte[] actual = Encode(snapshot);
        using var before = JsonDocument.Parse(expected);
        using var after = JsonDocument.Parse(actual);
        var originalFields = before.RootElement.EnumerateObject().ToDictionary(field => field.Name, field => field.Value);
        var restoredFields = after.RootElement.EnumerateObject().ToDictionary(field => field.Name, field => field.Value);
        var fields = originalFields.Keys.Union(restoredFields.Keys).Order(StringComparer.Ordinal).ToArray();
        var changed = fields.Where(field => !originalFields.TryGetValue(field, out var left) ||
            !restoredFields.TryGetValue(field, out var right) || !JsonElement.DeepEquals(left, right)).ToArray();
        Console.WriteLine("Snapshot fields verified: " + string.Join(", ", fields.Except(changed)));
        Check(changed.Length == 0, "cross-version restore preserved all snapshot fields; differing fields: " + string.Join(", ", changed));
        Check(Fingerprint(snapshot) == Convert.ToHexString(SHA256.HashData(expected)),
            "actual database restore preserved full scheduler ledger, ownership, decisions and claim");
        Check(snapshot.DraftContinuations.IsEmpty, "upgrade did not create continuation authority for a historical claim");
    }
    else
        Check(Fingerprint(snapshot) == File.ReadAllText(Path.Combine(root, "completed.sha256")),
            "actual database restore preserved full scheduler ledger, ownership, decisions and claim");
    Check(snapshot.Clarifications.Any(e => e.Id.ToString("D") == File.ReadAllText(Path.Combine(root, "question.txt"))) &&
        snapshot.Clarifications.Any(e => e.Kind == ClarificationEventKind.Answered) && snapshot.Jobs.Length == 1,
        "restored question identity, answer and deduplication retained");
    Check(snapshot.DraftIntents.Length == 1 && snapshot.DraftEvents is [{ Receipt: null }], "claim-only restore never infers success");
    var digest = snapshot.DraftIntents.Single().Digest;
    Check((await workflow.ReadReviewAsync(workspace, task.Id, owner, run, default))?.ReportDigest ==
        snapshot.DraftIntents.Single().Manifest.ReportDigest, "copied candidate artifact passes digest verification");
    var absent = await workflow.PublishApprovedAsync(workspace, task.Id, owner, run, digest, default);
    Check(absent.State == DraftPublishState.Retry && publisher.Creates == 0 && publisher.Reconciliations == 1 &&
        (await store.ReadAsync()).DraftEvents.Length == 1, "claim with no visible PR stays unresolved without rePOST");
    publisher.Visible = true;
    Check((await workflow.PublishApprovedAsync(workspace, task.Id, owner, run, digest, default)).State == DraftPublishState.Published &&
        publisher.Creates == 0 && publisher.Reconciliations == 2, "read-only reconciliation recovers lost receipt");
    Check((await store.ReadAsync()).DraftEvents.Count(e => e.Receipt is not null) == 1 &&
        (await workflow.PublishApprovedAsync(workspace, task.Id, owner, run, digest, default)).State == DraftPublishState.Published &&
        publisher.Reconciliations == 2, "receipt replay has no second external effect");
    _ = await workflow.ContinueAsync(workspace, task.Id, owner, run, default);
    Check(backend.Calls == 0 && File.ReadAllText(Path.Combine(root, "check-count.txt")) == "1", "restored completed work cannot redispatch");
    await store.TransactAsync(tx => tx.ChangeMembership(workspace, admin, owner,
        tx.FindMembership(workspace, owner)!.Revision, MembershipChange.Disable));
    Check((await workflow.ContinueAsync(workspace, task.Id, owner, run, default)).Status.Status == SchedulingStatus.NotFound &&
        (await workflow.PublishApprovedAsync(workspace, task.Id, owner, run, digest, default)).State == DraftPublishState.Conflict,
        "current membership revocation blocks restored continuation and publication");
    Check(backend.Calls == 0 && publisher.Creates == 0 && publisher.Reconciliations == 2,
        "revocation causes no worker or publisher action");
}
else throw new Exception("Unknown rehearsal phase");
Console.WriteLine($"PASS {phase}: {checks} assertions, 0 failed, 0 skipped");

void Check(bool okay, string label) { if (!okay) throw new Exception("T07 rehearsal: " + label); checks++; }
string Fingerprint(SchedulingSnapshot snapshot) => Convert.ToHexString(SHA256.HashData(Encode(snapshot)));
byte[] Encode(SchedulingSnapshot snapshot) => EncodeSnapshot(snapshot, now);
static byte[] EncodeSnapshot(SchedulingSnapshot snapshot, DateTimeOffset clock) => JsonSerializer.SerializeToUtf8Bytes(
    new SchedulingTransaction(snapshot, clock).Snapshot, RehearsalJson.Default.SchedulingSnapshot);

static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

static byte[] ReadArchiveEvidence(string fixtureRoot, string file)
{
    using var evidence = File.OpenRead(Path.Combine(fixtureRoot, "archive-evidence", file));
    if (evidence.Length is < 1 or > 4 * 1024 * 1024)
        throw new InvalidDataException("Unexpected archive evidence size.");
    var bytes = new byte[(int)evidence.Length];
    evidence.ReadExactly(bytes);
    if (evidence.ReadByte() != -1) throw new InvalidDataException("Archive evidence changed during read.");
    return bytes;
}

static void PrepareArchiveExpectation(string fixtureRoot)
{
    var legacy = ReadArchiveEvidence(fixtureRoot, "source-legacy.json");
    if (Convert.ToHexString(SHA256.HashData(legacy)) != File.ReadAllText(Path.Combine(fixtureRoot, "completed.sha256")))
        throw new InvalidDataException("Historical bytes differ from the pinned completion fingerprint.");
    using var historical = JsonDocument.Parse(legacy, new JsonDocumentOptions { AllowDuplicateProperties = false });
    if (historical.RootElement.ValueKind != JsonValueKind.Object)
        throw new InvalidDataException("Invalid historical snapshot.");
    var historicalFields = historical.RootElement.EnumerateObject().ToDictionary(field => field.Name, field => field.Value);
    string[] expectedFields = ["Accounts", "Jobs", "Reservations", "Settlements", "Clarifications", "MembershipEvents",
        "WorkSources", "DraftEvents", "DraftIntents", "MemberCreditEvents"];
    if (historicalFields.Count != expectedFields.Length ||
        expectedFields.Any(name => !historicalFields.TryGetValue(name, out var value) || value.ValueKind != JsonValueKind.Array))
        throw new InvalidDataException("Historical snapshot shape differs from the pinned format.");

    var snapshot = JsonSerializer.Deserialize(legacy, RehearsalJson.Default.SchedulingSnapshot) ??
        throw new InvalidDataException("Missing historical snapshot.");
    if (snapshot.CurrentRemoteDraftEvidence is { IsEmpty: false } || !snapshot.DraftContinuations.IsDefaultOrEmpty ||
        !snapshot.ProviderPolicies.IsDefaultOrEmpty ||
        snapshot.Accounts.Any(account => account.ManagedCeiling is not null) ||
        snapshot.Clarifications.Any(clarification => clarification.ProviderDispatch is not null))
        throw new InvalidDataException("Historical source cannot provide authority from later migrations.");

    var clock = DateTimeOffset.Parse(File.ReadAllText(Path.Combine(fixtureRoot, "anchor.txt")));
    var expected = EncodeSnapshot(snapshot with
    {
        CurrentRemoteDraftEvidence = ImmutableDictionary<Guid, string>.Empty,
        DraftContinuations = [],
        ProviderPolicies = []
    }, clock);
    using var current = JsonDocument.Parse(expected, new JsonDocumentOptions { AllowDuplicateProperties = false });
    var currentFields = current.RootElement.EnumerateObject().ToDictionary(field => field.Name, field => field.Value);
    if (currentFields.Count != expectedFields.Length + 3 ||
        expectedFields.Any(name => !currentFields.TryGetValue(name, out var value) ||
            !JsonElement.DeepEquals(historicalFields[name], value)) ||
        !EmptyRemoteDraftEvidence() || !EmptyArray("DraftContinuations") || !EmptyArray("ProviderPolicies"))
        throw new InvalidDataException("Cross-version projection did not preserve the complete historical state.");

    using var evidence = new FileStream(Path.Combine(fixtureRoot, "archive-evidence", "source-current.json"), new FileStreamOptions
    {
        Mode = FileMode.CreateNew, Access = FileAccess.Write,
        UnixCreateMode = OperatingSystem.IsWindows() ? null : UnixFileMode.UserRead | UnixFileMode.UserWrite
    });
    evidence.Write(expected);
    evidence.Flush(flushToDisk: true);

    bool EmptyRemoteDraftEvidence() => currentFields.TryGetValue("CurrentRemoteDraftEvidence", out var value) &&
        value.ValueKind == JsonValueKind.Object && !value.EnumerateObject().Any();

    bool EmptyArray(string name) => currentFields.TryGetValue(name, out var value) &&
        value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 0;
}
static ImmutableHashSet<string> Set(params string[] values) => values.ToImmutableHashSet(StringComparer.Ordinal);
ProviderRegistry Registry(bool enabled)
{
    var value = new ProviderRegistry();
    value.Register(new("fixture",
        ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty.Add(ExecutionMode.PureInference, CapabilitySupport.Supported),
        CapabilitySupport.Unknown, CapabilitySupport.Unknown, CapabilitySupport.Unknown, CapabilitySupport.Unknown,
        CapabilitySupport.Unknown, ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
        ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty.Add(ToolIsolationGuarantee.BlocksAllToolExecution, CapabilitySupport.Supported))
        { Funding = ExecutionFunding.Local }, enabled, _ => throw new Exception("Rehearsal must never acquire inference"));
    return value;
}
void Commit(string label) => Git("-C", working, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "commit", "-qm", label);
string Git(params string[] arguments)
{
    var start = new ProcessStartInfo(git) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("GIT_", StringComparison.Ordinal)).ToArray())
        start.Environment.Remove(name);
    var emptyConfig = Path.Combine(root, "empty.gitconfig");
    File.WriteAllText(emptyConfig, "");
    var emptyTemplates = Path.Combine(root, "empty-templates");
    Directory.CreateDirectory(emptyTemplates);
    start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
    start.Environment["GIT_CONFIG_GLOBAL"] = emptyConfig;
    start.Environment["GIT_TEMPLATE_DIR"] = emptyTemplates;
    start.Environment["GIT_ALLOW_PROTOCOL"] = "file";
    start.Environment["GIT_TERMINAL_PROMPT"] = "0";
    foreach (var argument in arguments) start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var result = process.StandardOutput.ReadToEnd();
    _ = process.StandardError.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode != 0) throw new Exception("Synthetic Git fixture operation failed");
    return result.TrimEnd();
}
sealed class Estimate(MemberUsageQuote quote) : IEngineeringWorkflowEstimate { public MemberUsageQuote? Find(ScheduledWork work) => quote; }
sealed class BuildPlans(EngineeringBuildPlan plan) : IEngineeringBuildPlans
{
    public Task<EngineeringBuildPlan?> ResolveAsync(ScheduledWork work, CancellationToken token) => Task.FromResult<EngineeringBuildPlan?>(plan);
    public Task<bool> IsCurrentAsync(EngineeringBuildJob job, CancellationToken token) => Task.FromResult(true);
}
sealed class RehearsalBackend(IAtomicSchedulingStorage store, Guid workspace, Guid owner, string countFile) : IEngineeringBuildBackend
{
    public int Calls;
    public bool ContainmentApproved => true; // Injected synthetic capability; no real containment claim.
    public bool SupportsChecks(ImmutableHashSet<string> checks) => checks.SetEquals(["unit"]);
    public async Task<ImmutableArray<EngineeringCheckEvidence>> ExecuteAsync(EngineeringBuildJob job,
        Func<CancellationToken, Task<bool>> checkpoint, CancellationToken token)
    {
        if (!await checkpoint(token)) return [];
        var balance = await store.TransactAsync(tx => tx.ReadMemberCredit(workspace, owner, owner), token);
        if (balance?.ReservedUsd != 5 || !job.BaseFiles["example.txt"].AsSpan().SequenceEqual("T07_CODE_BEFORE_SENTINEL"u8) ||
            !job.CandidateFiles["example.txt"].AsSpan().SequenceEqual("T07_CODE_AFTER_SENTINEL"u8))
            throw new Exception("Synthetic check did not receive reserved reviewed input");
        Calls++;
        File.WriteAllText(countFile, (int.Parse(File.Exists(countFile) ? File.ReadAllText(countFile) : "0") + 1).ToString());
        return [new("unit", 0)];
    }
}
sealed class LostResponsePublisher(string externalReceipt) : IDraftPublisher
{
    public int Creates;
    public int Reconciliations;
    public bool Visible;
    public async Task<DraftPublishResult> PublishAsync(DraftPublicationIntent intent, Func<CancellationToken, Task<bool>> stillApproved,
        Func<CancellationToken, Task<bool>> claimCreate, CancellationToken token, bool reconcileOnly = false)
    {
        if (!await stillApproved(token)) return new(DraftPublishState.Conflict);
        if (reconcileOnly)
        {
            Reconciliations++;
            if (!Visible) return new(DraftPublishState.Retry);
            if (File.ReadAllText(externalReceipt) != intent.Digest) return new(DraftPublishState.Conflict);
            return new(DraftPublishState.Published, new(17, 3, "https://github.invalid/fixture/repo/pull/3", "draft"));
        }
        if (!await claimCreate(token) || File.Exists(externalReceipt)) throw new Exception("Duplicate simulated publication");
        Creates++;
        File.WriteAllText(externalReceipt, intent.Digest);
        return new(DraftPublishState.Retry); // External effect happened; response acknowledgement was lost.
    }
}
[JsonSerializable(typeof(SchedulingSnapshot))]
internal partial class RehearsalJson : JsonSerializerContext;

sealed class GitHubFixture : HttpMessageHandler
{
    public int Calls;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Calls++;
        if (request.Method != HttpMethod.Get || request.RequestUri?.Scheme != "https" ||
            request.RequestUri.Host != "api.github.com" ||
            request.Headers.Authorization?.Parameter != "T07_GITHUB_CREDENTIAL_SENTINEL" ||
            request.Headers.GetValues("X-GitHub-Api-Version").Single() != "2022-11-28")
            throw new Exception("Synthetic source transport boundary violated");
        var path = request.RequestUri.AbsolutePath;
        string response;
        if (Calls is 1 or 3 && path == "/repos/fixture/repo") response = "{\"id\":42}";
        else if (Calls == 2 && path == "/repos/fixture/repo/issues") response = """
            [{"id":7,"number":7,"repository_url":"https://api.github.com/repos/fixture/repo",
              "title":"T07_TICKET_PAYLOAD_SENTINEL","body":null,"state":"open",
              "created_at":"2026-01-01T00:00:00Z","updated_at":"2026-01-01T00:00:01Z","assignees":[{"id":401}]}]
            """;
        else throw new Exception("Unexpected synthetic source request");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(response, System.Text.Encoding.UTF8, "application/json") });
    }
}
