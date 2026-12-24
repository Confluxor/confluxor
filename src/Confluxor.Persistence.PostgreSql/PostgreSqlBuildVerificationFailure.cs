using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IBuildVerificationFailureStore
{
    public Task<BuildVerificationFailure?> ReadBuildVerificationFailureAsync(EngineeringIntentExecution binding, int ordinal,
        CancellationToken token) => ReadEngineeringAsync(async (db, ct) =>
        await ReadBuildVerificationFailureAsync(db, binding.Intent.Run, ordinal, ct), token);

    private static async Task<BuildVerificationFailure?> ReadBuildVerificationFailureAsync(Session db, Guid run, int ordinal,
        CancellationToken token)
    {
        if (await db.ScalarAsync("SELECT to_regclass('orchestration.engineering_verification_failures') IS NOT NULL", token) is not true)
            return null;
        using var command = db.Command("""
            SELECT candidate_digest,author_dispatch,review_dispatch,report,report_digest
            FROM orchestration.engineering_verification_failures WHERE run_id=$1 AND ordinal=$2
            """, Uuid(run), Int(ordinal));
        await using var row = await command.ExecuteReaderAsync(token);
        if (!await row.ReadAsync(token)) return null;
        var failure = new BuildVerificationFailure(ordinal, row.GetString(0), row.GetGuid(1), row.GetGuid(2), row.GetString(3));
        return failure.Valid && failure.ReportDigest == row.GetString(4) ? failure
            : throw new InvalidDataException("Stored Build verification failure differs from its recorded digest.");
    }

    /// <summary>In the transaction that returned the run to the queue: records the failure and opens the next round.</summary>
    private static async Task RecordFailedBuildVerificationAsync(Session db, SchedulingMutation.CompleteIntentBuild complete,
        BuildVerificationFailure failure, BuildExecutionPolicy policy, DateTimeOffset now, CancellationToken token)
    {
        var id = complete.Binding.Intent.Run;
        if (await db.ScalarAsync("""
            SELECT stage_ordinal FROM orchestration.engineering_runs
            WHERE run_id=$1 AND state=$2 AND stage=$3 AND policy_digest=$4 FOR UPDATE
            """, token, Uuid(id), Small((short)BuildRunState.Verifying), Small((short)BuildStage.Verify), Text(policy.Digest())) is not int ordinal ||
            ordinal != failure.Ordinal ||
            BuildRunMachine.Next(new(BuildRunState.Verifying, BuildStage.Verify, ordinal),
                new(BuildRunEventKind.VerificationRevisionRequested, BuildStage.Verify), policy, now, DateTimeOffset.MaxValue) is not { } next)
            throw new InvalidOperationException("Failed required checks cannot advance a different Build position.");
        await RequireOneAsync(db, """
            INSERT INTO orchestration.engineering_verification_failures
                (run_id,ordinal,candidate_digest,author_dispatch,review_dispatch,report,report_digest,recorded_at)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8)
            """, token, Uuid(id), Int(ordinal), Text(failure.CandidateDigest), Uuid(failure.AuthorDispatch),
            Uuid(failure.ReviewDispatch), Text(failure.Report), Text(failure.ReportDigest), Time(now));
        await RequireOneAsync(db, """
            UPDATE orchestration.engineering_runs SET state=$2,stage=$3,stage_ordinal=$4,
                version=version+1,updated_at=GREATEST(updated_at,$5) WHERE run_id=$1
            """, token, Uuid(id), Small((short)next.State), Small((short)next.Stage), Int(next.Ordinal), Time(now));
    }
}
