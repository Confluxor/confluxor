#:property PublishAot=false
#:project ../../../src/Orchestrix.Core/Orchestrix.Core.csproj
#:project ../../../src/Orchestrix.Persistence.PostgreSql/Orchestrix.Persistence.PostgreSql.csproj
using System.Collections.Immutable;
using System.Text.Json;
using Npgsql;
using Orchestrix.Core;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

var passed = 0; var failed = 0;
await Test("BothLineagesHaveTwelveOrderedImmutableMigrations", () =>
{
    Check(MigrationCatalog.LoadEmbedded().Migrations.Select(x => x.Id).SequenceEqual([1L, 2L, 3L, 4L, 5L, 6L, 7L, 8L, 9L, 10L, 11L, 12L, 13L, 14L]));
    Check(MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1).Migrations.Select(x => x.Id).SequenceEqual([1001L, 1002L, 1003L, 1004L, 1005L, 1006L, 1007L, 1008L, 1009L, 1010L, 1011L, 1012L, 1013L, 1014L]));
    return Task.CompletedTask;
});
await Test("SchedulingDdlIsIdenticalAcrossIdentityAdapters", () =>
{
    var legacy = MigrationCatalog.LoadEmbedded().Migrations[2].Sql;
    var portable = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1).Migrations[2].Sql;
    Check(legacy.Split("DO $privileges$")[0] == portable.Split("DO $privileges$")[0]);
    Check(!portable.Contains("orchestrator_test") && portable.Contains("current_setting('orchestrix.runtime_role')"));
    return Task.CompletedTask;
});
await Test("RuntimeStoreRejectsMigrationAuthority", async () =>
{
    await using var source = new PostgreSqlConnectionSource(Options(PostgreSqlDeploymentIdentity.Orchestrix,
        PostgreSqlMigrationLineage.PortableV1, PostgreSqlConnectionPurpose.TestMigration, 65432), "synthetic-unused");
    try { _ = new PostgreSqlOrchestrationPersistence(source); }
    catch (ArgumentException) { return; }
    throw new InvalidOperationException();
});
if (args.Length != 0)
{
    if (args.Length != 2 || args[0] != "--fresh-isolated-test" || !int.TryParse(args[1], out var port) || port is < 1024 or > 65535)
        return 2;
    // Explicit opt-in only. Synthetic fixture credentials arrive over stdin, never arguments/logs.
    var credentials = JsonSerializer.Deserialize<FixtureCredentials>(await Console.In.ReadLineAsync() ?? "")!;
    foreach (var lineage in new[] { PostgreSqlMigrationLineage.Legacy, PostgreSqlMigrationLineage.PortableV1 })
    {
        var identity = lineage == PostgreSqlMigrationLineage.Legacy ? PostgreSqlDeploymentIdentity.Legacy : PostgreSqlDeploymentIdentity.Orchestrix;
        await using var migrationSource = new PostgreSqlConnectionSource(Options(identity, lineage, PostgreSqlConnectionPurpose.TestMigration, port), credentials.Migrator);
        await using var runtimeSource = new PostgreSqlConnectionSource(Options(identity, lineage, PostgreSqlConnectionPurpose.TestRuntime, port), credentials.Runtime);
        var store = new PostgreSqlOrchestrationPersistence(runtimeSource); var service = new DurableScheduling(store);
        var prefix = lineage.ToString() + "/";
        await Test(prefix + "FreshMigrationReplayAndChecksumValidation", async () =>
        {
            var runner = new MigrationRunner(MigrationCatalog.LoadEmbedded(lineage));
            var plan = await runner.RunAsync(migrationSource, new(MigrationAction.Plan));
            Check(plan.Error == MigrationError.None && plan.Plan!.Pending.Length == 14);
            var apply = await runner.RunAsync(migrationSource, new(MigrationAction.Apply, AllowMigration: true));
            if (apply.Error != MigrationError.None) throw new InvalidOperationException($"Migration {apply.Error} at {apply.FailedMigrationId}");
            Check(apply.Committed.Length == 14);
            var replay = await runner.RunAsync(migrationSource, new(MigrationAction.Apply, AllowMigration: true));
            Check(replay.Error == MigrationError.None && replay.Committed.IsEmpty && replay.Plan!.Applied.Length == 14);
        });
        if (failed != 0) break;
        var at = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
        await Test(prefix + "AtomicSetupAndQueueReplay", async () =>
        {
            Check(await store.RegisterTaskAsync(new("b-task", null, at), default) == PersistenceWriteResult.Applied);
            foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
            {
                var scopedId = scope == CapacityScope.Provider ? "synthetic" : null;
                Check((await service.ConfigureAsync(new(Guid.NewGuid(), scope, scopedId, new(ResourceKind.ConcurrentExecutions), 2))).Status == SchedulingStatus.Applied);
                Check((await service.ConfigureAsync(new(Guid.NewGuid(), scope, scopedId, Money(), 100))).Status == SchedulingStatus.Applied);
            }
            async Task<long> Version()
            {
                await using var connection = await runtimeSource.OpenConnectionAsync();
                await using var command = new NpgsqlCommand("SELECT version FROM orchestration.scheduler_state WHERE singleton", connection);
                return (long)(await command.ExecuteScalarAsync())!;
            }
            var emptyVersion = await Version();
            Check((await service.EligibleAsync()).IsEmpty && await service.RecoverAsync() == 0);
            Check(!await store.MayHaveWorkAsync(SchedulingProbe.Engineering, default));
            Check(await Version() == emptyVersion);
            var work = Work(at); Check((await service.EnqueueAsync(work)).Status == SchedulingStatus.Applied);
            var queuedVersion = await Version();
            Check(queuedVersion == emptyVersion + 1);
            Check(await store.MayHaveWorkAsync(SchedulingProbe.Eligible, default));
            Check((await store.ReadCheckpointAsync(work.Id, 0, default)).Job?.Work.Id == work.Id);
            Check((await service.EnqueueAsync(work)).Status == SchedulingStatus.AlreadyApplied);
            Check((await service.EnqueueAsync(work with { WorkVersion = "changed" })).Status == SchedulingStatus.Conflict);
            Check(await Version() == queuedVersion);
        });
        await Test(prefix + "TwoPoolsCompeteWithoutOversubscription", async () =>
        {
            await using var otherSource = new PostgreSqlConnectionSource(Options(identity, lineage, PostgreSqlConnectionPurpose.TestRuntime, port), credentials.Runtime);
            var other = new DurableScheduling(new PostgreSqlOrchestrationPersistence(otherSource));
            var work = Enumerable.Range(0, 20).Select(_ => Work(at)).ToArray();
            foreach (var item in work) await service.EnqueueAsync(item);
            var outcomes = await Task.WhenAll(work.Select((item, index) => (index % 2 == 0 ? service : other)
                .AcquireAsync(item.Id, "worker", Guid.NewGuid(), TimeSpan.FromSeconds(30))));
            Check(outcomes.Count(x => x.Status == SchedulingStatus.Applied) == 2);
            var snapshot = await service.ReadAsync();
            Check(snapshot.Accounts.Where(x => x.Definition.Resource.Kind == ResourceKind.ConcurrentExecutions).All(x => x.Reserved == 2));
            foreach (var job in snapshot.Jobs.Where(x => x.State == ScheduledState.Leased)) await service.CancelAsync(job.Work.Id);
        });
        await Test(prefix + "RollbackIncludesEarlierAccountWrite", async () =>
        {
            var accountId = Guid.NewGuid();
            try
            {
                await store.TransactAsync(tx =>
                {
                    tx.Configure(new(accountId, CapacityScope.Project, "isolated", Money(), 10));
                    return tx.Enqueue(Work(at) with { TaskId = "not-registered" });
                });
                throw new InvalidOperationException("Expected rollback.");
            }
            catch (PostgreSqlPersistenceException e) { Check(!e.CommitMayHaveSucceeded); }
            Check(!(await service.ReadAsync()).Accounts.Any(x => x.Definition.Id == accountId));
        });
        await Test(prefix + "UnknownUsageAndIdempotentLateSettlement", async () =>
        {
            var job = await Lease(service, at); await service.DispatchAsync(job.Lease!, Guid.NewGuid());
            var unknown = new SettlementEvidence(Guid.NewGuid(), job.Work.Id, true, [new(Money(), null)], "receipt:unknown");
            Check((await service.SettleAsync(job.Lease!, unknown)).Job!.State == ScheduledState.ReconciliationRequired);
            var snapshot = await service.ReadAsync();
            Check(snapshot.Accounts.Where(x => x.Definition.Resource == Money()).All(x => x.Reserved == 4 && x.Consumed == 0));
            var known = unknown with { Id = Guid.NewGuid(), Observations = [new(Money(), 3)], EvidenceReference = "receipt:confirmed" };
            Check((await service.ReconcileAsync(known)).Job!.State == ScheduledState.Completed);
            Check((await service.ReconcileAsync(known)).Status == SchedulingStatus.AlreadyApplied);
            Check((await service.ReconcileAsync(known with { Id = Guid.NewGuid(), Observations = [new(Money(), 2)] })).Status == SchedulingStatus.Conflict);
            Check((await service.ReadAsync()).Accounts.Where(x => x.Definition.Resource == Money()).All(x => x.Reserved == 0 && x.Consumed == 3));
        });
        await Test(prefix + "DurableRestartAndExpiredLeaseFencing", async () =>
        {
            var job = await Lease(service, at, TimeSpan.FromSeconds(1));
            await Task.Delay(1100);
            await using var restartedSource = new PostgreSqlConnectionSource(Options(identity, lineage, PostgreSqlConnectionPurpose.TestRuntime, port), credentials.Runtime);
            var restarted = new DurableScheduling(new PostgreSqlOrchestrationPersistence(restartedSource));
            Check(await restarted.RecoverAsync() == 1);
            var renewed = await restarted.AcquireAsync(job.Work.Id, "new-worker", Guid.NewGuid(), TimeSpan.FromSeconds(20));
            Check(renewed.Status == SchedulingStatus.Applied && renewed.Job!.Lease!.Epoch == 2);
            Check((await restarted.DispatchAsync(job.Lease!, Guid.NewGuid())).Reason == SchedulingReason.StaleLease);
            Check((await restarted.RenewAsync(job.Lease!, TimeSpan.FromSeconds(30))).Reason == SchedulingReason.StaleLease);
            var extended = await restarted.RenewAsync(renewed.Job!.Lease!, TimeSpan.FromSeconds(50));
            Check(extended.Status == SchedulingStatus.Applied && extended.Job!.Version == renewed.Job.Version + 1 &&
                extended.Job.LeaseExpiresAt > renewed.Job.LeaseExpiresAt);
            var stamped = await restarted.ReadAsync();
            Check(stamped.Jobs.Single(j => j.Work.Id == job.Work.Id).LeaseExpiresAt == extended.Job.LeaseExpiresAt);
            await restarted.CancelAsync(job.Work.Id);
        });
        await Test(prefix + "LostAcknowledgementRetainsRealCommittedIntent", async () =>
        {
            var job = await Lease(service, at, TimeSpan.FromSeconds(1)); var dispatchId = Guid.NewGuid();
            var uncertain = new DurableScheduling(new LoseAcknowledgement(store));
            try { await uncertain.DispatchAsync(job.Lease!, dispatchId); throw new InvalidOperationException(); }
            catch (IOException) { }
            Check((await service.DispatchAsync(job.Lease!, dispatchId)).Status == SchedulingStatus.AlreadyApplied);
            await Task.Delay(1100); await service.RecoverAsync();
            Check(!(await service.EligibleAsync()).Any(x => x.Work.Id == job.Work.Id));
            Check((await service.ReadAsync()).Jobs.Single(x => x.Work.Id == job.Work.Id).State == ScheduledState.ReconciliationRequired);
            await service.ReconcileAsync(new(Guid.NewGuid(), job.Work.Id, true, [new(Money(), 1)], "receipt:late"));
        });
        await Test(prefix + "ScheduledExecutionUsesRealDurableCoordinator", async () =>
        {
            var total = new ResourceKey(ResourceKind.TotalTokens);
            foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
                await service.ConfigureAsync(new(Guid.NewGuid(), scope, scope == CapacityScope.Provider ? "synthetic" : null, total, 100));
            var work = Work(at) with { Funding = ExecutionFunding.Subscription, Resources = [new(total, 20)] };
            await service.EnqueueAsync(work);
            await using var registry = new ProviderRegistry();
            var capabilities = new ProviderCapabilities("synthetic", ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty.Add(ExecutionMode.PureInference, CapabilitySupport.Supported),
                CapabilitySupport.Unsupported, CapabilitySupport.Supported, CapabilitySupport.Supported, CapabilitySupport.Unsupported,
                CapabilitySupport.Supported, ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
                Enum.GetValues<ToolIsolationGuarantee>().ToImmutableDictionary(x => x, _ => CapabilitySupport.Supported)) { Funding = ExecutionFunding.Subscription };
            var provider = new DatabaseProvider(capabilities);
            registry.Register(capabilities, true, _ => Task.FromResult<IProviderCapabilitySource>(provider));
            provider.BeforeInvoke = async () => Check((await service.ReadAsync()).Jobs.Single(j => j.Work.Id == work.Id).State == ScheduledState.Dispatching);
            var request = new CoordinatedExecutionRequest("synthetic", "b-task", ExecutionRequest.ForPureInference("synthetic prompt", "synthetic-model"),
                new(ExecutionMode.PureInference), new() { AllowedModes = [ExecutionMode.PureInference] }, new() { MaximumTotalTokens = 20 },
                new() { SubscriptionInference = true }, new() { InputTokens = 10, OutputTokens = 5 }, TimeSpan.FromSeconds(5));
            var dispatcher = new ScheduledExecution(service, store, registry, new DatabaseResolver(request), TimeProvider.System);
            var result = await dispatcher.RunAsync(work.Id, "worker", TimeSpan.FromSeconds(30));
            Check(result.Execution?.Outcome == CoordinatedExecutionOutcome.Succeeded && provider.Calls == 1);
            Check(result.Scheduling.Job!.State == ScheduledState.Completed);
            var execution = await store.GetExecutionAsync(result.Scheduling.Job.DispatchId!.Value, default);
            Check(execution!.Completion!.Consumption.Tokens!.TotalTokens == 15);
            Check((await service.ReadAsync()).Accounts.Where(a => a.Definition.Resource == total).All(a => a.Consumed == 15 && a.Reserved == 0));
        });
        await Test(prefix + "RuntimeCannotRewriteAuthorityOrEvidence", async () =>
        {
            await using var connection = await runtimeSource.OpenConnectionAsync();
            foreach (var sql in new[] {
                "UPDATE accounting.capacity_accounts SET capacity = capacity + 1",
                "UPDATE orchestration.scheduled_jobs SET work_version = 'changed'",
                "UPDATE accounting.settlement_events SET evidence_reference = 'changed'",
                "DELETE FROM accounting.resource_reservations",
                "UPDATE orchestration.scheduler_state SET format_version = 1" })
            {
                try { await using var command = new NpgsqlCommand(sql, connection); await command.ExecuteNonQueryAsync(); }
                catch (PostgresException e) when (e.SqlState == "42501") { continue; }
                throw new InvalidOperationException("Expected privilege denial.");
            }
        });
    }
}
Console.WriteLine($"Milestone B database checks: {passed} passed, {failed} failed, 0 skipped. Mode: {(args.Length == 0 ? "offline" : "isolated-local-PostgreSQL")}.");
return failed == 0 ? 0 : 1;

