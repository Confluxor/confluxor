#:property PublishAot=false
#:project ../../../src/Confluxor.Core/Confluxor.Core.csproj
#:project ../../../src/Confluxor.Persistence.PostgreSql/Confluxor.Persistence.PostgreSql.csproj
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Npgsql;
using Confluxor.Core;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;

var passed = 0; var failed = 0;
await Test("BothLineagesHaveSixtyOneOrderedImmutableMigrations", () =>
{
    Check(MigrationCatalog.LoadEmbedded().Migrations.Select(x => x.Id).SequenceEqual([1L, 2L, 3L, 4L, 5L, 6L, 7L, 8L, 9L, 10L, 11L, 12L, 13L, 14L, 15L, 16L, 17L, 18L, 19L, 20L, 21L, 22L, 23L, 24L, 25L, 26L, 27L, 28L, 29L, 30L, 31L, 32L, 33L, 34L, 35L, 36L, 37L, 38L, 39L, 40L, 41L, 42L, 43L, 44L, 45L, 46L, 47L, 48L, 49L, 50L, 51L, 52L, 53L, 54L, 55L, 56L, 57L, 58L, 59L, 60L, 61L]));
    Check(MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1).Migrations.Select(x => x.Id).SequenceEqual([1001L, 1002L, 1003L, 1004L, 1005L, 1006L, 1007L, 1008L, 1009L, 1010L, 1011L, 1012L, 1013L, 1014L, 1015L, 1016L, 1017L, 1018L, 1019L, 1020L, 1021L, 1022L, 1023L, 1024L, 1025L, 1026L, 1027L, 1028L, 1029L, 1030L, 1031L, 1032L, 1033L, 1034L, 1035L, 1036L, 1037L, 1038L, 1039L, 1040L, 1041L, 1042L, 1043L, 1044L, 1045L, 1046L, 1047L, 1048L, 1049L, 1050L, 1051L, 1052L, 1053L, 1054L, 1055L, 1056L, 1057L, 1058L, 1059L, 1060L, 1061L]));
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
            var expected = Enumerable.Range(lineage == PostgreSqlMigrationLineage.Legacy ? 1 : 1001, 52)
                .Select(id => (long)id).ToArray();
            var plan = await runner.RunAsync(migrationSource, new(MigrationAction.Plan));
            Check(plan.Error == MigrationError.None && plan.Plan!.Applied.IsEmpty &&
                plan.Plan.Pending.Select(row => row.Id).SequenceEqual(expected));
            var apply = await runner.RunAsync(migrationSource, new(MigrationAction.Apply, AllowMigration: true));
            if (apply.Error != MigrationError.None) throw new InvalidOperationException($"Migration {apply.Error} at {apply.FailedMigrationId}");
            Check(apply.Committed.Select(row => row.Id).SequenceEqual(expected));
            Check(apply.Plan!.Pending.IsEmpty && apply.Plan.Applied.SequenceEqual(apply.Committed));
            var replay = await runner.RunAsync(migrationSource, new(MigrationAction.Apply, AllowMigration: true));
            Check(replay.Error == MigrationError.None && replay.Committed.IsEmpty && replay.Plan!.Pending.IsEmpty &&
                replay.Plan.Applied.SequenceEqual(apply.Committed));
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
        await Test(prefix + "IndependentRowLocksAndConfirmedSerializationAbort", () =>
            VerifyRuntimeLocksAndAbort(service, runtimeSource, at));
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
    catch (Exception error)
    {
        failed++;
        var assertion = error as CheckFailed;
        var category = error switch
        {
            CheckFailed => "assertion", PostgresException => "postgres",
            PostgreSqlPersistenceException => "persistence", TimeoutException => "timeout",
            OperationCanceledException => "cancelled", IOException => "io",
            InvalidOperationException => "invalid-state", _ => "unexpected"
        };
        var line = assertion?.SourceLine ?? new StackTrace(error, true).GetFrames()
            .FirstOrDefault(frame => Path.GetFileName(frame.GetFileName()) == "MilestoneBDatabaseChecks.cs")?.GetFileLineNumber() ?? 0;
        // Never emit exception text, SQL, record values, connection details or arbitrary server codes.
        string sqlState = "-";
        for (Exception? cause = error; cause != null; cause = cause.InnerException)
            if (cause is PostgresException { SqlState: "23503" or "23505" or "40001" or "40P01" or "42501" or "55P03" or "57014" } pg)
                sqlState = pg.SqlState;
        Console.WriteLine($"BDB FAIL {name}: {category}");
        Console.WriteLine($"BDB DIAG {category} {line} {assertion?.Invariant ?? "assertion"} {sqlState}");
    }
}
static void Check(bool value, string invariant = "assertion", [CallerLineNumber] int line = 0)
{
    if (!value) throw new CheckFailed(invariant, line);
}
static ResourceKey Money() => new(ResourceKind.MonetarySpend, "USD");
static ScheduledWork Work(DateTimeOffset at) => new(Guid.NewGuid(), "synthetic", "b-task", null, "work:fixture", "v1",
    ExecutionFunding.MeteredMonetary, [new(Money(), 4)], at);
