using System.Collections.Immutable;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using NpgsqlTypes;
using Orchestrix.Core;
using Orchestrix.Core.Persistence;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;
using static Orchestrix.Core.Persistence.PersistenceWriteResult;

internal static partial class LivePersistenceVerification
{
    private const string Database = "engineering_orchestrator_test";
    private const string InitialChecksum = "da0c64431d4d74e52725837c6ee8401eb4b8330a6087331f3de160789225f3c8";
    private const string ExecutionChecksum = "6561a864038f48d92bdb6470eb148b5fc0a48e58314c33e44f4500ab1ca24021";
    private static readonly string[] Checks =
    [
        "migration_preflight", "test_migration", "migration_checksums", "runtime_privileges", "fixture_isolation",
        "repository_roundtrip", "idempotency_and_concurrency", "atomic_finalisation", "quota_history",
        "transaction_rollback", "fixture_cleanup"
    ];

    internal static string? Parse(string[] args)
    {
        string[] prefix = ["--live-test", "--environment", "test", "--authorize",
            "CONFIRM_TEST_MIGRATION_AND_FIXTURES", "--migration-checksum"];
        return args.Length == prefix.Length + 1 && args.Take(prefix.Length).SequenceEqual(prefix) &&
            MigrationCatalog.IsChecksum(args[^1]) ? args[^1] : null;
    }

    internal static async Task<int> RunAsync(string[] args, bool redirected, Func<Stream> openInput)
    {
        var checksum = Parse(args);
        if (checksum is null || !redirected)
        {
            Console.WriteLine("LIVE FAIL test_authorisation");
            return 2;
        }

        var report = new Report();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        try
        {
            report.At("LoadMigrationCatalog");
            // This legacy acceptance command authorises only its pinned Milestone A migrations.
            var catalog = new MigrationCatalog(MigrationCatalog.LoadEmbedded().Migrations.Where(item => item.Id <= 2));
            Check(catalog.Migrations.Select(item => item.Id).SequenceEqual([1L, 2L]) &&
                catalog.Migrations[0].Checksum == InitialChecksum && checksum == ExecutionChecksum &&
                catalog.Migrations[1].Checksum == ExecutionChecksum);
            report.At(nameof(ReadCredentialsAsync));
            var (migratorPassword, runtimePassword) = await Task.Run(() => ReadCredentialsAsync(openInput(), token), token)
                .WaitAsync(token);
            await using var migration = Source(PostgreSqlConnectionPurpose.TestMigration, "orchestrator_test_migrator", migratorPassword);
            var runner = new MigrationRunner(catalog);
            report.At("PlanMigrations");
            var plan = await runner.RunAsync(migration, new(MigrationAction.Plan), token);
            CheckMigration(plan);
            Check(plan is { Plan.Applied.Length: >= 1 } &&
                plan.Plan.Applied[0].Checksum == InitialChecksum && plan.Plan.Pending.All(item => item.Id == 2));
            report.At(nameof(CheckPreflightAsync));
            await CheckPreflightAsync(migration, token);
            report.Pass("migration_preflight");

            report.At("ApplyMigrations");
            var apply = await runner.RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true), token);
            CheckMigration(apply);
            Check(apply.Committed.Select(item => item.Id).SequenceEqual(plan.Plan!.Pending.Select(item => item.Id)));
            report.Pass("test_migration");

            report.At("ValidateMigrations");
            var validate = await runner.RunAsync(migration, new(MigrationAction.Validate), token);
            CheckMigration(validate);
            Check(validate is { Plan.Pending.IsEmpty: true } &&
                validate.Plan.Applied.Select(item => item.Checksum).SequenceEqual([InitialChecksum, checksum]));
            report.Pass("migration_checksums");

