using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Authentication;
using Npgsql;

namespace Orchestrix.Persistence.PostgreSql.Migrations;

public enum MigrationAction { Status, Validate, Plan, Apply }
public enum MigrationInfrastructure { Uninitialised, Empty, Existing, Unexpected }
public enum MigrationError
{
    None, InvalidRequest, MissingMigrationAuthorisation, MissingProductionAuthorisation, InvalidCatalog,
    Authentication, ConnectionFailure, IdentityMismatch, Timeout, Cancelled, UnexpectedInfrastructure, Drift,
    ExecutionFailure, UncertainCommit, CleanupUncertain
}

public sealed record MigrationRequest(MigrationAction Action, bool AllowMigration = false, bool AllowProduction = false)
{
    public MigrationError Validate(PostgreSqlConnectionPurpose purpose)
    {
        if (!Enum.IsDefined(Action) ||
            purpose is not (PostgreSqlConnectionPurpose.TestMigration or PostgreSqlConnectionPurpose.ProductionMigration))
            return MigrationError.InvalidRequest;

        if (Action != MigrationAction.Apply)
            return AllowMigration || AllowProduction ? MigrationError.InvalidRequest : MigrationError.None;

        if (AllowProduction && purpose != PostgreSqlConnectionPurpose.ProductionMigration)
            return MigrationError.InvalidRequest;
        if (!AllowMigration)
            return MigrationError.MissingMigrationAuthorisation;
        if (purpose == PostgreSqlConnectionPurpose.ProductionMigration && !AllowProduction)
            return MigrationError.MissingProductionAuthorisation;

        return MigrationError.None;
    }
}

public sealed record MigrationResult(
    MigrationError Error,
    MigrationInfrastructure? Infrastructure = null,
    MigrationPlan? Plan = null,
    ImmutableArray<AppliedMigration> Committed = default,
    long? FailedMigrationId = null,
    bool CleanupUncertain = false,
    string? Detail = null);

public sealed class MigrationRunner
{
    internal static readonly TimeSpan OperationTimeout = TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(5);
    private readonly MigrationCatalog _catalog;
    private readonly TimeSpan _lockTimeout;
    private readonly TimeSpan _retryDelay;

    public MigrationRunner(MigrationCatalog catalog) : this(catalog, LockTimeout, TimeSpan.FromMilliseconds(100)) { }

    internal MigrationRunner(MigrationCatalog catalog, TimeSpan lockTimeout, TimeSpan retryDelay)
    {
        _catalog = catalog;
        _lockTimeout = lockTimeout;
        _retryDelay = retryDelay;
    }

    public Task<MigrationResult> RunAsync(PostgreSqlConnectionSource source, MigrationRequest request,
        CancellationToken cancellationToken = default)
    {
        var validation = request.Validate(source.Purpose);
        if (validation != MigrationError.None)
            return Task.FromResult(new MigrationResult(validation, Committed: []));
        if (source.Lineage != _catalog.Lineage)
            return Task.FromResult(new MigrationResult(MigrationError.InvalidCatalog, Committed: []));

        return RunAsync(source.Purpose, request, async token =>
        {
            var (connection, discard) = await source.OpenMigrationConnectionAsync(token);
            return new PostgreSqlMigrationSession(connection, source.Purpose, discard, source.PortableBoundary);
        }, cancellationToken);
    }