static async Task<ScheduledJob> Lease(DurableScheduling service, DateTimeOffset at, TimeSpan? duration = null)
{
    var work = Work(at); await service.EnqueueAsync(work);
    var result = await service.AcquireAsync(work.Id, "worker", Guid.NewGuid(), duration ?? TimeSpan.FromSeconds(30));
    Check(result.Status == SchedulingStatus.Applied); return result.Job!;
}
static async Task VerifyRuntimeLocksAndAbort(DurableScheduling scheduler, PostgreSqlConnectionSource source, DateTimeOffset at)
{
    var same = await Lease(scheduler, at, TimeSpan.FromMinutes(5));
    var distinct = await Lease(scheduler, at, TimeSpan.FromMinutes(5));
    await using var blocker = await source.OpenConnectionAsync();
    await using var observer = await source.OpenConnectionAsync();
    Check(blocker.ProcessID != observer.ProcessID);
    using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(20));
    var ct = bound.Token;

    // A positive PostgreSQL wait-graph observation is the barrier. Locking a distinct row
    // must allow the normal production renewal and its version/event commit to finish.
    await using (var lockTx = await blocker.BeginTransactionAsync(ct))
    {
        Check((Guid)(await Scalar(blocker, "SELECT job_id FROM orchestration.scheduled_jobs WHERE job_id=$1 FOR UPDATE",
            same.Work.Id))! == same.Work.Id);
        var waiting = scheduler.RenewAsync(same.Lease!, TimeSpan.FromMinutes(4), ct);
        try
        {
            while (await Scalar(observer, """
                SELECT EXISTS(SELECT FROM pg_stat_activity
                    WHERE datname=current_database() AND usename=current_user AND $1=ANY(pg_blocking_pids(pid)))
                """, blocker.ProcessID) is not true)
            {
                if (waiting.IsCompleted) throw new InvalidOperationException("Expected a blocked same-job renewal.");
                await Task.Delay(20, ct);
            }
            Check((await scheduler.RenewAsync(distinct.Lease!, TimeSpan.FromMinutes(4), ct)).Status == SchedulingStatus.Applied);
            Check(!waiting.IsCompleted);
        }
        finally
        {
            await lockTx.RollbackAsync(CancellationToken.None);
            Check((await waiting).Status == SchedulingStatus.Applied);
        }
    }

    var before = await scheduler.ReadAsync();
    var held = before.Reservations.Where(r => r.JobId == same.Work.Id).Select(r => r.AccountId).ToHashSet();
    var money = before.Accounts.Where(a => a.Definition.Resource == Money() && held.Contains(a.Definition.Id))
        .OrderBy(a => a.Definition.Id).ToArray();
    Check(money.Length == 2);
    await using (var stale = await blocker.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct))
    {
        // Pin an MVCC snapshot, then commit a new tuple version through the other backend.
        Check((decimal)(await Scalar(blocker, "SELECT reserved FROM accounting.capacity_accounts WHERE account_id=$1", money[0].Definition.Id))! == money[0].Reserved);
        await Scalar(observer, "UPDATE accounting.capacity_accounts SET reserved=reserved WHERE account_id=$1 RETURNING account_id", money[0].Definition.Id);
        Check((decimal)(await Scalar(blocker, "UPDATE accounting.capacity_accounts SET consumed=consumed+1 WHERE account_id=$1 RETURNING consumed",
            money[1].Definition.Id))! == money[1].Consumed + 1);
        try
        {
            await Scalar(blocker, "UPDATE accounting.capacity_accounts SET reserved=reserved WHERE account_id=$1 RETURNING account_id", money[0].Definition.Id);
            throw new InvalidOperationException("Expected PostgreSQL serialization rejection.");
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.SerializationFailure) { }
        await stale.RollbackAsync(ct);
    }
    var after = await scheduler.ReadAsync();
    // PostgreSQL does not guarantee row ordering without ORDER BY.
    // Compare every complete account record in canonical identity order.
    Check(before.Accounts.OrderBy(a => a.Definition.Id)
        .SequenceEqual(after.Accounts.OrderBy(a => a.Definition.Id)), "rollback-accounts");
    Check(before.Reservations.SequenceEqual(after.Reservations), "rollback-reservations");
    Check(before.Settlements.Select(s => s.Evidence.Id).SequenceEqual(after.Settlements.Select(s => s.Evidence.Id)),
        "rollback-settlements");
    Check(after.Jobs.Single(j => j.Work.Id == same.Work.Id).DispatchId is null, "rollback-dispatch");
    var intent = Guid.NewGuid();
    var effects = 0;
    foreach (var expected in new[] { SchedulingStatus.Applied, SchedulingStatus.AlreadyApplied })
    {
        var result = await scheduler.DispatchAsync(same.Lease!, intent, ct);
        Check(result.Status == expected);
        if (result.Status == SchedulingStatus.Applied) effects++;
    }
    var evidence = new SettlementEvidence(Guid.NewGuid(), same.Work.Id, true, [new(Money(), 2)], "receipt:serialization-recovery");
    Check((await scheduler.SettleAsync(same.Lease!, evidence, ct)).Status == SchedulingStatus.Applied);
    Check((await scheduler.ReconcileAsync(evidence, ct)).Status == SchedulingStatus.AlreadyApplied && effects == 1);
    await scheduler.CancelAsync(distinct.Work.Id, ct);
    var settled = await scheduler.ReadAsync(ct);
    Check(settled.Settlements.Count(s => s.Evidence.Id == evidence.Id) == 1);
    foreach (var account in money)
    {
        var balance = settled.Accounts.Single(a => a.Definition.Id == account.Definition.Id);
        Check(balance.Consumed == account.Consumed + 2 && balance.Reserved == account.Reserved - 8);
    }

    async Task<object?> Scalar(NpgsqlConnection connection, string sql, object value)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter { Value = value });
        return await command.ExecuteScalarAsync(ct);
    }
}

static PostgreSqlConnectionOptions Options(PostgreSqlDeploymentIdentity identity, PostgreSqlMigrationLineage lineage,
    PostgreSqlConnectionPurpose purpose, int port) => new(purpose, PostgreSqlTlsMode.DisableOnLoopback, identity, lineage)
{
    Host = "127.0.0.1", Port = port, Database = identity.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime,
    ApplicationName = "Confluxor-B-Isolated-Verification"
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

sealed class CheckFailed(string invariant, int line) : Exception
{
    public string Invariant { get; } = invariant;
    public int SourceLine { get; } = line;
}
