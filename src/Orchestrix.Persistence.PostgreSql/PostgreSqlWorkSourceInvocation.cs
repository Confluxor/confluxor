using System.Data;
using System.Diagnostics;
using System.Globalization;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IWorkSourceInvocationStorage
{
    public Task<Task<T>?> BeginWorkSourceInvocationAsync<T>(WorkSourceDecision decision, WorkSourceCheckpoint expected,
        Func<bool> current, Func<CancellationToken, Task<T>> launch, CancellationToken token) =>
        WithWorkSourceInvocationAsync<Task<T>?>(decision, expected, current,
            (invoke, ct) => Task.Factory.StartNew(() => invoke() ? launch(ct) : null, ct,
                TaskCreationOptions.DenyChildAttach, TaskScheduler.Default).WaitAsync(ct), token);

    public Task<bool> WriteWorkSourceInvocationAsync(WorkSourceDecision decision, WorkSourceCheckpoint expected,
        Func<bool> current, Action<CancellationToken> write, CancellationToken token) =>
        WithWorkSourceInvocationAsync<bool>(decision, expected, current, (invoke, ct) =>
        {
            if (!invoke()) return Task.FromResult(false);
            // The stock socket call cannot wait for writability. Keep the writer fence
            // until the syscall returns, including partial send and failure.
            write(ct);
            return Task.FromResult(true);
        }, token);

    private async Task<T> WithWorkSourceInvocationAsync<T>(WorkSourceDecision decision, WorkSourceCheckpoint expected,
        Func<bool> current, Func<Func<bool>, CancellationToken, Task<T>> invoke, CancellationToken token)
    {
        var cutoff = WorkSourceDecision.InvocationWindow;
        var custodyStart = Stopwatch.GetTimestamp();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(cutoff);
        return await UseAsync<T>(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await db.ExecuteAsync("""
                SET LOCAL lock_timeout = '2s';
                SET LOCAL statement_timeout = '2s';
                SET LOCAL idle_in_transaction_session_timeout = '3s';
                """, ct);
            // Source enablement, checkpoint, bindings and workspace membership use this same writer fence.
            await CheckSchedulingFormatAsync(db, true, ct);
            var observed = await ReadWorkSourceCheckpointAsync(db, decision.Key, decision.Actor, decision.Binding, ct);
            if (observed == null || observed != expected || observed.Version != decision.Version || !current()) return default!;

            var intent = decision.Evidence(GovernanceOutcome.Allowed, SchedulingStatus.Applied, default).Governance!;
            if (await db.ScalarAsync("""
                SELECT EXISTS(SELECT FROM observability.operational_events
                    WHERE workspace_id=$7 AND task_id IS NULL AND run_id IS NULL AND kind='source-authority'
                      AND governance->>'request'=$1 AND governance->>'actor'=$2
                      AND governance->>'artifactDigest'=$3 AND governance->>'policyDigest'=$4
                      AND governance->>'rule'=$5 AND governance->>'outcome'=$6)
                """, ct, Text(decision.Request.ToString("D")), Text(decision.Actor.ToString("D")),
                Text(intent.ArtifactDigest), Text(intent.PolicyDigest),
                Text(((int)GovernanceRule.SourceAuthority).ToString(CultureInfo.InvariantCulture)),
                Text(((int)GovernanceOutcome.Allowed).ToString(CultureInfo.InvariantCulture)), Uuid(decision.Key.Workspace)) is not true)
                return default!;

            var start = Stopwatch.GetTimestamp();
            var now = await DirectoryClockAsync(db, ct);
            var begun = await invoke(() =>
            {
                ct.ThrowIfCancellationRequested();
                var latest = now + Stopwatch.GetElapsedTime(start);
                return Stopwatch.GetElapsedTime(custodyStart) < cutoff &&
                    current() && !(observed.RetryAt > latest) &&
                    (observed.Cursor != null || decision.Since == null || observed.FreshUntil > latest);
            }, ct);
            await transaction.RollbackAsync(ct);
            return begun;
        }, budget.Token);
    }
}
