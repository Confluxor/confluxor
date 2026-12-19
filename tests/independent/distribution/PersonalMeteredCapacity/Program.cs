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
    Check(result.Error == MigrationError.None && result.Committed.Length == 52, "portable migrations applied over verified TLS");
}

const string provider = "metered-fixture";
var owner = Guid.NewGuid();
await using var source = Connect(PostgreSqlConnectionPurpose.TestRuntime);
var store = new PostgreSqlOrchestrationPersistence(source);
var fence = Guid.NewGuid();
if (!await store.AdvanceOwnerFenceAsync(new(owner, fence, null, new('a',64), new('b',64)), default))
    throw new InvalidOperationException("Synthetic owner fence setup failed.");
var claimed = await store.ClaimPersonalWorkspaceAsync(owner, fence, new(Guid.NewGuid(), 0, "Metered ceiling fixture"), () => true, default);
if (claimed is not { Status: SchedulingStatus.Applied, Claim: not null })
    throw new InvalidOperationException("Synthetic personal workspace setup failed.");
var compute = new[] { CapacityScope.Global, CapacityScope.Provider }.SelectMany(scope => new[]
        { ResourceKind.ConcurrentExecutions, ResourceKind.OutputTokens }.Select(kind =>
        new CapacityDefinition(Guid.NewGuid(), scope, scope == CapacityScope.Provider ? provider : null,
            new(kind), kind == ResourceKind.ConcurrentExecutions ? 1 : 100))).ToArray();
var global = new CapacityDefinition(Guid.NewGuid(), CapacityScope.Global, null, new(ResourceKind.MonetarySpend, "USD"), 0.10m);
var route = global with { Id = Guid.NewGuid(), Scope = CapacityScope.Provider, ScopeId = provider, Limit = 0.05m };
var plan = new PersonalExecutionProvisioning(Guid.NewGuid(), claimed.Claim.Workspace, owner, 0.10m,
    [new(provider, ExecutionFunding.MeteredMonetary)], [.. compute]) { MeteredCapacity = [global, route] };
Check(await store.ProvisionPersonalExecutionAsync(plan with { MeteredCapacity = [global] }, () => true, default) == SchedulingStatus.Denied &&
      await store.ProvisionPersonalExecutionAsync(plan with { MeteredCapacity = [global, route with { ScopeId = "foreign" }] }, () => true, default) ==
          SchedulingStatus.Denied && (await store.ReadAsync()).Accounts.IsEmpty, "partial and foreign provider funding are denied");
Check(await store.ProvisionPersonalExecutionAsync(plan with { MemberUsd = 0 }, () => true, default) == SchedulingStatus.Denied &&
      await store.ProvisionPersonalExecutionAsync(plan with { MeteredCapacity = [global with { Limit = 0.11m }, route] }, () => true, default) ==
          SchedulingStatus.Denied, "funding must be explicit and caps cannot exceed the member allowance");
var checks = 0;
Check(await store.ProvisionPersonalExecutionAsync(plan, () => ++checks < 4, default) == SchedulingStatus.Denied &&
      (await store.ReadAsync()).Accounts.IsEmpty, "revoked approval rolls back every account");
Check(await store.ProvisionPersonalExecutionAsync(plan, () => true, default) == SchedulingStatus.Applied &&
      (await store.ReadAsync()).Accounts.Length == 7, "paired, bounded funding persists atomically with compute and member capacity");
Check(await store.ProvisionPersonalExecutionAsync(plan with { MeteredCapacity = [route, global] }, () => true, default) == SchedulingStatus.AlreadyApplied &&
      await store.ProvisionPersonalExecutionAsync(plan with { MeteredCapacity = [global, route with { Limit = 0.07m }] }, () => true, default) ==
      SchedulingStatus.Conflict, "reordering replays and capacity expansion conflicts with existing approval");
var scheduler = new DurableScheduling(store);
var now = DateTimeOffset.UtcNow;
now = now.AddTicks(-(now.UtcTicks % TimeSpan.TicksPerMicrosecond));
var work = new ScheduledWork(Guid.NewGuid(), provider, Guid.NewGuid().ToString("D"), null, "fixture", "v1",
    ExecutionFunding.MeteredMonetary, [new(new(ResourceKind.OutputTokens), 1), new(new(ResourceKind.MonetarySpend,"USD"),0.06m)], now);
await store.RegisterTaskAsync(new TaskMetadata(work.TaskId, work.ProjectId, now), default);
Check((await scheduler.EnqueueAsync(work)).Status == SchedulingStatus.Applied &&
      (await scheduler.AcquireAsync(work.Id, "verifier", Guid.NewGuid(), TimeSpan.FromMinutes(1))).Reason == SchedulingReason.CapacityExhausted &&
      (await store.ReadAsync()).Accounts.All(account => account.Reserved == 0 && account.Consumed == 0),
      "the existing scheduler refuses demand above the provider ceiling without monetary effects");
Console.WriteLine($"Personal metered capacity: {count} passed, 0 failed, 0 skipped.");

void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    count++;
    Console.WriteLine("PASS " + message);
}