async Task Test(string name, Func<Task> check)
{
    try { await check(); passed++; Console.WriteLine($"BDB PASS {name}"); }
    catch (Exception error) { failed++; Console.WriteLine($"BDB FAIL {name}: {error.GetType().Name}"); }
}
static void Check(bool value) { if (!value) throw new InvalidOperationException("Assertion failed."); }
static ResourceKey Money() => new(ResourceKind.MonetarySpend, "USD");
static ScheduledWork Work(DateTimeOffset at) => new(Guid.NewGuid(), "synthetic", "b-task", null, "work:fixture", "v1",
    ExecutionFunding.MeteredMonetary, [new(Money(), 4)], at);
static async Task<ScheduledJob> Lease(DurableScheduling service, DateTimeOffset at, TimeSpan? duration = null)
{
    var work = Work(at); await service.EnqueueAsync(work);
    var result = await service.AcquireAsync(work.Id, "worker", Guid.NewGuid(), duration ?? TimeSpan.FromSeconds(30));
    Check(result.Status == SchedulingStatus.Applied); return result.Job!;
}
static PostgreSqlConnectionOptions Options(PostgreSqlDeploymentIdentity identity, PostgreSqlMigrationLineage lineage,
    PostgreSqlConnectionPurpose purpose, int port) => new(purpose, PostgreSqlTlsMode.DisableOnLoopback, identity, lineage)
{
    Host = "127.0.0.1", Port = port, Database = identity.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime,
    ApplicationName = "Orchestrix-B-Isolated-Verification"
};
sealed record FixtureCredentials(string Migrator, string Runtime);
sealed class LoseAcknowledgement(IAtomicSchedulingStorage storage) : IAtomicSchedulingStorage
{
    public async Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken = default)
    { await storage.TransactAsync(transition, cancellationToken); throw new IOException("Synthetic lost application acknowledgement after real commit."); }
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default) => storage.ReadAsync(cancellationToken);
}

