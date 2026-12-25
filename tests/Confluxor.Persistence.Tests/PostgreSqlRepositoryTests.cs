using System.Text;
using Npgsql;
using NpgsqlTypes;
using Confluxor.Core;
using Confluxor.Core.Persistence;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using static ConfigurationTests;

internal static class PostgreSqlRepositoryTests
{
    private static readonly DateTimeOffset Time = new(2026, 1, 1, 12, 0, 0, TimeSpan.FromHours(2));

    internal static readonly (string Name, Func<Task> Run)[] Cases =
    [
        (nameof(CreateExecutionInsertBindsMigrationColumnTypes), CreateExecutionInsertBindsMigrationColumnTypes),
        (nameof(CreateExecutionReplayBindsTypedNullScope), CreateExecutionReplayBindsTypedNullScope),
        (nameof(ExecutionHistoryBindsExactIdentifiersAndNullableCursor), ExecutionHistoryBindsExactIdentifiersAndNullableCursor),
        (nameof(ExecutionHistoryBindsTypedExclusiveKey), ExecutionHistoryBindsTypedExclusiveKey),
        (nameof(RepositoryRejectsNonRuntimeSource), RepositoryRejectsNonRuntimeSource),
        (nameof(RepositoryValidationRequiresNoConnection), RepositoryValidationRequiresNoConnection),
        (nameof(RepositoryPreCancellationWinsBeforeValidation), RepositoryPreCancellationWinsBeforeValidation),
        (nameof(RepositoryRedactsConnectionFailure), RepositoryRedactsConnectionFailure),
        (nameof(CommitAbortRequiresServerEvidence), CommitAbortRequiresServerEvidence),
        (nameof(LiveDiagnosticsOnlyIncludeKnownSqlStates), LiveDiagnosticsOnlyIncludeKnownSqlStates),
        (nameof(ConcurrentVerificationPreservesUncertainCommit), ConcurrentVerificationPreservesUncertainCommit),
        (nameof(CompletionCodecRoundTripsAllowlistedFields), CompletionCodecRoundTripsAllowlistedFields),
        (nameof(InterruptedCodecPreservesUnknownMeasurements), InterruptedCodecPreservesUnknownMeasurements),
        (nameof(QuotaCodecPreservesOrderAndNormalisesInstants), QuotaCodecPreservesOrderAndNormalisesInstants),
        (nameof(CompletionRejectsUndefinedPolicyEvidence), CompletionRejectsUndefinedPolicyEvidence),
        (nameof(MigrationTwoEmbedsRelationalAndPrivilegeBoundaries), MigrationTwoEmbedsRelationalAndPrivilegeBoundaries),
        (nameof(LiveTargetGuardPrecedesCredentialRead), LiveTargetGuardPrecedesCredentialRead),
        (nameof(LiveCredentialsRequireTwoExactInputs), LiveCredentialsRequireTwoExactInputs)
    ];

    private static Task CreateExecutionInsertBindsMigrationColumnTypes()
    {
        using var connection = new NpgsqlConnection();
        var execution = new ExecutionRecord(Guid.NewGuid(), "Task", "Project", "Provider ' ✓", ExecutionMode.PureInference, Time);
        using var command = PostgreSqlOrchestrationPersistence.CreateExecutionInsertCommand(
            new(connection, null), execution, execution.CreatedAt);
        Check(command.CommandText.Contains("""
            INSERT INTO orchestration.executions (execution_id, task_key, provider_id, mode, created_at)
            SELECT $1, task_key, $4, $5, $6 FROM orchestration.tasks
            WHERE task_id = $2 AND project_id IS NOT DISTINCT FROM $3
            ON CONFLICT (execution_id) DO NOTHING
            """, StringComparison.Ordinal), "Insert typed values against the corresponding migration columns.");
        CheckExecutionCreationParameters(command, execution);
        return Task.CompletedTask;
    }

