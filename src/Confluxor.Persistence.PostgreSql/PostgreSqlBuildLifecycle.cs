using System.Text;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IBuildRunFaultStore
{
    public Task<bool> RecordBuildRunFaultAsync(EngineeringRunIntent intent, BuildReasonCode reason, CancellationToken token)
    {
        if (intent is not { Mode: WorkflowMode.Build, Policy.BuildPolicy: { } policy } ||
            reason is not (BuildReasonCode.ArtifactIntegrityError or BuildReasonCode.CoordinationDeadlineExceeded or
                BuildReasonCode.AwaitingOperator)) return Task.FromResult(false);
        return UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            var now = await DirectoryClockAsync(db, ct);
            var saved = await ReadRunIntentAsync(db, intent.Workspace, intent.Principal, intent.Operation, intent.Policy, ct);
            if (saved != (intent with { AcceptedProjection = null })) return false;
            if (await IsRunSupersededAsync(db, intent.Run, ct)) return true;

            var changed = await db.ExecuteAsync("""
                UPDATE orchestration.engineering_runs SET state=$2, blocked_reason=$3, resume_to=state,
                    version=version+1, updated_at=GREATEST(updated_at,$4)
                WHERE run_id=$1 AND policy_digest=$5 AND state >= $6 AND state <= $7
                """, ct, Uuid(intent.Run), Small((short)BuildRunState.Blocked), Small((short)reason), Time(now),
                Text(policy.Digest()), Small((short)BuildRunState.Admitted), Small((short)BuildRunState.Publishing));
            if (changed == 0)
                return await db.ScalarAsync("""
                    SELECT state >= $3 FROM orchestration.engineering_runs WHERE run_id=$1 AND policy_digest=$2
                    """, ct, Uuid(intent.Run), Text(policy.Digest()), Small((short)BuildRunState.Published)) is true;
            await AppendOperationalEventsAsync(db, [new OperationalEvent(0, 1, "job", intent.Workspace,
                intent.Task, intent.Run, null, null, null, null, null, null, null, now, default, null, null)
                {
                    Governance = new(GovernanceRule.EngineeringContinuation, GovernanceOutcome.Denied,
                        Guid.NewGuid(), intent.Principal, After: (int)reason) { Workspace = intent.Workspace }
                }], ct);
            committing();
            await transaction.CommitAsync(ct);
            return true;
        }, token);
    }

    // Intake and source capture already hold scheduler_state before reaching these
    // writes. Follow the same lock order when a transition also touches accounts.
    private static async Task RecordBuildAdmissionAsync(Session db, Guid run, BuildExecutionPolicy policy,
        DateTimeOffset now, CancellationToken token)
    {
        var digest = policy.Digest();
        var body = Encoding.UTF8.GetString(policy.CanonicalBytes());
        await db.ExecuteAsync("""
            INSERT INTO orchestration.execution_policies (digest, version, body, created_at)
            VALUES ($1,$2,$3,$4) ON CONFLICT (digest) DO NOTHING
            """, token, Text(digest), Small((short)policy.Version), Json(body), Time(now));
        if (await db.ScalarAsync("""
            SELECT version = $2 AND body = $3 FROM orchestration.execution_policies WHERE digest = $1
            """, token, Text(digest), Small((short)policy.Version), Json(body)) is not true)
            throw new InvalidDataException("Stored Build policy does not match its exact digest.");

        var initial = BuildRunMachine.Initial;
        await RequireOneAsync(db, """
            INSERT INTO orchestration.engineering_runs (run_id, state, stage, stage_ordinal, policy_digest, version, updated_at)
            VALUES ($1,$2,$3,$4,$5,1,$6)
            """, token, Uuid(run), Small((short)initial.State), Small((short)initial.Stage),
            Int(initial.Ordinal), Text(digest), Time(now));
    }

    private static async Task<bool> RecordBuildSourceSealAsync(Session db, Guid run, BuildExecutionPolicy policy,
        DateTimeOffset now, CancellationToken token)
    {
        var initial = BuildRunMachine.Initial;
        var next = BuildRunMachine.Next(initial, new(BuildRunEventKind.SourceCaptured, initial.Stage), policy,
            now, DateTimeOffset.MaxValue);
        return next is { } sealedSource && await db.ExecuteAsync("""
            UPDATE orchestration.engineering_runs
            SET state=$1, stage=$2, stage_ordinal=$3, version=version+1, updated_at=GREATEST(updated_at,$4)
            WHERE run_id=$5 AND state=$6 AND stage=$7 AND stage_ordinal=$8 AND policy_digest=$9 AND version=1
            """, token, Small((short)sealedSource.State), Small((short)sealedSource.Stage), Int(sealedSource.Ordinal), Time(now),
            Uuid(run), Small((short)initial.State), Small((short)initial.Stage), Int(initial.Ordinal), Text(policy.Digest())) == 1;
    }
}
