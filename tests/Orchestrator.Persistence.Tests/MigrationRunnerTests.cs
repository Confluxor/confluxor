using System.Collections.Immutable;
using Orchestrator.Persistence.PostgreSql;
using Orchestrator.Persistence.PostgreSql.Migrations;
using static ConfigurationTests;
using static MigrationCatalogTests;

static class MigrationRunnerTests
{
    internal static readonly (string Name, Func<Task> Run)[] Cases =
    [
        (nameof(RuntimePurposeRejectedBeforeOpen), RuntimePurposeRejectedBeforeOpen),
        (nameof(MigrationTargetIdentitiesAreFixed), MigrationTargetIdentitiesAreFixed),
        (nameof(UnsupportedMigrationTargetIdentitiesAreRejected), UnsupportedMigrationTargetIdentitiesAreRejected),
        (nameof(IdentityMismatchBeforeLock), IdentityMismatchBeforeLock),
        (nameof(AuthenticationFailureIsSanitised), AuthenticationFailureIsSanitised),
        (nameof(ReadOnlyActionsInspectWithoutMutation), ReadOnlyActionsInspectWithoutMutation),
        (nameof(MetadataSchemaInspectionRequiresOwnerOnlyAcl), MetadataSchemaInspectionRequiresOwnerOnlyAcl),
        (nameof(MigrationHistoryInspectionChecksRuntimePrivileges), MigrationHistoryInspectionChecksRuntimePrivileges),
        (nameof(UnexpectedInfrastructureIsNeverAdopted), UnexpectedInfrastructureIsNeverAdopted),
        (nameof(DriftStopsApplyBeforeMutation), DriftStopsApplyBeforeMutation),
        (nameof(AuthorisedBootstrapWithEmptyCatalog), AuthorisedBootstrapWithEmptyCatalog),
        (nameof(EmbeddedMigrationRunsAfterSeparateBootstrap), EmbeddedMigrationRunsAfterSeparateBootstrap),
        (nameof(InvalidBootstrapRollsBack), InvalidBootstrapRollsBack),
        (nameof(LockContentionIsBounded), LockContentionIsBounded),
        (nameof(UnacknowledgedLockDiscardsSession), UnacknowledgedLockDiscardsSession),
        (nameof(CancelledLockAcquisitionDiscardsSession), CancelledLockAcquisitionDiscardsSession),
        (nameof(EachMigrationCommitsWithItsHistory), EachMigrationCommitsWithItsHistory),
        (nameof(SqlFailureRollsBackAndStops), SqlFailureRollsBackAndStops),
        (nameof(HistoryInsertFailureRollsBack), HistoryInsertFailureRollsBack),
        (nameof(RollbackFailureDiscardsSession), RollbackFailureDiscardsSession),
        (nameof(TransactionCleanupFailureStopsFurtherMigrations), TransactionCleanupFailureStopsFurtherMigrations),
        (nameof(UnlockFailureDiscardsSession), UnlockFailureDiscardsSession),
        (nameof(PreCancelledRunDoesNotOpen), PreCancelledRunDoesNotOpen),
        (nameof(CancellationDuringSqlRollsBackAndUnlocks), CancellationDuringSqlRollsBackAndUnlocks),
        (nameof(CommitFailurePreventsRetry), CommitFailurePreventsRetry),
        (nameof(CancellationDuringCommitIsUncertain), CancellationDuringCommitIsUncertain),
        (nameof(BootstrapCommitFailureIsUncertain), BootstrapCommitFailureIsUncertain)
    ];

    private static readonly MigrationRequest Apply = new(MigrationAction.Apply, AllowMigration: true);
    private static readonly MigrationDefinition First = Definition(2, "first");
    private static readonly MigrationDefinition Second = Definition(10, "second");
    private static readonly MigrationDefinition Third = Definition(30, "third");
    private static readonly MigrationCatalog Catalog = new([First, Second, Third]);

    private static async Task RuntimePurposeRejectedBeforeOpen()
    {
        foreach (var purpose in new[] { PostgreSqlConnectionPurpose.TestRuntime, PostgreSqlConnectionPurpose.ProductionRuntime })
        {
            var session = new Session();
            var result = await Run(session, Apply, purpose: purpose);
            Check(result.Error == MigrationError.InvalidRequest && session.Events.Count == 0, "Reject before acquisition.");
        }
    }