    private static Task CreateExecutionReplayBindsTypedNullScope()
    {
        using var connection = new NpgsqlConnection();
        var execution = new ExecutionRecord(Guid.NewGuid(), "Task", null, "Provider ' ✓", ExecutionMode.PureInference, Time);
        using var command = PostgreSqlOrchestrationPersistence.CreateExecutionReplayCommand(
            new(connection, null), execution, execution.CreatedAt);
        Check(command.CommandText.Contains("""
            SELECT t.task_id = $2 AND t.project_id IS NOT DISTINCT FROM $3 AND
                   e.provider_id = $4 AND e.mode = $5 AND e.created_at = $6
            FROM orchestration.executions e JOIN orchestration.tasks t USING (task_key)
            WHERE e.execution_id = $1
            """, StringComparison.Ordinal), "Compare the same typed values with null-safe scope matching.");
        CheckExecutionCreationParameters(command, execution);
        return Task.CompletedTask;
    }

    private static void CheckExecutionCreationParameters(NpgsqlCommand command, ExecutionRecord execution)
    {
        Check(!command.CommandText.Contains(execution.ProviderId, StringComparison.Ordinal), "Keep provider ID outside SQL text.");
        (NpgsqlDbType, object)[] expected =
        [
            (NpgsqlDbType.Uuid, execution.ExecutionId),
            (NpgsqlDbType.Text, execution.TaskId),
            (NpgsqlDbType.Text, (object?)execution.ProjectId ?? DBNull.Value),
            (NpgsqlDbType.Text, execution.ProviderId),
            (NpgsqlDbType.Smallint, (short)execution.Mode),
            (NpgsqlDbType.TimestampTz, execution.CreatedAt)
        ];
        Check(command.Parameters.Cast<NpgsqlParameter>().Select(parameter => (parameter.NpgsqlDbType, parameter.Value!))
            .SequenceEqual(expected), "Bind all six positions with the expected PostgreSQL types and values.");
    }

    private static Task ExecutionHistoryBindsExactIdentifiersAndNullableCursor()
    {
        using var connection = new NpgsqlConnection();
        const string taskId = "Task ' mixed Case ✓";
        using var command = PostgreSqlOrchestrationPersistence.ExecutionHistoryCommand(connection, taskId, null, new(2));
        Check(!command.CommandText.Contains(taskId, StringComparison.Ordinal), "Keep identifiers outside SQL text.");
        Check(command.Parameters.Count == 5 &&
            command.Parameters[0].NpgsqlDbType == NpgsqlDbType.Text && Equals(command.Parameters[0].Value, taskId) &&
            command.Parameters[1].NpgsqlDbType == NpgsqlDbType.Text && command.Parameters[1].Value == DBNull.Value &&
            command.Parameters[2].NpgsqlDbType == NpgsqlDbType.TimestampTz && command.Parameters[2].Value == DBNull.Value &&
            command.Parameters[3].NpgsqlDbType == NpgsqlDbType.Uuid && command.Parameters[3].Value == DBNull.Value &&
            Equals(command.Parameters[4].Value, 3L), "Bind task, scope, typed nulls and one extra row.");
        return Task.CompletedTask;
    }

    private static Task ExecutionHistoryBindsTypedExclusiveKey()
    {
        using var connection = new NpgsqlConnection();
        var cursor = new HistoryCursor(Time.AddTicks(19), Guid.NewGuid());
        using var command = PostgreSqlOrchestrationPersistence.ExecutionHistoryCommand(connection, "task", "Project", new(200, cursor));
        Check(command.CommandText.Contains("(e.created_at, e.execution_id) < ($3, $4)", StringComparison.Ordinal) &&
            Equals(command.Parameters[1].Value, "Project") &&
            command.Parameters[2].Value is DateTimeOffset instant && instant.Offset == TimeSpan.Zero &&
            instant == Time.AddTicks(10) && Equals(command.Parameters[3].Value, cursor.Id) &&
            Equals(command.Parameters[4].Value, 201L), "Page by the UTC microsecond key and UUID.");
        return Task.CompletedTask;
    }

