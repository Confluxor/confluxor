using System.Data;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IRemoteBuildVerification
{
    private static Task<int> QueueRemoteBuildVerificationAsync(Session db, Guid run, CancellationToken token) =>
        db.ExecuteAsync("""
            INSERT INTO orchestration.remote_build_verification (run_id, dispatch_id)
            SELECT j.job_id, j.dispatch_id
            FROM orchestration.scheduled_jobs j
            JOIN orchestration.engineering_run_intents i ON i.run_id=j.job_id
            WHERE j.job_id=$1 AND j.state=5 AND j.terminal_confirmed AND j.governed
                AND i.mode=1 AND i.source_kind='remote-git'
                AND EXISTS (SELECT FROM accounting.settlement_events s
                    WHERE s.job_id=j.job_id AND s.terminal_confirmed
                        AND s.evidence_reference='execution:' || replace(j.dispatch_id::text, '-', ''))
            ON CONFLICT (run_id) DO NOTHING
            """, token, Uuid(run));

    private static async Task<bool> HasDueRemoteVerificationAsync(Session db, CancellationToken token) =>
        await db.ScalarAsync("SELECT to_regclass('orchestration.remote_build_verification') IS NOT NULL", token) is true &&
        await db.ScalarAsync("""
            SELECT EXISTS (SELECT FROM orchestration.remote_build_verification
                WHERE verified IS NULL AND next_attempt_at <= statement_timestamp())
            """, token) is true;

    public Task<bool> RemoteBuildVerificationAvailableAsync(CancellationToken token) =>
        ReadEngineeringAsync(async (db, ct) => await db.ScalarAsync("""
            SELECT has_table_privilege(projection, 'SELECT')
                AND has_column_privilege(projection, 'run_id', 'INSERT')
                AND has_column_privilege(projection, 'dispatch_id', 'INSERT')
                AND has_column_privilege(projection, 'verified', 'UPDATE')
                AND has_column_privilege(projection, 'candidate_reference', 'UPDATE')
                AND has_column_privilege(projection, 'next_attempt_at', 'UPDATE')
                AND NOT has_table_privilege(projection, 'INSERT,UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER,MAINTAIN')
                AND NOT has_column_privilege(projection, 'dispatch_id', 'UPDATE')
                AND NOT has_column_privilege(projection, 'run_id', 'UPDATE')
            FROM (SELECT to_regclass('orchestration.remote_build_verification') AS projection) AS schema
            """, ct) is true, token);

    public Task<SchedulingStatus> ClaimRemoteBuildVerificationAsync(EngineeringIntentExecution binding, Guid checkpoint,
        Guid dispatch, CancellationToken token) => WriteRemoteVerificationAsync(binding, checkpoint, dispatch,
            SchedulingStatus.NotFound, async (db, ct) =>
            {
                var run = binding.Intent.Run;
                if (await db.ExecuteAsync("""
                    UPDATE orchestration.remote_build_verification
                    SET next_attempt_at=clock_timestamp() + interval '30 seconds'
                    WHERE run_id=$1 AND dispatch_id=$2 AND verified IS NULL AND next_attempt_at <= clock_timestamp()
                    """, ct, Uuid(run), Uuid(dispatch)) == 1) return SchedulingStatus.Applied;
                return await db.ScalarAsync("""
                    SELECT verified FROM orchestration.remote_build_verification WHERE run_id=$1 AND dispatch_id=$2
                    """, ct, Uuid(run), Uuid(dispatch)) switch
                {
                    true => SchedulingStatus.AlreadyApplied,
                    false => SchedulingStatus.Denied,
                    _ => SchedulingStatus.Deferred
                };
            }, token);

    public Task<bool> CompleteRemoteBuildVerificationAsync(EngineeringIntentExecution binding, Guid checkpoint,
        Guid dispatch, string? candidateReference, CancellationToken token) => WriteRemoteVerificationAsync(
            binding, checkpoint, dispatch, false, async (db, ct) =>
                await db.ExecuteAsync("""
                    UPDATE orchestration.remote_build_verification
                    SET verified=$3 IS NOT NULL, candidate_reference=$3
                    WHERE run_id=$1 AND dispatch_id=$2 AND verified IS NULL
                    """, ct, Uuid(binding.Intent.Run), Uuid(dispatch), Text(candidateReference)) == 1 ||
                await db.ScalarAsync("""
                    SELECT EXISTS (SELECT FROM orchestration.remote_build_verification
                      WHERE run_id=$1 AND dispatch_id=$2 AND verified=($3 IS NOT NULL)
                          AND candidate_reference IS NOT DISTINCT FROM $3)
                    """, ct, Uuid(binding.Intent.Run), Uuid(dispatch), Text(candidateReference)) is true, token);

    public Task<string?> ReadRemoteBuildVerificationAsync(Guid run, Guid dispatch, CancellationToken token) =>
        ReadEngineeringAsync((db, ct) => ReadRemoteDraftReferenceAsync(db, run, dispatch, ct), token);

    private static async Task<string?> ReadCurrentRemoteDraftEvidenceAsync(Session db, Guid run,
        CancellationToken token)
    {
        var evidence = await ReadEngineeringRunAsync(db, run, token);
        if (evidence.Job is not { State: ScheduledState.Completed, TerminalConfirmed: true, DispatchId: { } dispatch } ||
            evidence.HasConflictingReceipt ||
            evidence.Current is not { Kind: ClarificationEventKind.Dispatched, Inputs.EngineeringIntent: { } binding } ||
            binding.Intent is not { Mode: WorkflowMode.Build, Policy.SourceKind: "remote-git" } intent ||
            intent.Imported && evidence.Current.Inputs.StageGraph is null ||
            intent.Run != run || !await IntentBindingIsCurrentAsync(db, intent, binding.Source, token,
                committedDispatch: intent.Policy.BuildPolicy is not null)) return null;
        return evidence.Current.Inputs.StageGraph is not null ? evidence.AcceptedIntegratedCandidate
            : evidence.HasExactReceipt ? await ReadRemoteDraftReferenceAsync(db, run, dispatch, token) : null;
    }

    private static async Task<string?> ReadRemoteDraftReferenceAsync(Session db, Guid run, Guid dispatch, CancellationToken token) =>
        await db.ScalarAsync("""
            SELECT candidate_reference FROM orchestration.remote_build_verification
            WHERE run_id=$1 AND dispatch_id=$2 AND verified IS TRUE
            """, token, Uuid(run), Uuid(dispatch)) as string;

    private Task<T> WriteRemoteVerificationAsync<T>(EngineeringIntentExecution binding, Guid checkpoint,
        Guid dispatch, T denied, Func<Session, CancellationToken, Task<T>> action, CancellationToken token) =>
        binding.Intent.Policy.SourceKind != "remote-git" ? Task.FromResult(denied) :
            WriteBuildVerificationAsync(binding, checkpoint, dispatch, requireCurrent: true, denied, action, token);

    // Only the exact settled author of this binding can have outstanding checks.
    private Task<T> WriteBuildVerificationAsync<T>(EngineeringIntentExecution binding, Guid? checkpoint, Guid dispatch,
        bool requireCurrent, T denied, Func<Session, CancellationToken, Task<T>> action, CancellationToken token) =>
        UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            var intent = binding.Intent;
            if (intent.Mode != WorkflowMode.Build ||
                requireCurrent && !await IntentBindingIsCurrentAsync(db, intent, binding.Source, ct)) return denied;
            var evidence = await ReadEngineeringRunAsync(db, intent.Run, ct);
            if (evidence.Job is not { State: ScheduledState.Completed, TerminalConfirmed: true } current ||
                current.DispatchId != dispatch || evidence.Current is not { Kind: ClarificationEventKind.Dispatched } latest ||
                checkpoint is { } expected && latest.Id != expected || latest.Inputs.EngineeringIntent != binding ||
                !evidence.HasExactReceipt || evidence.HasConflictingReceipt) return denied;
            var result = await action(db, ct);
            committing();
            await transaction.CommitAsync(ct);
            return result;
        }, token);
}
