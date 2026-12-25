using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IBuildCandidateCheckStore
{
    public Task<BuildCandidateChecks?> ReadBuildCandidateChecksAsync(EngineeringIntentExecution binding, int ordinal,
        CancellationToken token) => ReadEngineeringAsync(async (db, ct) =>
        await ReadBuildCandidateChecksAsync(db, binding.Intent.Run, ordinal, ct), token);

    public Task<BuildCandidateChecks?> RecordBuildCandidateChecksAsync(EngineeringIntentExecution binding,
        BuildCandidateChecks checks, CancellationToken token)
    {
        if (!checks.Valid || binding.Intent is not { Mode: WorkflowMode.Build, Policy.BuildPolicy: { CandidateChecks: true } policy } intent)
            return Task.FromResult<BuildCandidateChecks?>(null);
        return UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            if (await CheckBuildRuntimeFenceAsync(db, requireLive: false, ct) != BuildReasonCode.None) return null;
            var now = await DirectoryClockAsync(db, ct);
            var saved = await ReadRunIntentAsync(db, intent.Workspace, intent.Principal, intent.Operation, intent.Policy, ct);
            if (saved != (intent with { AcceptedProjection = null }) || await IsRunSupersededAsync(db, intent.Run, ct)) return null;
            // Only the round whose accepted author output waits for its review can record a result, and only once.
            await db.ExecuteAsync("""
                INSERT INTO orchestration.engineering_candidate_checks
                    (run_id,ordinal,candidate_digest,author_dispatch,passed,report,report_digest,recorded_at)
                SELECT run_id,$2,$3,$4,$5,$6,$7,$8 FROM orchestration.engineering_runs
                WHERE run_id=$1 AND stage_ordinal=$2 AND state=$9 AND policy_digest=$10
                ON CONFLICT (run_id,ordinal) DO NOTHING
                """, ct, Uuid(intent.Run), Int(checks.Ordinal), Text(checks.CandidateDigest), Uuid(checks.AuthorDispatch),
                Bool(checks.Passed), Text(checks.Report), Text(checks.ReportDigest), Time(now),
                Small((short)BuildRunState.Reviewing), Text(policy.Digest()));
            var recorded = await ReadBuildCandidateChecksAsync(db, intent.Run, checks.Ordinal, ct);
            committing();
            await transaction.CommitAsync(ct);
            return recorded;
        }, token);
    }

    private static async Task<BuildCandidateChecks?> ReadBuildCandidateChecksAsync(Session db, Guid run, int ordinal,
        CancellationToken token)
    {
        using var command = db.Command("""
            SELECT candidate_digest,author_dispatch,passed,report,report_digest
            FROM orchestration.engineering_candidate_checks WHERE run_id=$1 AND ordinal=$2
            """, Uuid(run), Int(ordinal));
        await using var row = await command.ExecuteReaderAsync(token);
        if (!await row.ReadAsync(token)) return null;
        var checks = new BuildCandidateChecks(ordinal, row.GetString(0), row.GetGuid(1), row.GetBoolean(2), row.GetString(3));
        return checks.Valid && checks.ReportDigest == row.GetString(4) ? checks
            : throw new InvalidDataException("Stored Build candidate checks differ from their recorded digest.");
    }
}