    private static Task RepositoryRejectsNonRuntimeSource()
    {
        using var source = new PostgreSqlConnectionSource(Create(PostgreSqlConnectionPurpose.TestMigration), Password);
        ExpectArgument(() => new PostgreSqlOrchestrationPersistence(source));
        return Task.CompletedTask;
    }

    private static async Task RepositoryValidationRequiresNoConnection()
    {
        using var source = RuntimeSource();
        source.Dispose();
        var store = new PostgreSqlOrchestrationPersistence(source);
        await ThrowsAsync<ArgumentException>(() => store.RegisterProjectAsync(new(new string('ç', 257), Time), default));
        await ThrowsAsync<ArgumentException>(() => store.RegisterTaskAsync(new("task\0tail", null, Time), default));
        await ThrowsAsync<ArgumentOutOfRangeException>(() => store.RegisterProjectAsync(new("valid", DateTimeOffset.MinValue), default));
        await ThrowsAsync<ArgumentException>(() => store.StartExecutionAsync(Guid.NewGuid(), 1, Guid.NewGuid(), Time, default, default));
        await ThrowsAsync<ArgumentException>(() => store.StartExecutionAsync(Guid.NewGuid(), 1, Guid.NewGuid(), Time,
            [new((ExecutionStage)999, ExecutionStageOutcome.Passed, Time)], default));
        await ThrowsAsync<ArgumentOutOfRangeException>(() => store.FinishExecutionAsync(Guid.NewGuid(), 0, Time,
            ExecutionCompletion.Interrupted(), [], default));
        await ThrowsAsync<ArgumentException>(() => store.CreateExecutionAsync(new ExecutionRecord(Guid.NewGuid(), "task",
            null, "provider", ExecutionMode.PureInference, Time).Start(1, Guid.NewGuid(), Time), default));
    }

    private static async Task RepositoryPreCancellationWinsBeforeValidation()
    {
        using var source = RuntimeSource();
        source.Dispose();
        var store = new PostgreSqlOrchestrationPersistence(source);
        var token = new CancellationToken(true);
        foreach (var call in new Func<Task>[]
        {
            () => store.RegisterProjectAsync(null!, token),
            () => store.RegisterTaskAsync(null!, token),
            () => store.CreateExecutionAsync(null!, token),
            () => store.StartExecutionAsync(Guid.Empty, 0, Guid.Empty, default, default, token),
            () => store.FinishExecutionAsync(Guid.Empty, 0, default, null!, default, token),
            () => store.AppendQuotaObservationAsync(null!, token),
            () => store.GetExecutionAsync(Guid.Empty, token),
            () => store.ReadExecutionHistoryAsync("", null, null!, token),
            () => store.ReadStageHistoryAsync(Guid.Empty, null!, token),
            () => store.ReadQuotaHistoryAsync("", null!, token)
        })
        {
            var error = await ThrowsAsync<OperationCanceledException>(call);
            Check(error.CancellationToken == token, "Cancellation must win before I/O and preserve the caller token.");
        }
    }

    private static async Task RepositoryRedactsConnectionFailure()
    {
        using var source = RuntimeSource();
        source.Dispose();
        var store = new PostgreSqlOrchestrationPersistence(source);
        var error = await ThrowsAsync<PostgreSqlPersistenceException>(() => store.GetExecutionAsync(Guid.NewGuid(), default));
        Check(error.InnerException is null && !error.CommitMayHaveSucceeded &&
            error.Message == "The PostgreSQL persistence operation failed." &&
            error.Operation == nameof(store.GetExecutionAsync) && error.SqlState is null, "Only safe diagnostics are returned.");
        var writeError = await ThrowsAsync<PostgreSqlPersistenceException>(() => store.RegisterProjectAsync(new("synthetic", Time), default));
        Check(writeError.Operation == nameof(store.RegisterProjectAsync), "Retain the repository entry point on write failure.");
    }

