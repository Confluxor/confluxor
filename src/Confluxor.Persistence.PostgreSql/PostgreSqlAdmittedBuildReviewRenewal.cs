using System.Data;
using System.Text.Json;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IAdmittedBuildReviewRenewalStore
{
    public Task<bool> RenewAdmittedReviewAsync(EngineeringIntentExecution binding, EngineeringIntentExecution renewedBinding, Guid checkpoint,
        EngineeringStageGraph graph, string policyDigest, Guid operatorId, Guid operation,
        Func<bool> currentIdentity, CancellationToken token)
    {
        var intent = binding.Intent;
        if (intent is not { Imported: true, Policy.BuildPolicy: { } policy } || checkpoint == Guid.Empty ||
            operation == Guid.Empty || operatorId != intent.Principal ||
            policyDigest is not { Length: 64 } || !policyDigest.All(char.IsAsciiHexDigit) ||
            graph.QualifiedIntentGrant != binding.GrantRevision || !graph.Within(binding.MaximumAllowanceUsd) ||
            renewedBinding.Intent != binding.Intent || renewedBinding.Source != binding.Source ||
            renewedBinding.Route != binding.Route || renewedBinding.GrantRevision != binding.GrantRevision ||
            renewedBinding.MaximumAllowanceUsd != binding.MaximumAllowanceUsd ||
            renewedBinding.AuthorRecovery != binding.AuthorRecovery ||
            renewedBinding.StableRouteVersion != binding.StableRouteVersion)
            return Task.FromResult(false);

        return UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            // The scheduler writer lock precedes the run lock and fences concurrent child registration.
            await CheckSchedulingFormatAsync(db, true, ct);
            var fence = await CheckBuildRuntimeFenceAsync(db, requireLive: false, ct);
            var identityCurrent = currentIdentity();
            var superseded = await IsRunSupersededAsync(db, intent.Run, ct);
            var membership = await CurrentMembershipAsync(db, intent.Workspace, operatorId, ct);
            if (fence != BuildReasonCode.None || !identityCurrent || superseded || membership is not
                    { Status: MembershipStatus.Active })
                return false;

            var now = await DirectoryClockAsync(db, ct);
            var parent = await ReadAuthorityJobAsync(db, intent.Run, ct);
            var current = await ReadCheckpointEventAsync(db, intent.Run, false, ct);
            if (current is { Kind: ClarificationEventKind.AuthorityRenewed } prior &&
                prior.ReplacementRevision == operation.ToString("D") &&
                prior.Inputs.EngineeringIntent == renewedBinding &&
                prior.Inputs.StageGraph is { } priorGraph &&
                priorGraph.QualifiedGrantExpiresAt == graph.QualifiedGrantExpiresAt &&
                priorGraph.Grants.SequenceEqual(graph.Grants))
                return true;
            if (parent is not { State: ScheduledState.Queued, Governed: true } ||
                current is null || current.Id != checkpoint || current.Inputs.EngineeringIntent != binding ||
                current.Inputs.StageGraph is not { } old || old.QualifiedIntentGrant != graph.QualifiedIntentGrant ||
                !old.Grants.SequenceEqual(graph.Grants) || graph.QualifiedGrantExpiresAt <= old.QualifiedGrantExpiresAt ||
                graph.QualifiedGrantExpiresAt <= now) return false;
            if (await db.ScalarAsync("""
                    SELECT state FROM orchestration.engineering_runs
                    WHERE run_id=$1 AND policy_digest=$2 AND stage=$3 AND stage_ordinal=0 FOR UPDATE
                    """, ct, Uuid(intent.Run), Text(policy.Digest()), Small((short)BuildStage.Review)) is not short state ||
                state != (short)BuildRunState.Reviewing && state != (short)BuildRunState.Blocked)
                return false;
            if (state == (short)BuildRunState.Blocked && await db.ScalarAsync("""
                    SELECT resume_to=$2 AND blocked_reason IN ($3,$4)
                    FROM orchestration.engineering_runs WHERE run_id=$1
                    """, ct, Uuid(intent.Run), Small((short)BuildRunState.Reviewing),
                    Small((short)BuildReasonCode.ExecutionDeadlineExceeded),
                    Small((short)BuildReasonCode.RunDeadlineExceeded)) is not true)
                return false;
            // Only a stage attempt that the sender attested as never sent may precede a renewal. It made no
            // provider effect and holds nothing, and an approved recovery retries it under the renewed checkpoint.
            // Stricter than EngineeringRunEvidence.SenderConfirmedNotSent: every terminal settlement of the
            // attempt must be its exact non-send disposition, so any receipt or other outcome keeps it blocking.
            if (await db.ScalarAsync("""
                    SELECT EXISTS (SELECT FROM orchestration.scheduled_jobs j
                        WHERE j.work_reference >= $1 AND j.work_reference < $2 AND NOT (
                            j.state=$3 AND j.terminal_confirmed AND j.dispatch_id IS NOT NULL AND
                            EXISTS (SELECT FROM accounting.settlement_events s WHERE s.job_id=j.job_id AND s.terminal_confirmed
                                AND s.evidence_reference='build-not-sent:' || replace(j.dispatch_id::text,'-','')) AND
                            NOT EXISTS (SELECT FROM accounting.settlement_events s WHERE s.job_id=j.job_id AND s.terminal_confirmed
                                AND s.evidence_reference<>'build-not-sent:' || replace(j.dispatch_id::text,'-',''))))
                    """, ct, Text($"v02-stage:{intent.Run:N}:"), Text($"v02-stage:{intent.Run:N};"),
                    Small((short)ScheduledState.Completed)) is true)
                return false;
            if (await db.ScalarAsync("""
                    SELECT EXISTS (SELECT FROM orchestration.legacy_build_author_adoptions
                        WHERE successor_run=$1 AND source_digest=$2)
                    """, ct, Uuid(intent.Run), Text(binding.Source.Digest)) is not true)
                return false;
            if (!await IntentBindingIsCurrentAsync(db, intent, binding.Source, ct, committedDispatch: true))
                return false;
            if (await db.ScalarAsync("""
                    SELECT EXISTS (SELECT FROM orchestration.engineering_revocations e
                        WHERE e.revoked_at <= $4 AND ((e.scope_kind=1 AND e.scope_id='installation') OR
                            (e.scope_kind=4 AND e.scope_id=$1) OR (e.scope_kind=5 AND e.scope_id=$2) OR
                            (e.scope_kind=6 AND e.scope_id=$3)))
                    """, ct, Text(intent.Project.ToString("D")), Text(intent.Principal.ToString("D")),
                    Text(intent.Run.ToString("D")), Time(now)) is true)
                return false;

            var nextVersion = parent.Version + 1;
            var renewed = new ClarificationEvent(Guid.NewGuid(), intent.Run, nextVersion,
                ClarificationEventKind.AuthorityRenewed, now, operatorId,
                current.Inputs with { StageGraph = graph, EngineeringIntent = renewedBinding,
                    EngineeringPolicyDigest = policyDigest }, [],
                operation.ToString("D"));
            await RequireOneAsync(db, """
                UPDATE orchestration.scheduled_jobs SET version=$2 WHERE job_id=$1 AND version=$3 AND state=$4
                """, ct, Uuid(intent.Run), Big(nextVersion), Big(parent.Version), Small((short)ScheduledState.Queued));
            await RequireOneAsync(db, """
                INSERT INTO orchestration.clarification_events (event_id,job_id,job_version,event_kind,payload)
                VALUES ($1,$2,$3,$4,$5)
                """, ct, Uuid(renewed.Id), Uuid(intent.Run), Big(nextVersion),
                Small((short)renewed.Kind), Json(JsonSerializer.Serialize(renewed, SchedulingTypes.ClarificationEvent)));
            await RequireOneAsync(db, """
                UPDATE orchestration.engineering_runs SET state=$2,blocked_reason=NULL,resume_to=NULL,
                    version=version+1,updated_at=GREATEST(updated_at,$3)
                WHERE run_id=$1 AND stage=$4
                """, ct, Uuid(intent.Run), Small((short)BuildRunState.Reviewing), Time(now), Small((short)BuildStage.Review));
            await AdvanceSchedulingVersionAsync(db, now, ct);
            await AppendOperationalEventsAsync(db, [new OperationalEvent(0, 1, "job", intent.Workspace,
                intent.Task, intent.Run, renewed.Id, null, null, null, null, null, null, now, default, null, null)
                {
                    Governance = new(GovernanceRule.EngineeringContinuation, GovernanceOutcome.Changed,
                        operation, operatorId, PolicyDigest: policyDigest, After: (int)renewed.Kind)
                        { Workspace = intent.Workspace }
                }], ct);
            if (!currentIdentity()) return false;
            committing();
            await transaction.CommitAsync(ct);
            return true;
        }, token);
    }
}