    private static Task MigrationTargetIdentitiesAreFixed()
    {
        Check(PostgreSqlMigrationSession.IdentityFor(PostgreSqlConnectionPurpose.ProductionMigration) == new PostgreSqlMigrationSession.MigrationIdentity(
            "engineering_orchestrator", "orchestrator_migrator", "orchestrator_owner", "orchestrator_app",
            "SET LOCAL ROLE orchestrator_owner"), "Production maps only to the production identities.");
        Check(PostgreSqlMigrationSession.IdentityFor(PostgreSqlConnectionPurpose.TestMigration) == new PostgreSqlMigrationSession.MigrationIdentity(
            "engineering_orchestrator_test", "orchestrator_test_migrator", "orchestrator_test_owner", "orchestrator_test",
            "SET LOCAL ROLE orchestrator_test_owner"), "Test maps only to the test identities.");
        return Task.CompletedTask;
    }

    private static Task UnsupportedMigrationTargetIdentitiesAreRejected()
    {
        foreach (var purpose in new[]
        {
            PostgreSqlConnectionPurpose.ProductionRuntime, PostgreSqlConnectionPurpose.TestRuntime, (PostgreSqlConnectionPurpose)999
        })
            ExpectArgument(() => PostgreSqlMigrationSession.IdentityFor(purpose));
        return Task.CompletedTask;
    }

    private static async Task IdentityMismatchBeforeLock()
    {
        var session = new Session { IdentityValid = false };
        Check((await Run(session, Apply)).Error == MigrationError.IdentityMismatch, "Reject unexpected session identity.");
        CheckEvents(session, "open", "identity", "dispose");
    }

    private static async Task AuthenticationFailureIsSanitised()
    {
        var session = new Session
        {
            Failure = evt => evt == "open"
                ? new System.Security.Authentication.AuthenticationException("synthetic credential diagnostic") : null
        };
        var result = await Run(session, Apply);
        Check(result.Error == MigrationError.Authentication && result.Detail is null, "Authentication reports a code only.");
        CheckEvents(session, "open");
    }

    private static async Task ReadOnlyActionsInspectWithoutMutation()
    {
        foreach (var action in new[] { MigrationAction.Status, MigrationAction.Validate, MigrationAction.Plan })
        {
            var session = new Session { State = MigrationInfrastructure.Uninitialised };
            var result = await Run(session, new(action));
            Check(result.Error == MigrationError.None && result.Infrastructure == MigrationInfrastructure.Uninitialised &&
                  result.Plan?.Pending.Length == 3, "Read-only actions can plan an uninitialised target.");
            CheckEvents(session, "open", "identity", "try_lock", "begin", "read_only", "read", "rollback", "end_tx", "unlock", "dispose");
        }

        var empty = await Run(new Session(), new(MigrationAction.Status));
        var existing = await Run(new Session { State = MigrationInfrastructure.Existing, Applied = [Row(First)] },
            new(MigrationAction.Status));
        Check(empty.Infrastructure == MigrationInfrastructure.Empty && existing.Infrastructure == MigrationInfrastructure.Existing &&
              existing.Plan?.Applied.Length == 1, "Differentiate empty and existing valid history.");
    }

    // These checks guard the SQL predicates. PostgreSQL privilege evaluation is a separate live check.
    private static Task MetadataSchemaInspectionRequiresOwnerOnlyAcl()
    {
        const string ownerOnly = """
            SELECT FROM aclexplode(COALESCE(n.nspacl, acldefault('n', n.nspowner))) AS acl
            WHERE acl.grantee <> n.nspowner
            """;
        Check(MigrationHistorySql.Inspect.Contains(
            ownerOnly.Replace("\n", "\n        ") + "\n    )", StringComparison.Ordinal),
            "Every non-owner metadata schema grantee must be rejected.");
        Check(MigrationHistorySql.Inspect.Contains("NOT has_schema_privilege(runtime.oid, n.oid, 'USAGE, CREATE')",
            StringComparison.Ordinal), "Check both effective schema privileges for the mapped runtime role.");
        return Task.CompletedTask;
    }

