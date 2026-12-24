using System.Collections.Immutable;
using NpgsqlTypes;
using Confluxor.Core.Observability;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IOperationalReviewStore
{
    public Task<bool> RecordReviewAsync(OperationalReviewEvidence evidence, CancellationToken token)
    {
        if (!evidence.Valid) throw new ArgumentException("Invalid engineering review observation.");
        return UseAsync(async (connection, committing, ct) =>
        {
            await using var tx = await connection.BeginTransactionAsync(ct);
            var db = new Session(connection, tx);
            await CheckSchedulingFormatAsync(db, true, ct);
            if (await CheckBuildRuntimeFenceAsync(db, requireLive: false, ct) != BuildReasonCode.None) return false;
            // Bind to the actual terminal review, its original task checkpoint and attributed settlement.
            if (await db.ScalarAsync("""
                SELECT EXISTS (SELECT FROM orchestration.scheduled_jobs j
                    JOIN orchestration.clarification_events c ON c.job_id=j.job_id AND c.event_kind=7
                    JOIN accounting.settlement_events s ON s.job_id=j.job_id AND s.terminal_confirmed
                    WHERE j.dispatch_id=$1 AND j.terminal_confirmed
                      AND split_part(j.work_reference,':',1)='v02-stage'
                      AND split_part(j.work_reference,':',2)=replace($2::text,'-','')
                      AND split_part(j.work_reference,':',4) COLLATE "C" ~ '^review(-revision(-[2-8])?)?$'
                      AND c.payload #>> '{Inputs,Authority,Scope,Workspace}'=$3::text
                      AND c.payload #>> '{Inputs,Authority,Scope,Task}'=$4::text
                      AND s.evidence_reference='execution:' || replace($1::text,'-',''))
                """, ct, Uuid(evidence.Dispatch), Uuid(evidence.Run), Uuid(evidence.Workspace), Uuid(evidence.Task)) is not true)
                return false;
            var fields = new[]{Uuid(evidence.Workspace),Uuid(evidence.Task),Uuid(evidence.Run),Uuid(evidence.Dispatch),
                Text(evidence.CandidateDigest),Text(evidence.Disposition),Small((short)evidence.Info),
                Small((short)evidence.Warnings),Small((short)evidence.Errors)};
            if (await db.ExecuteAsync("""
                INSERT INTO observability.review_observations(workspace_id,task_id,run_id,dispatch_id,candidate_digest,disposition,info,warnings,errors,recorded_at)
                VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,clock_timestamp()) ON CONFLICT(dispatch_id) DO NOTHING
                """, ct, fields) == 0 && await db.ScalarAsync("""
                SELECT workspace_id=$1 AND task_id=$2 AND run_id=$3 AND candidate_digest=$5 AND disposition=$6 AND info=$7 AND warnings=$8 AND errors=$9
                FROM observability.review_observations WHERE dispatch_id=$4
                """, ct, fields.Select(p => p.Clone()).ToArray()) is not true) return false;
            committing();
            await tx.CommitAsync(ct);
            return true;
        }, token);
    }

    public Task<ImmutableArray<OperationalReviewEvidence>> ReadReviewsAsync(Guid workspace, Guid[] runs, CancellationToken token)
    {
        if (runs.Length > 4096) throw new ArgumentException("Narrow the engineering review window.");
        return ReadAsync(async (db, ct) =>
        {
            using var query = db.Command("""
                SELECT task_id,run_id,dispatch_id,candidate_digest,disposition,info,warnings,errors FROM observability.review_observations
                WHERE workspace_id=$1 AND run_id=ANY($2) ORDER BY run_id,dispatch_id LIMIT 4097
                """, Uuid(workspace), Param(NpgsqlDbType.Array | NpgsqlDbType.Uuid, runs));
            var observations = ImmutableArray.CreateBuilder<OperationalReviewEvidence>();
            await using var r = await query.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                observations.Add(new(workspace, r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3), r.GetString(4), r.GetInt16(5), r.GetInt16(6), r.GetInt16(7)));
            if (observations.Count > 4096) throw new InvalidOperationException("Narrow the engineering review window.");
            return observations.ToImmutable();
        }, token);
    }
}