            await using var runtime = Source(PostgreSqlConnectionPurpose.TestRuntime, "orchestrator_test", runtimePassword);
            report.At(nameof(CheckPrivilegesAsync));
            await CheckPrivilegesAsync(runtime, token);
            report.Pass("runtime_privileges");
            var store = new PostgreSqlOrchestrationPersistence(runtime);
            var fixture = new Fixture();
            Console.WriteLine($"LIVE fixture {fixture.Key:N}");
            report.At(nameof(CheckIsolationAsync));
            await CheckIsolationAsync(store, fixture, token);
            report.At(nameof(CheckIdentityIsolationAsync));
            await CheckIdentityIsolationAsync(runtime, fixture, token);
            report.Pass("fixture_isolation");

            // Only known, absent fixture identities may enter the cleanup path.
            var mayClean = true;
            try
            {
                await ExerciseAsync(store, runtime, fixture, report, token);
            }
            catch (PostgreSqlPersistenceException error) when (error.CommitMayHaveSucceeded)
            {
                mayClean = false;
                throw;
            }
            finally
            {
                if (mayClean)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    try
                    {
                        await CleanupAsync(migration, fixture, cleanup.Token);
                        await CheckIsolationAsync(store, fixture, cleanup.Token);
                        await CheckIdentityIsolationAsync(runtime, fixture, cleanup.Token);
                        report.Pass("fixture_cleanup");
                    }
                    catch (Exception error)
                    {
                        report.Fail("fixture_cleanup", error, nameof(CleanupAsync));
                    }
                }
            }
            report.At("SessionDisposal");
        }
        catch (Exception error)
        {
            report.FailNext(error);
        }
        return report.Finish();
    }

    internal static async Task<(string Migrator, string Runtime)> ReadCredentialsAsync(Stream input, CancellationToken token)
    {
        var bytes = new byte[129];
        try
        {
            var count = 0;
            while (count < bytes.Length)
            {
                var read = await input.ReadAsync(bytes.AsMemory(count), token);
                if (read == 0)
                    break;
                count += read;
            }
            Check(count == 128 && bytes.Take(count).All(item => char.IsAsciiHexDigit((char)item)) &&
                !CryptographicOperations.FixedTimeEquals(bytes.AsSpan(0, 64), bytes.AsSpan(64, 64)));
            return (Encoding.ASCII.GetString(bytes, 0, 64), Encoding.ASCII.GetString(bytes, 64, 64));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static PostgreSqlConnectionSource Source(PostgreSqlConnectionPurpose purpose, string role, string password) =>
        new(new PostgreSqlConnectionOptions(purpose, PostgreSqlTlsMode.DisableOnLoopback)
        {
            Host = "127.0.0.1", Database = Database, Username = role, CommandTimeoutSeconds = 10,
            ApplicationName = "EngineeringOrchestrator.TestAcceptance"
        }, password);

    private static void Check(bool result)
    {
        if (!result)
            throw new InvalidOperationException("A live test assertion failed.");
    }

    private static void CheckMigration(MigrationResult result)
    {
        if (result.Error != MigrationError.None || result.CleanupUncertain)
            throw new LiveMigrationFailure(result.Error == MigrationError.UncertainCommit, result.CleanupUncertain);
    }

    private sealed class LiveMigrationFailure(bool commitMayHaveSucceeded, bool cleanupUncertain) : Exception
    {
        internal bool CommitMayHaveSucceeded { get; } = commitMayHaveSucceeded;
        internal bool CleanupUncertain { get; } = cleanupUncertain;
    }

    private sealed class Report
    {
        private readonly Dictionary<string, bool> results = new();
        private string operation = "SessionDisposal";

        internal void At(string name) => operation = name;

        internal void Pass(string name)
        {
            results.Add(name, true);
            Console.WriteLine($"LIVE PASS {name}");
        }

        internal void Fail(string name, Exception error, string fallbackOperation)
        {
            if (results.TryAdd(name, false))
            {
                Console.WriteLine($"LIVE FAIL {name}");
                Console.WriteLine(FailureDiagnostic(name, error, fallbackOperation));
            }
        }

        internal void FailNext(Exception error) =>
            Fail(Checks.FirstOrDefault(name => !results.ContainsKey(name)) ?? "session_disposal", error, operation);

        internal int Finish()
        {
            var skipped = Checks.Where(name => !results.ContainsKey(name)).ToArray();
            foreach (var name in skipped)
                Console.WriteLine($"LIVE SKIP {name}");
            var passed = results.Count(item => item.Value);
            var failed = results.Count - passed;
            Console.WriteLine($"LIVE persistence: {passed} passed, {failed} failed, {skipped.Length} skipped.");
            return passed == Checks.Length && failed == 0 ? 0 : 1;
        }
    }

    internal static string FailureDiagnostic(string check, Exception error, string fallbackOperation)
    {
        var persistence = error as PostgreSqlPersistenceException;
        var (category, state) = PostgreSqlPersistenceException.Classify(error);
        var outcome = error switch
        {
            PostgreSqlPersistenceException { CommitMayHaveSucceeded: true } or
            LiveMigrationFailure { CommitMayHaveSucceeded: true } => "commit_uncertain",
            LiveMigrationFailure { CleanupUncertain: true } => "cleanup_uncertain",
            _ => "no_uncertain_commit_reported"
        };
        if (error is LiveMigrationFailure)
            category = "migration";

        return $"LIVE diagnostic {check} {persistence?.Operation ?? fallbackOperation} {category} {state ?? "-"} {outcome}";
    }

    internal static async Task<PersistenceWriteResult[]> ObserveConcurrentWritesAsync(params Task<PersistenceWriteResult>[] writes)
    {
        var all = Task.WhenAll(writes);
        try
        {
            return await all;
        }
        catch when (all.Exception is { } failures)
        {
            var uncertain = failures.InnerExceptions.OfType<PostgreSqlPersistenceException>()
                .FirstOrDefault(error => error.CommitMayHaveSucceeded);
            if (uncertain is not null)
                ExceptionDispatchInfo.Throw(uncertain);
            throw;
        }
    }

    private sealed class Fixture
    {
        internal Guid Key { get; } = Guid.NewGuid();
        internal string Project => $"milestone-a-project-{Key:N}";
        internal string TaskId => $"milestone-a-task-{Key:N} ' scope";
        internal string Provider => $"milestone-a-provider-{Key:N}";
        internal string UnmatchedProvider => Provider + "-other";
        internal DateTimeOffset Time { get; } = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

        internal Guid Id(string label) => new(SHA256.HashData(Encoding.UTF8.GetBytes($"{Key:N}/{label}")).AsSpan(0, 16));

        internal Guid[] ExecutionIds => [Id("first"), Id("second"), Id("rollback"), Id("denied")];
        internal Guid[] QuotaIds => [Id("quota-one"), Id("quota-two")];

        internal ExecutionRecord Pending(string label, string? project) =>
            new(Id(label), TaskId, project, Provider, ExecutionMode.AgentExecution, Time);
    }

    private static async Task CheckIsolationAsync(PostgreSqlOrchestrationPersistence store, Fixture fixture, CancellationToken token)
    {
        foreach (var id in fixture.ExecutionIds)
            Check(await store.GetExecutionAsync(id, token) is null);
        Check((await store.ReadExecutionHistoryAsync(fixture.TaskId, fixture.Project, new(1), token)).Items.IsEmpty);
        Check((await store.ReadExecutionHistoryAsync(fixture.TaskId, null, new(1), token)).Items.IsEmpty);
        Check((await store.ReadQuotaHistoryAsync(fixture.Provider, new(1), token)).Items.IsEmpty);
    }

    private static async Task ExerciseAsync(PostgreSqlOrchestrationPersistence store, PostgreSqlConnectionSource runtime,
        Fixture fixture, Report report, CancellationToken token)
    {
        var t = fixture.Time;
        var project = new ProjectMetadata(fixture.Project, t);
        var task = new TaskMetadata(fixture.TaskId, fixture.Project, t);
        var first = fixture.Pending("first", fixture.Project);
        var second = fixture.Pending("second", fixture.Project);
        var rollback = fixture.Pending("rollback", fixture.Project);
        var denied = fixture.Pending("denied", null);
        report.At(nameof(store.RegisterTaskAsync));
        Check(await store.RegisterTaskAsync(task, token) == NotFound);
        report.At(nameof(store.RegisterProjectAsync));
        Check(await store.RegisterProjectAsync(project, token) == Applied);
        report.At(nameof(store.RegisterTaskAsync));
        Check(await store.RegisterTaskAsync(task, token) == Applied);
        Check(await store.RegisterTaskAsync(new(fixture.TaskId, null, t), token) == Applied);
        report.At(nameof(store.CreateExecutionAsync));
        foreach (var record in new[] { first, second, rollback, denied })
            Check(await store.CreateExecutionAsync(record, token) == Applied);

        report.At(nameof(store.GetExecutionAsync));
        Check(await store.GetExecutionAsync(first.ExecutionId, token) == first);
        report.At(nameof(store.ReadExecutionHistoryAsync));
        var page = await store.ReadExecutionHistoryAsync(fixture.TaskId, fixture.Project, new(1), token);
        var remainder = await store.ReadExecutionHistoryAsync(fixture.TaskId, fixture.Project, new(3, page.Next), token);
        Check(page.Next is not null && remainder.Next is null &&
            page.Items.Concat(remainder.Items).Select(x => x.ExecutionId).SequenceEqual(
                new[] { first, second, rollback }.Select(x => x.ExecutionId).OrderDescending()));
        Check((await store.ReadExecutionHistoryAsync(fixture.TaskId, null, new(1), token)).Items.Single() == denied);
        report.At(nameof(RejectStartWithoutAttemptAsync));
        await RejectStartWithoutAttemptAsync(runtime, second.ExecutionId, token);
        report.At(nameof(store.GetExecutionAsync));
        Check((await store.GetExecutionAsync(second.ExecutionId, token)) == second);
        report.Pass("repository_roundtrip");

        ImmutableArray<ExecutionStageEvidence> stages =
        [
            new(ExecutionStage.RequestValidation, ExecutionStageOutcome.Passed, t.AddSeconds(1)),
            new(ExecutionStage.FinalBudgetEvaluation, ExecutionStageOutcome.Passed, t)
        ];
        var attempt = fixture.Id("attempt");
        report.At(nameof(store.StartExecutionAsync));
        var contenders = await ObserveConcurrentWritesAsync(
            store.StartExecutionAsync(first.ExecutionId, 1, attempt, t, stages, token),
            store.StartExecutionAsync(first.ExecutionId, 1, attempt, t, stages, token));
        Check(contenders.Contains(Applied) && contenders.Contains(AlreadyApplied));
        Check(await store.StartExecutionAsync(first.ExecutionId, 1, attempt, t, [stages[1], stages[0]], token) == Conflict);
        Check(await store.StartExecutionAsync(second.ExecutionId, 1, attempt, t, stages, token) == Conflict);
        report.At(nameof(store.GetExecutionAsync));
        Check((await store.GetExecutionAsync(second.ExecutionId, token))?.State == PersistedExecutionState.Pending);
        report.At(nameof(store.RegisterProjectAsync));
        Check(await store.RegisterProjectAsync(project, token) == AlreadyApplied &&
            await store.RegisterProjectAsync(new(project.ProjectId, t.AddSeconds(1)), token) == Conflict);
        report.At(nameof(store.RegisterTaskAsync));
        Check(await store.RegisterTaskAsync(task, token) == AlreadyApplied);
        Check(await store.RegisterTaskAsync(new(fixture.TaskId, null, t.AddTicks(9)), token) == AlreadyApplied);
        Check(await store.RegisterTaskAsync(new(fixture.TaskId, null, t.AddTicks(10)), token) == Conflict);
        report.Pass("idempotency_and_concurrency");

        var usage = new ObservedExecutionResources
        {
            Attempts = 1, Tokens = new(7_000_000_000, 0, null, 2, 0), Duration = TimeSpan.FromTicks(7),
            AdditionalUsageCredits = 0, PrepaidCreditDebit = new(0.0000000000000000000000000001m, "USD")
        };
        var result = new CoordinatedExecutionResult(CoordinatedExecutionOutcome.Succeeded, CoordinationReason.Completed, [], TimeSpan.FromTicks(13), usage)
        {
            PolicyOutcome = ExecutionPolicyOutcome.Allowed, ProviderStatus = ExecutionStatus.Succeeded,
            PolicyReason = new(ExecutionPolicyReasonCode.Compatible, "synthetic private diagnostic"),
            InitialBudget = new(BudgetOutcome.Allowed, BudgetReasonCode.WithinBudget),
            ToolActivity = new(ToolEventCoverage.CompletedStream), FinalResponse = "synthetic private response"
        };
        var completion = ExecutionCompletion.FromResult(result, false);
        ImmutableArray<ExecutionStageEvidence> end = [new(ExecutionStage.Completion, ExecutionStageOutcome.Passed, t)];
        report.At(nameof(store.FinishExecutionAsync));
        var finishRace = await ObserveConcurrentWritesAsync(
            store.FinishExecutionAsync(first.ExecutionId, 2, t, completion, end, token),
            store.FinishExecutionAsync(first.ExecutionId, 2, t.AddTicks(10), completion, end, token));
        Check(finishRace.Contains(Applied) && finishRace.Contains(Conflict));
        report.At(nameof(store.GetExecutionAsync));
        var finished = await store.GetExecutionAsync(first.ExecutionId, token);
        Check(finished is { Version: 3, State: PersistedExecutionState.Completed } && finished.Completion == completion);
        report.At(nameof(store.FinishExecutionAsync));
        Check(await store.FinishExecutionAsync(first.ExecutionId, 2, finished!.FinishedAt!.Value, completion, end, token) == AlreadyApplied);
        report.At(nameof(store.StartExecutionAsync));
        Check(await store.StartExecutionAsync(first.ExecutionId, 1, attempt, t, stages, token) == AlreadyApplied);
        report.At(nameof(store.CreateExecutionAsync));
        Check(await store.CreateExecutionAsync(first, token) == AlreadyApplied);
        report.At(nameof(store.ReadStageHistoryAsync));
        var firstStage = await store.ReadStageHistoryAsync(first.ExecutionId, new(1), token);
        var tail = await store.ReadStageHistoryAsync(first.ExecutionId, new(10, firstStage.Next!.AfterSequence), token);
        Check(tail.Next is null && firstStage.Items.Concat(tail.Items).Select(x => x.Sequence).SequenceEqual([1L, 2L, 3L]) &&
            firstStage.Items.Concat(tail.Items).Select(x => x.Evidence).SequenceEqual(stages.AddRange(end)));
        var denial = ExecutionCompletion.FromResult(new(CoordinatedExecutionOutcome.BudgetDenied, CoordinationReason.BudgetPolicy,
            [], TimeSpan.Zero, new() { Attempts = 0 }), false);
        report.At(nameof(store.FinishExecutionAsync));
        Check(await store.FinishExecutionAsync(denied.ExecutionId, 1, t, denial, [], token) == Applied &&
            (await store.GetExecutionAsync(denied.ExecutionId, token))?.Completion == denial);
        var interrupted = ExecutionCompletion.Interrupted();
        Check(await store.FinishExecutionAsync(second.ExecutionId, 1, t, interrupted, [], token) == Conflict);
        Check(await store.StartExecutionAsync(second.ExecutionId, 1, fixture.Id("second-attempt"), t, [], token) == Applied &&
            await store.FinishExecutionAsync(second.ExecutionId, 2, t, interrupted, [], token) == Applied &&
            (await store.GetExecutionAsync(second.ExecutionId, token))?.Completion == interrupted);
        report.Pass("atomic_finalisation");

        var snapshot = new CoordinatedQuotaEvidence(true, [new(new(30, 60, t), null, false, null, null)], t,
            new(QuotaObservationSource.ExplicitRead, t));
        var observed = new ProviderQuotaObservation(fixture.Id("quota-one"), fixture.Provider, t, snapshot,
            first.ExecutionId, ExecutionStage.RuntimeQuotaDiscovery);
        var independent = new ProviderQuotaObservation(fixture.Id("quota-two"), fixture.Provider, t, snapshot);
        report.At(nameof(store.AppendQuotaObservationAsync));
        var wrongProvider = new ProviderQuotaObservation(observed.ObservationId, fixture.UnmatchedProvider, t,
            snapshot, first.ExecutionId, ExecutionStage.RuntimeQuotaDiscovery);
        var missingReference = new ProviderQuotaObservation(observed.ObservationId, fixture.Provider, t, snapshot,
            fixture.Id("absent"), ExecutionStage.RuntimeQuotaDiscovery);
        Check(await store.AppendQuotaObservationAsync(missingReference, token) == NotFound);
        Check(await store.AppendQuotaObservationAsync(wrongProvider, token) == Conflict);
        Check(await store.AppendQuotaObservationAsync(observed, token) == Applied &&
            await store.AppendQuotaObservationAsync(observed, token) == AlreadyApplied &&
            await store.AppendQuotaObservationAsync(missingReference, token) == Conflict &&
            await store.AppendQuotaObservationAsync(independent, token) == Applied);
        report.At(nameof(store.ReadQuotaHistoryAsync));
        var quota = await store.ReadQuotaHistoryAsync(fixture.Provider, new(1), token);
        Check(quota.Next is not null);
        var nextQuota = await store.ReadQuotaHistoryAsync(fixture.Provider, new(1, quota.Next), token);
        var quotaRows = quota.Items.Concat(nextQuota.Items).ToArray();
        Check(nextQuota.Next is null && quotaRows.Select(item => item.ObservationId)
            .SequenceEqual(fixture.QuotaIds.OrderDescending()));
        Check(quotaRows.All(item => item.RecordedAt == t && item.ProviderId == fixture.Provider &&
            item.Evidence.OrdinaryUsageAllowed == snapshot.OrdinaryUsageAllowed &&
            item.Evidence.Buckets.SequenceEqual(snapshot.Buckets) && item.Evidence.ObservedAt == snapshot.ObservedAt &&
            item.Evidence.Observation == snapshot.Observation));
        var linked = quotaRows.Single(item => item.ObservationId == observed.ObservationId);
        Check(linked.ExecutionId == first.ExecutionId && linked.Stage == ExecutionStage.RuntimeQuotaDiscovery);
        Check(quotaRows.Single(item => item.ObservationId == independent.ObservationId) is { ExecutionId: null, Stage: null });
        report.Pass("quota_history");

        report.At(nameof(store.StartExecutionAsync));
        Check(await store.StartExecutionAsync(rollback.ExecutionId, 1, fixture.Id("rollback-attempt"), t, [], token) == Applied);
        report.At(nameof(InsertSequenceLimitAsync));
        await InsertSequenceLimitAsync(runtime, rollback.ExecutionId, token);
        report.At(nameof(store.FinishExecutionAsync));
        try
        {
            await store.FinishExecutionAsync(rollback.ExecutionId, 2, t, ExecutionCompletion.Interrupted(), end, token);
            throw new InvalidOperationException("An overflowing stage was accepted.");
        }
        catch (PostgreSqlPersistenceException error) when (!error.CommitMayHaveSucceeded && error.SqlState == "22003")
        {
            report.At(nameof(store.GetExecutionAsync));
            Check((await store.GetExecutionAsync(rollback.ExecutionId, token)) is
                { Version: 2, State: PersistedExecutionState.Started, Completion: null });
            report.At(nameof(CheckRollbackAsync));
            await CheckRollbackAsync(runtime, rollback.ExecutionId, token);
        }
        report.Pass("transaction_rollback");
    }
}