    private static Task MigrationHistoryInspectionChecksRuntimePrivileges()
    {
        var sql = MigrationHistorySql.Inspect;
        Check(sql.Contains("WHERE acl.grantee <> c.relowner", StringComparison.Ordinal) &&
              sql.Contains("OR a.attacl IS NOT NULL", StringComparison.Ordinal), "Keep table and column ACL restrictions.");
        Check(sql.Contains("NOT has_table_privilege(runtime.oid, c.oid, 'SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER, MAINTAIN')",
            StringComparison.Ordinal), "Check every PostgreSQL 17 table privilege for the mapped runtime role.");
        Check(sql.Contains("NOT has_any_column_privilege(runtime.oid, c.oid, 'SELECT, INSERT, UPDATE, REFERENCES')",
            StringComparison.Ordinal), "Check every column privilege for the mapped runtime role.");
        return Task.CompletedTask;
    }

    private static async Task UnexpectedInfrastructureIsNeverAdopted()
    {
        foreach (var request in new[] { new MigrationRequest(MigrationAction.Status), new(MigrationAction.Validate), Apply })
        {
            var session = new Session { State = MigrationInfrastructure.Unexpected };
            var result = await Run(session, request);
            Check(result.Error == MigrationError.UnexpectedInfrastructure && result.Infrastructure == MigrationInfrastructure.Unexpected &&
                  !session.Events.Contains("bootstrap"), "Unexpected history must fail closed.");
        }
    }

    private static async Task DriftStopsApplyBeforeMutation()
    {
        var session = new Session { State = MigrationInfrastructure.Existing, Applied = [Row(Second)] };
        var result = await Run(session, Apply);
        Check(result.Error == MigrationError.Drift && result.Committed.IsEmpty && !session.Events.Contains("write"),
            "Drift must stop before writes.");
    }

    private static async Task AuthorisedBootstrapWithEmptyCatalog()
    {
        var session = new Session { State = MigrationInfrastructure.Uninitialised };
        var result = await Run(session, Apply, catalog: new([]));
        Check(result.Error == MigrationError.None && result.Infrastructure == MigrationInfrastructure.Empty && result.Committed.IsEmpty,
            "Bootstrap is independently committed, even for an empty catalog.");
        CheckEvents(session, "open", "identity", "try_lock", "begin", "read_only", "read", "rollback", "end_tx",
            "begin", "write", "bootstrap", "read", "commit", "end_tx", "unlock", "dispose");
    }

    private static async Task InvalidBootstrapRollsBack()
    {
        var session = new Session
        {
            State = MigrationInfrastructure.Uninitialised,
            BootstrapState = MigrationInfrastructure.Unexpected
        };
        var result = await Run(session, Apply);
        Check(result.Error == MigrationError.UnexpectedInfrastructure && !session.Events.Contains("commit") &&
              session.Events.TakeLast(6).SequenceEqual(["bootstrap", "read", "rollback", "end_tx", "unlock", "dispose"]),
            "Bootstrap validation runs before committing its DDL.");
    }

    private static async Task EmbeddedMigrationRunsAfterSeparateBootstrap()
    {
        var catalog = MigrationCatalog.LoadEmbedded();
        var session = new Session { State = MigrationInfrastructure.Uninitialised };
        var result = await Run(session, Apply, catalog: catalog);
        Check(result.Error == MigrationError.None && result.Committed.First().Checksum == InitialChecksum,
            "The first committed application migration uses its embedded checksum.");
        Check(session.Events.Take(19).SequenceEqual([
            "open", "identity", "try_lock", "begin", "read_only", "read", "rollback", "end_tx",
            "begin", "write", "bootstrap", "read", "commit", "end_tx",
            "begin", "write", "sql_1", "record_1", "commit"
        ]), "Commit bootstrap separately before executing and recording the embedded migration in one transaction.");
    }