    private static Task CommitAbortRequiresServerEvidence()
    {
        foreach (var state in new[] { PostgresErrorCodes.SerializationFailure, PostgresErrorCodes.DeadlockDetected })
        {
            var aborted = new PostgreSqlPersistenceException("Commit", new PostgresException("fixture", "ERROR", "ERROR", state), true);
            Check(!aborted.CommitMayHaveSucceeded && aborted.SqlState == state &&
                aborted.Message == "The PostgreSQL persistence operation failed.", "A server-confirmed rollback is conclusive.");
        }
        foreach (var failure in new Exception[] { new NpgsqlException("fixture transport loss"),
            new PostgresException("fixture", "ERROR", "ERROR", "08007"), new TimeoutException(), new OperationCanceledException() })
        {
            Check(new PostgreSqlPersistenceException("Commit", failure, true).CommitMayHaveSucceeded,
                "An unacknowledged commit requires durable state inspection.");
        }
        return Task.CompletedTask;
    }

    private static Task LiveDiagnosticsOnlyIncludeKnownSqlStates()
    {
        const string secret = "synthetic sensitive database detail";
        var driver = new PostgresException(secret, "ERROR", "ERROR", PostgresErrorCodes.CheckViolation, detail: secret);
        var error = new PostgreSqlPersistenceException("FinishExecutionAsync", driver, true);
        Check(LivePersistenceVerification.FailureDiagnostic("atomic_finalisation", error, "Ignored") ==
            "LIVE diagnostic atomic_finalisation FinishExecutionAsync postgresql 23514 commit_uncertain" &&
            error.InnerException is null && !error.ToString().Contains(secret, StringComparison.Ordinal),
            "Expose only known diagnostic fields, including uncertainty.");

        var other = new PostgresException(secret, "ERROR", "ERROR", "P0001", detail: secret);
        Check(LivePersistenceVerification.FailureDiagnostic("repository_roundtrip", other, "RejectStartWithoutAttemptAsync") ==
            "LIVE diagnostic repository_roundtrip RejectStartWithoutAttemptAsync postgresql - no_uncertain_commit_reported",
            "Omit SQLSTATEs outside the allowlist and all exception details.");
        return Task.CompletedTask;
    }

    private static async Task ConcurrentVerificationPreservesUncertainCommit()
    {
        var failure = new PostgreSqlPersistenceException("StartExecutionAsync", new InvalidOperationException(), false);
        var uncertain = new PostgreSqlPersistenceException("StartExecutionAsync", new TimeoutException(), true);
        var error = await ThrowsAsync<PostgreSqlPersistenceException>(() =>
            LivePersistenceVerification.ObserveConcurrentWritesAsync(
                Task.FromException<PersistenceWriteResult>(failure), Task.FromException<PersistenceWriteResult>(uncertain)));
        Check(ReferenceEquals(error, uncertain), "An earlier ordinary failure must not conceal an uncertain commit.");
    }