sealed class DatabaseProvider(ProviderCapabilities capabilities) : IProviderCapabilitySource, IProviderHealthCheck, IQuotaDiscovery, IExecutionProvider, IAsyncDisposable
{
    public ProviderCapabilities Capabilities => capabilities;
    public int Calls { get; private set; }
    public bool Fails { get; set; }
    public Func<Task>? BeforeInvoke { get; set; }
    public Task<ProviderHealth> CheckHealthAsync(CancellationToken token) => Task.FromResult(new ProviderHealth(ProviderHealthStatus.Healthy));
    public Task<QuotaSnapshot> ReadQuotaAsync(CancellationToken token) => Task.FromResult(new QuotaSnapshot(true,
        new(Primary: new(10, 5, DateTimeOffset.UtcNow.AddMinutes(10)), SpendControlReached: false),
        ImmutableDictionary<string, RateLimitBucket>.Empty, null) { ObservedAt = DateTimeOffset.UtcNow });
    public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken token)
    {
        if (BeforeInvoke is not null) await BeforeInvoke(); Calls++;
        return new(Fails ? ExecutionStatus.AgentFailed : ExecutionStatus.Succeeded, null, "synthetic output", new(10, 0, null, 5, null), TimeSpan.FromMilliseconds(10), Fails ? 1 : 0);
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

sealed class DatabaseResolver(CoordinatedExecutionRequest request) : IScheduledExecutionResolver
{
    public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, CancellationToken token) => Task.FromResult<CoordinatedExecutionRequest?>(request);
}