    internal async Task<MigrationResult> RunAsync(PostgreSqlConnectionPurpose purpose, MigrationRequest request,
        Func<CancellationToken, ValueTask<IMigrationSession>> open, CancellationToken cancellationToken)
    {
        var validation = request.Validate(purpose);
        if (validation != MigrationError.None)
            return new(validation, Committed: []);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(OperationTimeout);
        var token = deadline.Token;
        IMigrationSession? session = null;
        var lockHeld = false;
        var discard = false;
        var cleanupUncertain = false;
        long? migrationId = null;
        MigrationInfrastructure? infrastructure = null;
        var committed = ImmutableArray.CreateBuilder<AppliedMigration>();
        MigrationResult result;

        try
        {
            token.ThrowIfCancellationRequested();
            session = await open(token);
            if (!await session.VerifyIdentityAsync(token))
                throw new MigrationValidationException(MigrationError.IdentityMismatch, "Unexpected database or session identity.");

            using (var lockDeadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                lockDeadline.CancelAfter(_lockTimeout);
                try
                {
                    do
                    {
                        // A missing reply can mean the server acquired the session lock.
                        lockDeadline.Token.ThrowIfCancellationRequested();
                        cleanupUncertain = discard = true;
                        lockHeld = await session.TryLockAsync(lockDeadline.Token);
                        cleanupUncertain = discard = false;
                        if (!lockHeld)
                            await Task.Delay(_retryDelay, lockDeadline.Token);
                    }
                    while (!lockHeld);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw new TimeoutException();
                }
            }

            var history = await InTransactionAsync(session, false, tx => tx.ReadHistoryAsync(token));
            infrastructure = history.Infrastructure;
            EnsureSessionUsable();
            if (infrastructure == MigrationInfrastructure.Unexpected)
                throw new MigrationValidationException(MigrationError.UnexpectedInfrastructure, "Unexpected migration infrastructure.");

            var plan = MigrationPlan.Create(_catalog, history.Applied);
            if (request.Action == MigrationAction.Apply)
            {
                if (infrastructure == MigrationInfrastructure.Uninitialised)
                {
                    await InTransactionAsync(session, true, async tx =>
                    {
                        await tx.BootstrapAsync(token);
                        var created = await tx.ReadHistoryAsync(token);
                        if (created.Infrastructure != MigrationInfrastructure.Empty)
                            throw new MigrationValidationException(MigrationError.UnexpectedInfrastructure, "Migration bootstrap validation failed.");
                        return true;
                    });
                    infrastructure = MigrationInfrastructure.Empty;
                    EnsureSessionUsable();
                }

                var lastAppliedAt = plan.Applied.IsEmpty ? DateTimeOffset.MinValue : plan.Applied[^1].AppliedAt;
                foreach (var migration in plan.Pending)
                {
                    migrationId = migration.Id;
                    var row = await InTransactionAsync(session, true, async tx =>
                    {
                        var elapsed = Stopwatch.StartNew();
                        await tx.ExecuteSqlAsync(migration, token);
                        var recorded = await tx.RecordAsync(migration, elapsed.ElapsedMilliseconds, token);
                        if (recorded.AppliedAt < lastAppliedAt)
                            throw new MigrationValidationException(MigrationError.Drift, "Database migration timestamp moved backwards.");
                        return recorded;
                    });
                    committed.Add(row);
                    lastAppliedAt = row.AppliedAt;
                    infrastructure = MigrationInfrastructure.Existing;
                    migrationId = null;
                    EnsureSessionUsable();
                }

                plan = new(plan.Applied.AddRange(committed), []);
            }

            token.ThrowIfCancellationRequested();
            result = new(MigrationError.None, infrastructure, plan, committed.ToImmutable());
        }
        catch (Exception error)
        {
            var code = Classify(error, cancellationToken, token, session is null);
            result = new(code, infrastructure, Committed: committed.ToImmutable(), FailedMigrationId: migrationId,
                Detail: (error as MigrationValidationException)?.Message);
        }
        finally
        {
            if (session is not null)
            {
                if (lockHeld && !discard)
                {
                    try
                    {
                        using var cleanup = new CancellationTokenSource(CleanupTimeout);
                        discard = !await session.UnlockAsync(cleanup.Token);
                    }
                    catch (Exception)
                    {
                        discard = true;
                    }

                    cleanupUncertain |= discard;
                }

                try
                {
                    if (discard)
                        session.Discard();
                }
                catch (Exception)
                {
                    cleanupUncertain = true;
                }
                finally
                {
                    try { await session.DisposeAsync(); }
                    catch (Exception) { cleanupUncertain = true; }
                }
            }
        }

        if (!cleanupUncertain)
            return result;

        return result with
        {
            Error = result.Error == MigrationError.None ? MigrationError.CleanupUncertain : result.Error,
            CleanupUncertain = true,
            Plan = null
        };

        void EnsureSessionUsable()
        {
            if (cleanupUncertain)
                throw new MigrationValidationException(MigrationError.CleanupUncertain, "Transaction cleanup could not be confirmed.");
        }

        async Task<T> InTransactionAsync<T>(IMigrationSession active, bool write, Func<IMigrationTransaction, Task<T>> work)
        {
            var transaction = await active.BeginAsync(token);
            var commitStarted = false;
            try
            {
                await transaction.ConfigureAsync(readOnly: !write, token);
                var value = await work(transaction);
                token.ThrowIfCancellationRequested();
                if (write)
                {
                    commitStarted = true;
                    await transaction.CommitAsync(token);
                }
                else
                {
                    await transaction.RollbackAsync(token);
                }
                return value;
            }
            catch (Exception)
            {
                if (commitStarted)
                {
                    discard = true;
                    throw new MigrationValidationException(MigrationError.UncertainCommit, "Commit acknowledgement was unavailable. Reconcile before retrying.");
                }

                try
                {
                    using var cleanup = new CancellationTokenSource(CleanupTimeout);
                    await transaction.RollbackAsync(cleanup.Token);
                }
                catch (Exception)
                {
                    cleanupUncertain = discard = true;
                }
                throw;
            }
            finally
            {
                try { await transaction.DisposeAsync(); }
                catch (Exception) { cleanupUncertain = discard = true; }
            }
        }
    }

    private static MigrationError Classify(Exception error, CancellationToken caller, CancellationToken deadline, bool opening)
    {
        if (error is MigrationValidationException validation)
            return validation.Error;
        if (caller.IsCancellationRequested)
            return MigrationError.Cancelled;
        if (deadline.IsCancellationRequested || error is TimeoutException ||
            error is NpgsqlException { InnerException: TimeoutException } ||
            error is PostgresException { SqlState: "57014" or "55P03" })
            return MigrationError.Timeout;
        if (error is OperationCanceledException)
            return MigrationError.Cancelled;
        if (error is AuthenticationException || error is NpgsqlException { InnerException: AuthenticationException } ||
            error is PostgresException postgres && postgres.SqlState.StartsWith("28", StringComparison.Ordinal))
            return MigrationError.Authentication;

        return opening ? MigrationError.ConnectionFailure : MigrationError.ExecutionFailure;
    }
}

internal sealed record MigrationHistory(MigrationInfrastructure Infrastructure, ImmutableArray<AppliedMigration> Applied);

internal interface IMigrationSession : IAsyncDisposable
{
    Task<bool> VerifyIdentityAsync(CancellationToken token);
    Task<bool> TryLockAsync(CancellationToken token);
    Task<bool> UnlockAsync(CancellationToken token);
    Task<IMigrationTransaction> BeginAsync(CancellationToken token);
    void Discard();
}

internal interface IMigrationTransaction : IAsyncDisposable
{
    Task ConfigureAsync(bool readOnly, CancellationToken token);
    Task<MigrationHistory> ReadHistoryAsync(CancellationToken token);
    Task BootstrapAsync(CancellationToken token);
    Task ExecuteSqlAsync(MigrationDefinition migration, CancellationToken token);
    Task<AppliedMigration> RecordAsync(MigrationDefinition migration, long durationMs, CancellationToken token);
    Task CommitAsync(CancellationToken token);
    Task RollbackAsync(CancellationToken token);
}
