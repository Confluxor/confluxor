using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;

if (args is not [var port, var ca] || !int.TryParse(port, out var portNumber) || portNumber is < 1024 or > 65535 ||
    !Path.IsPathFullyQualified(ca) || !File.Exists(ca))
    throw new ArgumentException("Supply the isolated PostgreSQL fixture port and absolute TLS certificate.");
var password = Console.ReadLine() ?? throw new InvalidOperationException("Missing disposable fixture password.");
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
var token = deadline.Token;
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
var deployment = PostgreSqlDeploymentIdentity.Orchestrix;
PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose, string application) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, deployment, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = portNumber, RootCertificateFile = ca, Database = deployment.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? deployment.Test.Migrator : deployment.Test.Runtime,
    RequireDecisionRetention = purpose == PostgreSqlConnectionPurpose.TestRuntime, ApplicationName = application
}, password);

await using (var migrate = Connect(PostgreSqlConnectionPurpose.TestMigration, "v041-capacity-migrate"))
{
    var catalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1);
    var result = await new MigrationRunner(catalog).RunAsync(migrate, new(MigrationAction.Apply, AllowMigration: true), token);
    Need(result.Error == MigrationError.None &&
        result.Committed.Select(entry => (entry.Id, entry.Checksum))
            .SequenceEqual(catalog.Migrations.Select(entry => (entry.Id, entry.Checksum))),
        "Exact migrations must apply through the isolated migrator role.");
}

const string provider = "local-fixture";
var shared = new ResourceKey(ResourceKind.ConcurrentExecutions);
var output = new ResourceKey(ResourceKind.OutputTokens);
var allowanceOne = Guid.NewGuid();
var allowanceTwo = Guid.NewGuid();
var workspace = Guid.NewGuid();
var first = Guid.NewGuid();
var second = Guid.NewGuid();
await using var firstSource = Connect(PostgreSqlConnectionPurpose.TestRuntime, "v041-capacity-first");
await using var secondSource = Connect(PostgreSqlConnectionPurpose.TestRuntime, "v041-capacity-second");
var store = new PostgreSqlOrchestrationPersistence(firstSource);
var scheduler = new DurableScheduling(store);
var contender = new DurableScheduling(new PostgreSqlOrchestrationPersistence(secondSource));
await store.TransactAsync(tx =>
{
    Need(tx.BootstrapWorkspace(workspace, first) == SchedulingStatus.Applied &&
        tx.ChangeMembership(workspace, first, second, 0, MembershipChange.Invite) == SchedulingStatus.Applied &&
        tx.ChangeMembership(workspace, second, second, 1, MembershipChange.Accept) == SchedulingStatus.Applied &&
        tx.ChangeMemberCredit(workspace, first, first, new(allowanceOne, MemberCreditChange.EnrolPilot, 1, "Fixture")) == SchedulingStatus.Applied &&
        tx.ChangeMemberCredit(workspace, first, second, new(allowanceTwo, MemberCreditChange.EnrolPilot, 1, "Fixture")) == SchedulingStatus.Applied,
        "Both members need exact independent allowance accounts.");
    return true;
}, token);
foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
foreach (var resource in new[] { shared, output })
    Need((await scheduler.ConfigureAsync(new(Guid.NewGuid(), scope, scope == CapacityScope.Provider ? provider : null,
        resource, resource == shared ? 2 : 10), token)).Status == SchedulingStatus.Applied,
        "Bound compute accounts explicitly at both shared scopes.");

var firstRun = await RegisterAsync(first);
var duplicateMemberRun = await RegisterAsync(first);
var race = await Task.WhenAll(AcquireAsync(scheduler, firstRun), AcquireAsync(contender, duplicateMemberRun));
var winner = race.Single(result => result.Status == SchedulingStatus.Applied).Job!.Work.Id;
var waiting = race.Single(result => result.Job?.Work.Id != winner);
Need(waiting is { Status: SchedulingStatus.Deferred, Reason: SchedulingReason.CapacityExhausted,
    RefusedResource.Kind: ResourceKind.MemberAllowanceUsd }, "The parallel same-member claim must fail on member allowance while shared capacity remains.");
var reserved = await store.ReadAsync(token);
Need(reserved.Accounts.Single(account => account.Definition.Id == allowanceOne).Reserved == 1 &&
    reserved.Accounts.Single(account => account.Definition.Id == allowanceTwo).Reserved == 0 &&
    reserved.Accounts.Where(account => account.Definition.Resource == shared).All(account => account.Reserved == 1) &&
    reserved.Reservations.Count(row => row.Held > 0) == 5,
    "Only the winning claim may place its complete cross-scope holds.");
Console.WriteLine("PASS Concurrent same-member claims reserve once without consuming the second member allowance");