    private static Task CompletionCodecRoundTripsAllowlistedFields()
    {
        const string privateText = "synthetic private payload";
        var usage = new ObservedExecutionResources
        {
            Attempts = 1, Tokens = new(5, 0, null, 0, 0), PrepaidCreditDebit = new(0, "EUR"),
            MeteredSpend = new(0.0000000000000000000000000001m, "USD"), AdditionalUsageCredits = 0
        };
        var result = new CoordinatedExecutionResult(CoordinatedExecutionOutcome.ResultValidationFailed,
            CoordinationReason.ExpectedResponseMismatch, [], TimeSpan.FromTicks(1), usage)
        {
            PolicyOutcome = ExecutionPolicyOutcome.Allowed,
            PolicyReason = new(ExecutionPolicyReasonCode.Compatible, privateText) { Access = ExecutionAccess.FilesystemRead },
            FinalBudget = new(BudgetOutcome.Allowed, BudgetReasonCode.WithinBudget, Time),
            ProviderStatus = ExecutionStatus.Succeeded,
            ProviderExitCode = 0,
            ExpectedResponseMatched = false,
            FinalResponse = privateText
        };
        var terminal = ExecutionCompletion.FromResult(result, false);
        var json = PersistenceEvidence.Encode(CompletionEvidence.From(terminal));
        var restored = PersistenceEvidence.Decode<CompletionEvidence>(json).Restore(terminal.State, usage);
        Check(!json.Contains(privateText, StringComparison.Ordinal) &&
            !json.Contains("FinalResponse", StringComparison.Ordinal) &&
            !json.Contains("MeteredSpend", StringComparison.Ordinal) && restored == terminal,
            "Typed policy and provider evidence round-trip without output, messages or accounting payloads.");
        return Task.CompletedTask;
    }

    private static Task InterruptedCodecPreservesUnknownMeasurements()
    {
        var interrupted = ExecutionCompletion.Interrupted();
        var json = PersistenceEvidence.Encode(CompletionEvidence.From(interrupted));
        var restored = PersistenceEvidence.Decode<CompletionEvidence>(json).Restore(interrupted.State, new());
        Check(restored == interrupted && restored.Consumption is
            { Attempts: null, Duration: null, Tokens: null, AdditionalUsageCredits: null, MeteredSpend: null },
            "An unobserved result does not acquire default zero measurements.");
        return Task.CompletedTask;
    }

    private static Task QuotaCodecPreservesOrderAndNormalisesInstants()
    {
        var before = new CoordinatedQuotaEvidence(null, [new(new(0, null, Time), null, false, null, null),
            new(null, new(100, 60, null), null, 0, Time.AddTicks(1))], Time,
            new(QuotaObservationSource.ProviderNotification, Time, Time) { FromCache = true });
        var after = PersistenceEvidence.Decode<CoordinatedQuotaEvidence>(PersistenceEvidence.Encode(before));
        Check(after.Buckets.SequenceEqual(before.Buckets) && after.Observation == before.Observation &&
            after.ObservedAt?.Offset == TimeSpan.Zero && after.Buckets[1].IndividualResetsAt?.UtcTicks == Time.UtcTicks + 1,
            "Quota keeps structural ordering, unknowns, provider provenance and UTC instants.");
        return Task.CompletedTask;
    }

    private static Task CompletionRejectsUndefinedPolicyEvidence()
    {
        var result = new CoordinatedExecutionResult(CoordinatedExecutionOutcome.ExecutionPolicyDenied,
            CoordinationReason.ExecutionPolicy, [], TimeSpan.Zero, new())
        {
            PolicyOutcome = (ExecutionPolicyOutcome)99
        };
        ExpectArgument(() => ExecutionCompletion.FromResult(result, false));
        return Task.CompletedTask;
    }

