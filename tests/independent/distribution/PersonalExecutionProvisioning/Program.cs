using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Persistence;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;

if (args is not [var portText, var anchor] || !int.TryParse(portText, out var port))
    throw new ArgumentException("Supply the private fixture PostgreSQL port and exact TLS anchor.");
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
    Check(result.Error == MigrationError.None && result.Committed.Length == 61, "portable migrations applied over verified TLS");
}

var owner = Guid.NewGuid();
const string provider = "synthetic-local";
var accountDefinitions = new[] { CapacityScope.Global, CapacityScope.Provider }.SelectMany(scope =>
    new[] { ResourceKind.ConcurrentExecutions, ResourceKind.OutputTokens }.Select(kind => new CapacityDefinition(
        Guid.NewGuid(), scope, scope == CapacityScope.Provider ? provider : null, new(kind),
        kind == ResourceKind.ConcurrentExecutions ? 1 : 40960)))
    // The plan approves a provider slot only; the global one that a verification also needs is derived from it.
    .Append(new(Guid.NewGuid(), CapacityScope.Provider, provider, new(ResourceKind.LocalComputeSlots), 2)).ToArray();
PersonalExecutionProvisioning plan;
await using (var source = Connect(PostgreSqlConnectionPurpose.TestRuntime))
{
    var store = new PostgreSqlOrchestrationPersistence(source);
    var fence = Guid.NewGuid();
    Check(await store.AdvanceOwnerFenceAsync(new(owner, fence, null, new('a', 64), new('b', 64)), default),
        "native owner fence established through production persistence");
    var claim = await store.ClaimPersonalWorkspaceAsync(owner, fence, new(Guid.NewGuid(), 0, "Provisioning fixture"), () => true, default);
    Check(claim is { Status: SchedulingStatus.Applied, Claim: not null }, "personal workspace claimed through production persistence");
    plan = new(Guid.NewGuid(), claim.Claim!.Workspace, owner, 0, [new(provider, ExecutionFunding.Local)], [.. accountDefinitions]);
    Check(await store.ProvisionPersonalExecutionAsync(plan, () => false, default) == SchedulingStatus.Denied &&
          await store.ProvisionPersonalExecutionAsync(plan with { Workspace = Guid.NewGuid() }, () => true, default) == SchedulingStatus.Denied &&
          await store.ProvisionPersonalExecutionAsync(plan with { Owner = Guid.NewGuid() }, () => true, default) == SchedulingStatus.Denied &&
          (await store.ReadAsync()).Accounts.IsEmpty, "withdrawn approval and foreign owner or workspace leave no accounts");

    Check(await store.ProvisionPersonalExecutionAsync(plan with { Capacity = [accountDefinitions[0]] }, () => true, default) ==
          SchedulingStatus.Denied && (await store.ReadAsync()).Accounts.IsEmpty,
          "incomplete plan refuses before creating durable rows");

    // Model a legacy partial state using the existing production capacity operation.
    var scheduler = new DurableScheduling(store);
    Check((await scheduler.ConfigureAsync(accountDefinitions[0])).Status == SchedulingStatus.Applied, "partial configured state retained");
    var conflict = plan with { Capacity = [.. plan.Capacity.Select(account => account.Id == accountDefinitions[0].Id
        ? account with { Limit = 2 } : account)] };
    Check(await store.ProvisionPersonalExecutionAsync(conflict, () => true, default) == SchedulingStatus.Conflict &&
          (await store.ReadAsync()) is { Accounts.Length: 1, MemberCreditEvents.IsEmpty: true },
          "conflicting partial configuration refuses atomically without enrollment");

    var checks = 0;
    Check(await store.ProvisionPersonalExecutionAsync(plan, () => ++checks < 4, default) == SchedulingStatus.Denied &&
          (await store.ReadAsync()) is { Accounts.Length: 1, MemberCreditEvents.IsEmpty: true },
          "withdrawal before commit rolls back remaining accounts and allowance");

    var outcomes = await Task.WhenAll(
        store.ProvisionPersonalExecutionAsync(plan, () => true, default),
        store.ProvisionPersonalExecutionAsync(plan, () => true, default));
    Check(outcomes.Count(status => status == SchedulingStatus.Applied) == 1 &&
          outcomes.Count(status => status == SchedulingStatus.AlreadyApplied) == 1,
          "concurrent provisioning applies once and replays once");
}
await using (var source = Connect(PostgreSqlConnectionPurpose.TestRuntime))
{
    var store = new PostgreSqlOrchestrationPersistence(source);
    var snapshot = await store.ReadAsync();
    Check(snapshot is { Accounts.Length: 7, MemberCreditEvents.Length: 1 } &&
        snapshot.Accounts.Single(account => account.Definition is { Scope: CapacityScope.Global, Resource.Kind: ResourceKind.LocalComputeSlots })
            .Definition is { ScopeId: null, Limit: 2, InitialConsumed: 0, StartsAt: null, EndsAt: null } &&
        snapshot.MemberCreditEvents[0].Command.Usd == 0 &&
        snapshot.Accounts.Where(account => account.Definition.Resource.Kind == ResourceKind.MemberAllowanceUsd)
            .All(account => account.Definition.Limit == 0 && account.Reserved == 0 && account.Consumed == 0) &&
        await store.ProvisionPersonalExecutionAsync(plan, () => true, default) == SchedulingStatus.AlreadyApplied,
        "restart retains the approved compute limits, one global slot account within them and one zero-dollar enrollment");
    Check(await store.ProvisionPersonalExecutionAsync(plan with { MemberUsd = 1 }, () => true, default) == SchedulingStatus.Denied,
        "provisioning replay cannot add spending authority");
    var changedProvider = "different-local";
    var extended = plan with
    {
        Providers = plan.Providers.Add(new(changedProvider, ExecutionFunding.Local)),
        Capacity = plan.Capacity.AddRange(plan.Capacity.Where(account => account.Scope == CapacityScope.Provider)
            .Select(account => account with { Id = Guid.NewGuid(), ScopeId = changedProvider }))
    };
    Check(await store.ProvisionPersonalExecutionAsync(extended, () => true, default) == SchedulingStatus.Conflict &&
        await store.ProvisionPersonalExecutionAsync(plan with { Capacity = [.. plan.Capacity.Reverse()] }, () => true, default) ==
            SchedulingStatus.AlreadyApplied && (await store.ReadAsync()).Accounts.Length == 7,
        "reordered exact plan replays while a changed declaration cannot extend the same approval");
    var now = DateTimeOffset.UtcNow;
    now = now.AddTicks(-(now.UtcTicks % TimeSpan.TicksPerMicrosecond));
    ScheduledWork Work(decimal tokens, ExecutionFunding funding = ExecutionFunding.Local) => new(
        Guid.NewGuid(), provider, Guid.NewGuid().ToString("D"), null, "fixture", "v1", funding,
        funding == ExecutionFunding.Local ? [new(new(ResourceKind.OutputTokens), tokens), new(new(ResourceKind.LocalComputeSlots), 1)]
            : [new(new(ResourceKind.OutputTokens), tokens)], now);
    var schedule = new DurableScheduling(store);
    var first = Work(8192);
    var second = Work(8192);
    var excessive = Work(50000);
    foreach (var work in new[] { first, second, excessive })
        await store.RegisterTaskAsync(new TaskMetadata(work.TaskId, work.ProjectId, now), default);
    Check((await schedule.EnqueueAsync(first)).Status == SchedulingStatus.Applied &&
          (await schedule.EnqueueAsync(second)).Status == SchedulingStatus.Applied &&
          (await schedule.EnqueueAsync(excessive)).Status == SchedulingStatus.Applied,
        "production scheduler accepts disposable bounded work");
    Check((await schedule.AcquireAsync(excessive.Id, "verifier", Guid.NewGuid(), TimeSpan.FromMinutes(1))).Reason ==
          SchedulingReason.CapacityExhausted, "output-token limits continue to refuse oversized demand");
    var monetaryWork = Work(8192, ExecutionFunding.MeteredMonetary) with
    {
        Resources = [new(new(ResourceKind.OutputTokens), 8192), new(new(ResourceKind.MonetarySpend,"USD"), 1)]
    };
    await store.RegisterTaskAsync(new TaskMetadata(monetaryWork.TaskId, monetaryWork.ProjectId, now), default);
    Check((await schedule.EnqueueAsync(monetaryWork)).Status == SchedulingStatus.Applied &&
          (await schedule.AcquireAsync(monetaryWork.Id, "verifier", Guid.NewGuid(), TimeSpan.FromMinutes(1))).Reason ==
          SchedulingReason.MissingCapacity, "compute provisioning supplies no paid funding capacity");
    Check((await schedule.AcquireAsync(first.Id, "verifier", Guid.NewGuid(), TimeSpan.FromMinutes(1))).Status == SchedulingStatus.Applied &&
          (await schedule.AcquireAsync(second.Id, "verifier", Guid.NewGuid(), TimeSpan.FromMinutes(1))).Reason ==
          SchedulingReason.CapacityExhausted, "global and provider concurrency limit competing leases");
}
Console.WriteLine("Personal execution provisioning: 16 passed, 0 failed, 0 skipped.");

static void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name);
}