    private static async Task LockContentionIsBounded()
    {
        var acquired = new Session { Lock = _ => Task.FromResult(false) };
        var result = await new MigrationRunner(Catalog, TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(5))
            .RunAsync(PostgreSqlConnectionPurpose.TestMigration, Apply, acquired.Open, default)
            .WaitAsync(TimeSpan.FromSeconds(3));
        Check(result.Error == MigrationError.Timeout && !result.CleanupUncertain && acquired.Events.Count(evt => evt == "try_lock") >= 1 &&
              !acquired.Events.Contains("begin") && !acquired.Events.Contains("unlock") && !acquired.Events.Contains("discard") &&
              acquired.Events[^1] == "dispose", "Confirmed contention is bounded and never starts a transaction.");
    }

    private static async Task UnacknowledgedLockDiscardsSession()
    {
        var session = new Session
        {
            Lock = async token => { await Task.Delay(Timeout.InfiniteTimeSpan, token); return true; }
        };
        var result = await new MigrationRunner(Catalog, TimeSpan.FromMilliseconds(100), TimeSpan.Zero)
            .RunAsync(PostgreSqlConnectionPurpose.TestMigration, Apply, session.Open, default)
            .WaitAsync(TimeSpan.FromSeconds(3));
        Check(result.Error == MigrationError.Timeout && result.CleanupUncertain && result.Plan is null,
            "In-flight lock timeout preserves the error and flags unconfirmed cleanup.");
        CheckEvents(session, "open", "identity", "try_lock", "discard", "dispose");
    }

    private static async Task CancelledLockAcquisitionDiscardsSession()
    {
        using var cancelling = new CancellationTokenSource();
        var session = new Session
        {
            Lock = token =>
            {
                cancelling.Cancel();
                return Task.FromCanceled<bool>(token);
            }
        };
        var result = await Run(session, new(MigrationAction.Validate), cancelling.Token);
        Check(result.Error == MigrationError.Cancelled && result.CleanupUncertain && result.Plan is null,
            "Caller cancellation during acquisition leaves cleanup unconfirmed.");
        CheckEvents(session, "open", "identity", "try_lock", "discard", "dispose");
    }

    private static async Task EachMigrationCommitsWithItsHistory()
    {
        var session = new Session();
        var result = await Run(session, Apply);
        Check(result.Error == MigrationError.None && result.Plan?.Pending.IsEmpty == true &&
              result.Committed.Select(row => row.Id).SequenceEqual([2L, 10L, 30L]), "Return the committed plan.");
        CheckEvents(session, "open", "identity", "try_lock", "begin", "read_only", "read", "rollback", "end_tx",
            "begin", "write", "sql_2", "record_2", "commit", "end_tx",
            "begin", "write", "sql_10", "record_10", "commit", "end_tx",
            "begin", "write", "sql_30", "record_30", "commit", "end_tx", "unlock", "dispose");
    }

    private static async Task SqlFailureRollsBackAndStops()
    {
        var session = new Session { Failure = evt => evt == "sql_10" ? new InvalidOperationException("synthetic secret") : null };
        var result = await Run(session, Apply);
        Check(result.Error == MigrationError.ExecutionFailure && result.FailedMigrationId == 10 &&
              result.Committed.SequenceEqual([Row(First)]) && result.Detail is null, "Report only confirmed commits and sanitised failure.");
        CheckEvents(session, "open", "identity", "try_lock", "begin", "read_only", "read", "rollback", "end_tx",
            "begin", "write", "sql_2", "record_2", "commit", "end_tx",
            "begin", "write", "sql_10", "rollback", "end_tx", "unlock", "dispose");
    }

    private static async Task HistoryInsertFailureRollsBack()
    {
        var session = new Session { Failure = evt => evt == "record_2" ? new InvalidOperationException() : null };
        var result = await Run(session, Apply);
        Check(result.Error == MigrationError.ExecutionFailure && result.Committed.IsEmpty && !session.Events.Contains("commit") &&
              session.Events.TakeLast(5).SequenceEqual(["record_2", "rollback", "end_tx", "unlock", "dispose"]), "History failure rolls SQL back.");
    }

