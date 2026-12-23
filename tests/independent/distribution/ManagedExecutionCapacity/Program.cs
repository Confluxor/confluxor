using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Persistence;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;

if (args is not [var portText, var anchor] || !int.TryParse(portText, out var port))
    throw new ArgumentException("Supply the private fixture PostgreSQL port and exact TLS anchor.");
var count = 0;
var password = Console.ReadLine() ?? throw new InvalidOperationException("Expected fixture password on standard input.");
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
var database = PostgreSqlDeploymentIdentity.Orchestrix;
PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, database, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, Database = database.Test.Database, RootCertificateFile = anchor,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? database.Test.Migrator : database.Test.Runtime
}, password);
await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration))
{
    var result = await new MigrationRunner(MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1))
        .RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true));
    Check(result.Error == MigrationError.None && result.Committed.Length == 57, "portable migrations applied over verified TLS");
}

var workspace = Guid.NewGuid();
var administrator = Guid.NewGuid();
var foreignWorkspace = Guid.NewGuid();
var foreignAdmin = Guid.NewGuid();
const string provider = "fixture";
var limits = new[] { CapacityScope.Global, CapacityScope.Provider }.SelectMany(scope =>
    new[] { ResourceKind.ConcurrentExecutions, ResourceKind.OutputTokens }.Select(kind => new CapacityDefinition(
        Guid.NewGuid(), scope, scope == CapacityScope.Provider ? provider : null, new(kind),
        kind == ResourceKind.ConcurrentExecutions ? 1 : 100))).ToArray();
var plan = new ManagedExecutionCapacity(workspace, administrator, [new(provider, ExecutionFunding.Local)], [.. limits]);
await using (var source = Connect(PostgreSqlConnectionPurpose.TestRuntime))
{
    var store = new PostgreSqlOrchestrationPersistence(source);
    var bootstrapped = await store.TransactAsync(tx =>
        tx.BootstrapWorkspace(workspace, administrator) == SchedulingStatus.Applied &&
        tx.BootstrapWorkspace(foreignWorkspace, foreignAdmin) == SchedulingStatus.Applied);
    Check(bootstrapped, "two managed workspaces use production membership persistence");
    Check(await store.ProvisionManagedExecutionAsync(plan, () => false, default) == SchedulingStatus.Denied &&
          await store.ProvisionManagedExecutionAsync(plan with { Workspace = foreignWorkspace }, () => true, default) == SchedulingStatus.Denied &&
          await store.ProvisionManagedExecutionAsync(plan with { Administrator = foreignAdmin }, () => true, default) == SchedulingStatus.Denied &&
          (await store.ReadAsync()).Accounts.IsEmpty, "withdrawal and foreign workspace or administrator denied without accounts");
    Check(await store.ProvisionManagedExecutionAsync(plan with { Capacity = [.. limits.Take(3)] }, () => true, default) == SchedulingStatus.Denied &&
          await store.ProvisionManagedExecutionAsync(plan with { Capacity = [.. limits, new(Guid.NewGuid(), CapacityScope.Global, null,
              new(ResourceKind.MonetarySpend,"USD"), 1)] }, () => true, default) == SchedulingStatus.Denied &&
          (await store.ReadAsync()).Accounts.IsEmpty, "partial or USD-bearing compute plan denied");
    Check((await new DurableScheduling(store).ConfigureAsync(limits[0])).Status == SchedulingStatus.Applied, "existing partial state retained");
    Check(await store.ProvisionManagedExecutionAsync(plan with { Capacity = [limits[0] with { Limit = 2 }, .. limits.Skip(1)] },
        () => true, default) == SchedulingStatus.Conflict && (await store.ReadAsync()).Accounts.Length == 1,
        "conflicting matching account leaves other durable limits untouched");
    var checks = 0;
    Check(await store.ProvisionManagedExecutionAsync(plan, () => ++checks < 4, default) == SchedulingStatus.Denied &&
          (await store.ReadAsync()).Accounts.Length == 1, "commit-time policy withdrawal rolls back compute provisioning");
    var outcomes = await Task.WhenAll(store.ProvisionManagedExecutionAsync(plan, () => true, default),
        store.ProvisionManagedExecutionAsync(plan, () => true, default));
    Check(outcomes.Count(outcome => outcome == SchedulingStatus.Applied) == 1 &&
        outcomes.Count(outcome => outcome == SchedulingStatus.AlreadyApplied) == 1, "concurrent identical plans converge");
}
await using (var source = Connect(PostgreSqlConnectionPurpose.TestRuntime))
{
    var store = new PostgreSqlOrchestrationPersistence(source);
    var snapshot = await store.ReadAsync();
    Check(snapshot is { Accounts.Length: 4, MemberCreditEvents.IsEmpty: true } &&
        snapshot.Accounts.All(account => limits.Contains(account.Definition)) &&
        await store.ProvisionManagedExecutionAsync(plan with { Capacity = [.. limits.Reverse()] }, () => true, default) ==
            SchedulingStatus.AlreadyApplied, "restart replay retains exact compute and grants no member funding");
    Check(await store.TransactAsync(tx => tx.ChangeMemberCredit(workspace, administrator, administrator,
        new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 0, "explicit synthetic zero allowance"))) == SchedulingStatus.Applied &&
        (await store.ReadAsync()).MemberCreditEvents.Single().Command.Usd == 0,
        "only the separately authorized existing credit operation creates an allowance");
    var now = DateTimeOffset.UtcNow;
    now = now.AddTicks(-(now.UtcTicks % TimeSpan.TicksPerMicrosecond));
    ScheduledWork Work(decimal tokens) => new(Guid.NewGuid(), provider, Guid.NewGuid().ToString("D"), null,
        "fixture", "v1", ExecutionFunding.Local, [new(new(ResourceKind.OutputTokens), tokens)], now);
    var first = Work(10);
    var second = Work(10);
    var oversized = Work(101);
    var scheduler = new DurableScheduling(store);
    foreach (var work in new[] { first, second, oversized })
    {
        await store.RegisterTaskAsync(new TaskMetadata(work.TaskId, work.ProjectId, now), default);
        if ((await scheduler.EnqueueAsync(work)).Status != SchedulingStatus.Applied)
            throw new InvalidOperationException("Fixture registration did not enqueue.");
    }
    Task<SchedulingResult> Acquire(ScheduledWork work) =>
        scheduler.AcquireAsync(work.Id, "verifier", Guid.NewGuid(), TimeSpan.FromMinutes(1));
    Check((await Acquire(oversized)).Reason == SchedulingReason.CapacityExhausted &&
          (await Acquire(first)).Status == SchedulingStatus.Applied &&
          (await Acquire(second)).Reason == SchedulingReason.CapacityExhausted,
          "managed output and concurrency limits constrain the existing scheduler");
    var extra = new CapacityDefinition(Guid.NewGuid(), CapacityScope.Global, null, new(ResourceKind.InputTokens), 100);
    Check(await store.ProvisionManagedExecutionAsync(plan with { Capacity = [.. plan.Capacity, extra] }, () => true, default) ==
          SchedulingStatus.Conflict && !(await store.ReadAsync()).Accounts.Any(account => account.Definition.Id == extra.Id),
          "new limits cannot be added over a live lease");
}
Console.WriteLine($"Managed execution capacity: {count} passed, 0 failed, 0 skipped.");

void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    count++;
    Console.WriteLine("PASS " + message);
}