    private static Task MigrationTwoEmbedsRelationalAndPrivilegeBoundaries()
    {
        var migrations = MigrationCatalog.LoadEmbedded().Migrations;
        Check(migrations.Select(item => item.Id).SequenceEqual([1L, 2L, 3L, 4L, 5L, 6L, 7L, 8L, 9L, 10L, 11L, 12L, 13L, 14L, 15L, 16L, 17L, 18L, 19L, 20L, 21L, 22L, 23L, 24L, 25L, 26L, 27L, 28L, 29L, 30L, 31L, 32L, 33L, 34L, 35L, 36L, 37L, 38L, 39L, 40L, 41L, 42L, 43L, 44L, 45L, 46L, 47L, 48L, 49L, 50L, 51L, 52L, 53L, 54L, 55L, 56L, 57L, 58L, 59L, 60L, 61L]), "Ordered embedded migrations including durable scheduling, accounting, clarification, workspace membership, work sources, member credits, draft publication , reporting metadata and operational evidence.");
        Check(migrations[0].Checksum == "da0c64431d4d74e52725837c6ee8401eb4b8330a6087331f3de160789225f3c8" &&
            migrations[1].Checksum == "6561a864038f48d92bdb6470eb148b5fc0a48e58314c33e44f4500ab1ca24021",
            "Both applied migrations must retain their exact bytes in the build.");
        var sql = migrations[1].Sql;
        Check(sql.Contains("UNIQUE NULLS NOT DISTINCT (task_id, project_id)", StringComparison.Ordinal) &&
            sql.Contains("input_tokens bigint", StringComparison.Ordinal) &&
            sql.Contains("additional_usage_credits numeric", StringComparison.Ordinal) &&
            sql.Contains("FOREIGN KEY (execution_id, provider_id)", StringComparison.Ordinal) &&
            sql.Contains("GRANT UPDATE (state, version, finished_at)", StringComparison.Ordinal) &&
            !sql.Contains("SECURITY DEFINER", StringComparison.Ordinal) &&
            !sql.Contains("ALTER DEFAULT PRIVILEGES", StringComparison.Ordinal),
            "Migration defines scoped identity, typed consumption, correlation, and explicit runtime privileges.");
        return Task.CompletedTask;
    }

    private static async Task LiveTargetGuardPrecedesCredentialRead()
    {
        var rejected = new[] { "production", "engineering_orchestrator_test", "TEST" };
        foreach (var target in rejected)
        {
            string[] args = ["--live-test", "--environment", target, "--authorize", "CONFIRM_TEST_MIGRATION_AND_FIXTURES",
                "--migration-checksum", new string('a', 64)];
            Check(LivePersistenceVerification.Parse(args) is null, "Reject targets outside the fixed test alias.");
            var opened = false;
            var output = Console.Out;
            using var captured = new StringWriter();
            int status;
            try
            {
                Console.SetOut(captured);
                status = await LivePersistenceVerification.RunAsync(args, true, () =>
                {
                    opened = true;
                    return Stream.Null;
                });
            }
            finally
            {
                Console.SetOut(output);
            }
            Check(status == 2 && !opened, "Invalid targets must fail before credential I/O.");
        }
    }

    private static async Task LiveCredentialsRequireTwoExactInputs()
    {
        var one = new string('a', 64);
        var two = new string('b', 64);
        using var valid = new MemoryStream(Encoding.ASCII.GetBytes(one + two));
        Check(await LivePersistenceVerification.ReadCredentialsAsync(valid, default) == (one, two),
            "Use exactly two private inputs from the pipe.");
        var mixed = string.Concat(new string('A', 32), new string('f', 32));
        using var mixedCase = new MemoryStream(Encoding.ASCII.GetBytes(mixed + mixed.ToLowerInvariant()));
        Check(await LivePersistenceVerification.ReadCredentialsAsync(mixedCase, default) == (mixed, mixed.ToLowerInvariant()),
            "Credential identity and transport preserve the exact spelling of ASCII hex.");
        foreach (var text in new[] { one, one + one, one + two + "\n", one + new string('g', 64) })
        {
            using var invalid = new MemoryStream(Encoding.ASCII.GetBytes(text));
            await ThrowsAsync<InvalidOperationException>(() => LivePersistenceVerification.ReadCredentialsAsync(invalid, default));
        }
    }

    private static PostgreSqlConnectionSource RuntimeSource() => new(
        Create(PostgreSqlConnectionPurpose.TestRuntime) with { Host = "postgresql.example.invalid", Port = 1 }, Password);

    private static async Task<TException> ThrowsAsync<TException>(Func<Task> action) where TException : Exception
    {
        try
        {
            await action();
        }
        catch (TException error)
        {
            return error;
        }
        throw new InvalidOperationException("An expected validation or failure did not occur.");
    }
}