    private static async Task RollbackFailureDiscardsSession()
    {
        var rollbacks = 0;
        var session = new Session
        {
            Failure = evt => evt == "sql_2" || (evt == "rollback" && ++rollbacks == 2)
                ? new InvalidOperationException() : null
        };
        var result = await Run(session, Apply);
        Check(result.Error == MigrationError.ExecutionFailure && result.CleanupUncertain && result.Committed.IsEmpty,
            "Rollback failure preserves the original non-success and flags cleanup.");
        Check(session.Events.TakeLast(3).SequenceEqual(["end_tx", "discard", "dispose"]), "Quarantine before disposal.");
    }

    private static async Task TransactionCleanupFailureStopsFurtherMigrations()
    {
        var transactionsEnded = 0;
        var session = new Session
        {
            Failure = evt => evt == "end_tx" && ++transactionsEnded == 2 ? new IOException() : null
        };
        var result = await Run(session, Apply);
        Check(result.Error == MigrationError.CleanupUncertain && result.Committed.SequenceEqual([Row(First)]) &&
              !session.Events.Contains("sql_10"), "Keep confirmed commits and stop on unconfirmed transaction cleanup.");
        Check(session.Events.TakeLast(3).SequenceEqual(["end_tx", "discard", "dispose"]), "Discard after cleanup failure.");
    }

    private static async Task UnlockFailureDiscardsSession()
    {
        foreach (var failure in new[] { false, true })
        {
            var session = new Session
            {
                UnlockSucceeded = false,
                Failure = evt => failure && evt == "unlock" ? new InvalidOperationException() : null
            };
            var result = await Run(session, new(MigrationAction.Validate));
            Check(result.Error == MigrationError.CleanupUncertain && result.CleanupUncertain && result.Plan is null,
                "A failed or missing unlock acknowledgement suppresses success.");
            Check(session.Events.TakeLast(3).SequenceEqual(["unlock", "discard", "dispose"]), "Discard takes precedence over pool return.");
        }
    }

    private static async Task PreCancelledRunDoesNotOpen()
    {
        var session = new Session();
        var result = await Run(session, Apply, new CancellationToken(true));
        Check(result.Error == MigrationError.Cancelled && session.Events.Count == 0, "Pre-cancellation stops before connection acquisition.");
    }

    private static async Task CancellationDuringSqlRollsBackAndUnlocks()
    {
        using var cancelling = new CancellationTokenSource();
        var session = new Session { OnEvent = evt => { if (evt == "sql_2") cancelling.Cancel(); } };
        var result = await Run(session, Apply, cancelling.Token);
        Check(result.Error == MigrationError.Cancelled && result.Committed.IsEmpty &&
              session.Events.TakeLast(5).SequenceEqual(["sql_2", "rollback", "end_tx", "unlock", "dispose"]),
            "Rollback and unlock must use independent cleanup tokens.");
    }

    private static async Task CommitFailurePreventsRetry()
    {
        var attempts = 0;
        var session = new Session
        {
            Failure = evt => evt == "commit" && ++attempts == 2 ? new IOException("synthetic transport failure") : null
        };
        var result = await Run(session, Apply);
        Check(result.Error == MigrationError.UncertainCommit && result.FailedMigrationId == 10 && result.Committed.Length == 1 &&
              attempts == 2 && !session.Events.Contains("sql_30"), "An uncertain commit is never retried.");
        Check(session.Events.TakeLast(3).SequenceEqual(["end_tx", "discard", "dispose"]), "Uncertain commit discards the physical session.");
    }

    private static async Task CancellationDuringCommitIsUncertain()
    {
        using var cancelling = new CancellationTokenSource();
        var session = new Session { OnEvent = evt => { if (evt == "commit") cancelling.Cancel(); } };
        var result = await Run(session, Apply, cancelling.Token);
        Check(result.Error == MigrationError.UncertainCommit && result.FailedMigrationId == 2 && result.Committed.IsEmpty &&
              session.Events.TakeLast(3).SequenceEqual(["end_tx", "discard", "dispose"]), "Cancellation during commit leaves an uncertain outcome.");
    }