var independent = await RegisterAsync(second);
Need((await AcquireAsync(contender, independent)).Status == SchedulingStatus.Applied, "A different member can use the remaining slot.");
var full = await store.ReadAsync(token);
Need(full.Accounts.Where(account => account.Definition.Resource == shared).All(account => account.Reserved == 2) &&
    full.Accounts.Where(account => account.Definition.Resource.Kind == ResourceKind.MemberAllowanceUsd).All(account => account.Reserved == 1) &&
    full.Jobs.Count(job => job.State == ScheduledState.Leased) == 2, "Both shared limits and the separate member ceilings must be fully held.");
var cancelled = await Task.WhenAll(scheduler.CancelAsync(winner, token), contender.CancelAsync(winner, token));
Need(cancelled.Count(result => result.Status == SchedulingStatus.Applied) == 1 &&
    cancelled.Count(result => result.Status == SchedulingStatus.AlreadyApplied) == 1 &&
    (await store.ReadAsync(token)).Reservations.Where(row => row.JobId == independent).All(row => row.Held > 0),
    "Concurrent exact cancellation must release one lease without disturbing the other member.");
Console.WriteLine("PASS Shared compute reaches both ceilings and racing cancellation preserves the other member holds");

await using var restarted = Connect(PostgreSqlConnectionPurpose.TestRuntime, "v041-capacity-reopened");
var reopenedStore = new PostgreSqlOrchestrationPersistence(restarted);
var reopened = new DurableScheduling(reopenedStore);
var resumed = await AcquireAsync(reopened, waiting.Job!.Work.Id);
Need(resumed.Status == SchedulingStatus.Applied && resumed.Job?.Claims == 1 &&
    (await reopened.CancelAsync(winner, token)).Status == SchedulingStatus.AlreadyApplied,
    "Fresh runtime observes the released slot and original member allowance once.");
Need((await reopened.CancelAsync(waiting.Job.Work.Id, token)).Status == SchedulingStatus.Applied &&
    (await reopened.CancelAsync(independent, token)).Status == SchedulingStatus.Applied, "Cleanly release both remaining leases.");
var final = await store.ReadAsync(token);
Need(final.Jobs.Length == 3 && final.Jobs.All(job => job.State == ScheduledState.Cancelled && job.Claims == 1 && job.DispatchId is null) &&
    final.Reservations.Length == 15 && final.Reservations.All(row => row.Held == 0 && row.Actual == 0) &&
    final.Accounts.All(account => account.Reserved == 0 && account.Consumed == 0) && final.Settlements.IsEmpty,
    "No cancellations or replays may create dispatch, consumption, outstanding holds or settlements.");
Console.WriteLine("PASS Reopened runtime reuses exact released capacity and finishes without duplicate effects or charges");
Console.WriteLine("PASS V04.1 PostgreSQL shared member capacity (3 checks)");

async Task<Guid> RegisterAsync(Guid member)
{
    var id = Guid.NewGuid();
    var at = DateTimeOffset.UtcNow;
    at = at.AddTicks(-(at.Ticks % TimeSpan.TicksPerMicrosecond));
    var task = Guid.NewGuid().ToString("D");
    Need(await store.RegisterTaskAsync(new TaskMetadata(task, null, at), token) == PersistenceWriteResult.Applied,
        "The fixture needs the same durable task registration as stock admission.");
    var work = new ScheduledWork(id, provider, task, null, "deterministic", "v1", ExecutionFunding.Local, [new(output, 1)], at.AddSeconds(-2));
    var scope = new StepInputScope(workspace.ToString("D"), task, "v1");
    var rule = new StepInputRequirement("revision", "Which source revision applies?", TimeSpan.FromMinutes(5),
        [new(ContextOrigin.Repository, "fixture-source")], ["v1"]);
    var known = new StepInputEvidence(scope, "revision", "v1", new(ContextOrigin.Repository, "fixture-source", at.AddSeconds(-2), "v1"));
    var inputs = new ScheduledStepInputs(new(1, "v1", "analyze", WorkflowMode.Analyze, [WorkflowBoundary.Enqueue], [rule]),
        new(scope, member, member, []), "fixture", [known])
    {
        UsageQuote = new("zero-settlement-fixture", at.AddMinutes(-1), at.AddMinutes(10), 1, true)
    };
    var admitted = await scheduler.EnqueueWorkspaceAsync(work, inputs, token);
    Need(admitted.Status == SchedulingStatus.Applied,
        $"Admit ordinary scoped work through the canonical scheduler. Observed {admitted.Status}/{admitted.Reason}.");
    return id;
}

Task<SchedulingResult> AcquireAsync(DurableScheduling worker, Guid id) =>
    worker.AcquireAsync(id, "fixture-worker", Guid.NewGuid(), TimeSpan.FromSeconds(30), token);

static void Need(bool predicate, string explanation)
{
    if (!predicate) throw new InvalidOperationException(explanation);
}
