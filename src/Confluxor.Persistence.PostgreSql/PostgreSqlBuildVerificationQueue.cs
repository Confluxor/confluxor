using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

// Local Builds use the table of the remote ones. A row holds a run, its next attempt and its outcome, and every read of
// remote evidence selects remote runs. An outcome without another attempt ('infinity') marks cancelled checks.
public sealed partial class PostgreSqlOrchestrationPersistence : IBuildVerificationQueue
{
    public Task<bool> QueueLocalBuildVerificationAsync(EngineeringIntentExecution binding, Guid dispatch, TimeSpan? retryAfter,
        CancellationToken token) => !LocalSource(binding) ? Task.FromResult(false) :
        WriteBuildVerificationAsync(binding, null, dispatch, requireCurrent: retryAfter is not null, false, async (db, ct) =>
        {
            // The historical supported schemas have no table for this. Their Builds continue on request only.
            if (!await BuildVerificationSchemaAvailableAsync(db, ct)) return true;
            await db.ExecuteAsync("""
                INSERT INTO orchestration.remote_build_verification (run_id, dispatch_id) VALUES ($1, $2)
                ON CONFLICT (run_id) DO NOTHING
                """, ct, Uuid(binding.Intent.Run), Uuid(dispatch));
            return await db.ExecuteAsync("""
                UPDATE orchestration.remote_build_verification
                SET next_attempt_at=COALESCE(clock_timestamp() + $3 * interval '1 second', 'infinity')
                WHERE run_id=$1 AND dispatch_id=$2 AND verified IS NULL
                """, ct, Uuid(binding.Intent.Run), Uuid(dispatch), NullableInt((int?)retryAfter?.TotalSeconds)) == 1 ||
                await db.ScalarAsync("""
                    SELECT verified FROM orchestration.remote_build_verification WHERE run_id=$1 AND dispatch_id=$2
                    """, ct, Uuid(binding.Intent.Run), Uuid(dispatch)) is true;
        }, token);

    public Task CompleteLocalBuildVerificationAsync(EngineeringIntentExecution binding, Guid dispatch, string? candidateReference,
        CancellationToken token) => !LocalSource(binding) ? Task.CompletedTask :
        WriteBuildVerificationAsync(binding, null, dispatch, requireCurrent: false, false, async (db, ct) =>
            await BuildVerificationSchemaAvailableAsync(db, ct) && await db.ExecuteAsync("""
                UPDATE orchestration.remote_build_verification
                SET verified=$3 IS NOT NULL, candidate_reference=$3, next_attempt_at=clock_timestamp()
                WHERE run_id=$1 AND dispatch_id=$2 AND verified IS NULL
                """, ct, Uuid(binding.Intent.Run), Uuid(dispatch), Text(candidateReference)) == 1, token);

    public Task<SchedulingStatus> CancelBuildVerificationAsync(EngineeringIntentExecution binding, Guid dispatch,
        CancellationToken token) =>
        WriteBuildVerificationAsync(binding, null, dispatch, requireCurrent: true, SchedulingStatus.Conflict, async (db, ct) =>
        {
            if (!await BuildVerificationSchemaAvailableAsync(db, ct)) return SchedulingStatus.Conflict;
            var cancelled = await db.ExecuteAsync("""
                UPDATE orchestration.remote_build_verification SET verified=false, next_attempt_at='infinity'
                WHERE run_id=$1 AND dispatch_id=$2 AND verified IS NULL
                """, ct, Uuid(binding.Intent.Run), Uuid(dispatch)) == 1;
            if (!cancelled)
                return await db.ScalarAsync("""
                    SELECT verified IS FALSE AND next_attempt_at='infinity' FROM orchestration.remote_build_verification
                    WHERE run_id=$1 AND dispatch_id=$2
                    """, ct, Uuid(binding.Intent.Run), Uuid(dispatch)) is true ? SchedulingStatus.AlreadyApplied : SchedulingStatus.Conflict;
            var intent = binding.Intent;
            await AppendOperationalEventsAsync(db, [new OperationalEvent(0, 1, "job", intent.Workspace, intent.Task,
                intent.Run, intent.Run, null, dispatch, intent.Principal, null, (int)ScheduledState.Completed,
                (int)SchedulingReason.Cancelled, await DirectoryClockAsync(db, ct), default, null, null)
            {
                Governance = new(GovernanceRule.Cancellation, GovernanceOutcome.Changed, Guid.NewGuid(), intent.Principal,
                    Before: (int)ScheduledState.Completed, After: (int)ScheduledState.Cancelled)
            }], ct);
            return SchedulingStatus.Applied;
        }, token);

    private static bool LocalSource(EngineeringIntentExecution binding) =>
        binding.Intent.Policy.SourceKind is "local-directory" or "local-git";

    private static async Task<bool> BuildVerificationSchemaAvailableAsync(Session db, CancellationToken token) =>
        await db.ScalarAsync("SELECT to_regclass('orchestration.remote_build_verification') IS NOT NULL", token) is true;
}