    private static async Task BootstrapCommitFailureIsUncertain()
    {
        var session = new Session
        {
            State = MigrationInfrastructure.Uninitialised,
            Failure = evt => evt == "commit" ? new IOException() : null
        };
        var result = await Run(session, Apply);
        Check(result.Error == MigrationError.UncertainCommit && result.FailedMigrationId is null && !session.Events.Contains("sql_2"),
            "Uncertain bootstrap stops before migration execution.");
    }

    private static Task<MigrationResult> Run(Session session, MigrationRequest request, CancellationToken token = default,
        PostgreSqlConnectionPurpose purpose = PostgreSqlConnectionPurpose.TestMigration, MigrationCatalog? catalog = null) =>
        new MigrationRunner(catalog ?? Catalog).RunAsync(purpose, request, session.Open, token);

    private static void CheckEvents(Session session, params string[] expected) =>
        Check(session.Events.SequenceEqual(expected), "Unexpected migration event order.");

    private sealed class Session : IMigrationSession
    {
        internal List<string> Events { get; } = [];
        internal MigrationInfrastructure State { get; init; } = MigrationInfrastructure.Empty;
        internal MigrationInfrastructure BootstrapState { get; init; } = MigrationInfrastructure.Empty;
        internal ImmutableArray<AppliedMigration> Applied { get; init; } = [];
        internal bool IdentityValid { get; init; } = true;
        internal bool UnlockSucceeded { get; init; } = true;
        internal Func<CancellationToken, Task<bool>> Lock { get; init; } = _ => Task.FromResult(true);
        internal Func<string, Exception?>? Failure { get; init; }
        internal Action<string>? OnEvent { get; init; }

        internal ValueTask<IMigrationSession> Open(CancellationToken token)
        {
            Event("open", token);
            return ValueTask.FromResult<IMigrationSession>(this);
        }

        public Task<bool> VerifyIdentityAsync(CancellationToken token)
        {
            Event("identity", token);
            return Task.FromResult(IdentityValid);
        }

        public Task<bool> TryLockAsync(CancellationToken token)
        {
            Event("try_lock", token);
            return Lock(token);
        }

        public Task<bool> UnlockAsync(CancellationToken token)
        {
            Event("unlock", token);
            return Task.FromResult(UnlockSucceeded);
        }

        public Task<IMigrationTransaction> BeginAsync(CancellationToken token)
        {
            Event("begin", token);
            return Task.FromResult<IMigrationTransaction>(new Transaction(this));
        }

        public void Discard() => Event("discard");
        public ValueTask DisposeAsync()
        {
            Event("dispose");
            return ValueTask.CompletedTask;
        }

        private void Event(string evt, CancellationToken token = default)
        {
            Events.Add(evt);
            OnEvent?.Invoke(evt);
            token.ThrowIfCancellationRequested();
            if (Failure?.Invoke(evt) is { } failure)
                throw failure;
        }

        private sealed class Transaction(Session session) : IMigrationTransaction
        {
            private bool _bootstrapped;

            public Task ConfigureAsync(bool readOnly, CancellationToken token) => Record(readOnly ? "read_only" : "write", token);

            public Task<MigrationHistory> ReadHistoryAsync(CancellationToken token)
            {
                session.Event("read", token);
                return Task.FromResult(new MigrationHistory(_bootstrapped ? session.BootstrapState : session.State, session.Applied));
            }

            public Task BootstrapAsync(CancellationToken token)
            {
                _bootstrapped = true;
                return Record("bootstrap", token);
            }

            public Task ExecuteSqlAsync(MigrationDefinition migration, CancellationToken token) => Record($"sql_{migration.Id}", token);

            public Task<AppliedMigration> RecordAsync(MigrationDefinition migration, long durationMs, CancellationToken token)
            {
                session.Event($"record_{migration.Id}", token);
                return Task.FromResult(Row(migration));
            }

            public Task CommitAsync(CancellationToken token) => Record("commit", token);
            public Task RollbackAsync(CancellationToken token) => Record("rollback", token);

            public ValueTask DisposeAsync()
            {
                session.Event("end_tx");
                return ValueTask.CompletedTask;
            }

            private Task Record(string evt, CancellationToken token)
            {
                session.Event(evt, token);
                return Task.CompletedTask;
            }
        }
    }
}
