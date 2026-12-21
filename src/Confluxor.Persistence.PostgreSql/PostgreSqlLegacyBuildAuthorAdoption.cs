using System.Data;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence
{
    public Task<LegacyBuildAuthorAdoption?> ReadLegacyBuildAuthorAdoptionAsync(Guid successorRun, CancellationToken token) =>
        ReadEngineeringAsync(async (db, ct) =>
        {
            using var command = db.Command("""
                SELECT predecessor_run,author_job,author_dispatch,review_job,review_dispatch,source_digest,output_digest
                FROM orchestration.legacy_build_author_adoptions WHERE successor_run=$1
                """, Uuid(successorRun));
            await using var row = await command.ExecuteReaderAsync(ct);
            return await row.ReadAsync(ct)
                ? new LegacyBuildAuthorAdoption(successorRun, row.GetGuid(0), row.GetGuid(1), row.GetGuid(2),
                    row.GetGuid(3), row.GetGuid(4), row.GetString(5), row.GetString(6))
                : null;
        }, token);

    public Task<bool> AdoptLegacyBuildAuthorAsync(EngineeringIntentExecution successor, Guid checkpoint,
        LegacyBuildAuthorAdoption adoption, string predecessorSourceDigest,
        Func<bool> currentIdentity, CancellationToken token)
    {
        var intent = successor.Intent;
        if (intent is not { Imported: true, Mode: WorkflowMode.Build, Supersedes: { } predecessor,
                Policy: { SourceKind: "remote-git", BuildPolicy: { } policy } } ||
            predecessor != adoption.PredecessorRun || adoption.SuccessorRun != intent.Run ||
            adoption.AuthorJob == adoption.ReviewJob || adoption.AuthorDispatch == adoption.ReviewDispatch ||
            adoption.SourceDigest != successor.Source.Digest ||
            !ValidDigest(adoption.SourceDigest) || !ValidDigest(predecessorSourceDigest) ||
            !ValidDigest(adoption.OutputDigest) ||
            !currentIdentity()) return Task.FromResult(false);

        return UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct); // scheduler state precedes the run lock
            if (await CheckBuildRuntimeFenceAsync(db, requireLive: false, ct) != BuildReasonCode.None ||
                !currentIdentity() || await IsRunSupersededAsync(db, intent.Run, ct)) return false;
            if (await ReadLegacyBuildAuthorAdoptionAsync(db, intent.Run, ct) is { } existing)
                return existing == adoption && await db.ScalarAsync("""
                    SELECT EXISTS (SELECT FROM orchestration.engineering_source_baselines
                        WHERE run_id=$1 AND artifact_digest=$2)
                    """, ct, Uuid(predecessor), Text(predecessorSourceDigest)) is true;
            if (
                await ReadBuildStageClockAsync(db, intent, policy.Digest(), ct) is not
                    { State: BuildRunState.SourceSealed, Stage: BuildStage.Author, Revoked: false } clock ||
                clock.ObservedAt >= clock.AdmittedAt.AddSeconds(policy.RunSeconds))
                return false;

            // Both separately sealed source identities and the task head are checked
            // inside the same transaction. Semantic equality was checked by the
            // source-artifact verifier before this transaction.
            if (await db.ScalarAsync("""
                SELECT EXISTS (
                    SELECT FROM orchestration.engineering_run_supersessions s
                    JOIN orchestration.engineering_task_heads h ON h.task_key=s.task_key
                    JOIN orchestration.engineering_run_intents old ON old.run_id=s.predecessor_run
                    JOIN orchestration.engineering_run_intents next ON next.run_id=s.successor_run
                    JOIN orchestration.engineering_source_baselines os ON os.run_id=old.run_id
                    JOIN orchestration.engineering_source_baselines ns ON ns.run_id=next.run_id
                    LEFT JOIN orchestration.engineering_runs old_run ON old_run.run_id=old.run_id
                    WHERE s.predecessor_run=$1 AND s.successor_run=$2 AND h.run_id=$2
                      AND old.workspace_id=next.workspace_id AND old.principal_id=next.principal_id
                      AND old.project_id=next.project_id AND old.task_id=next.task_id
                      AND old.repository_id=next.repository_id AND old.mode=1 AND next.mode=1
                      AND old.prompt IS NULL AND next.prompt IS NULL
                      AND (old.task_content_revision IS NULL OR old.task_content_revision=next.task_content_revision)
                      AND (old_run.run_id IS NULL OR
                           (old_run.state IN (11,14) AND old_run.policy_digest IS NULL
                            AND (old_run.state=14 OR old_run.blocked_reason=1)))
                      AND os.workspace_id=ns.workspace_id AND os.repository_id=ns.repository_id
                      AND os.source_policy=ns.source_policy
                      AND os.artifact_digest=$3 AND ns.artifact_digest=$4
                )
                """, ct, Uuid(predecessor), Uuid(intent.Run), Text(predecessorSourceDigest),
                    Text(adoption.SourceDigest)) is not true ||
                await db.ScalarAsync("""
                    SELECT EXISTS (SELECT FROM orchestration.scheduled_jobs
                        WHERE work_reference >= $1 AND work_reference < $2 AND state IN (0,1,2,3))
                    """, ct, Text($"v02-stage:{intent.Run:N}:"), Text($"v02-stage:{intent.Run:N};")) is true)
                return false;

            var saved = await ReadRunIntentAsync(db, intent.Workspace, intent.Principal, intent.Operation, intent.Policy, ct);
            var successorRun = await ReadEngineeringRunAsync(db, intent.Run, ct);
            var oldRun = await ReadEngineeringRunAsync(db, predecessor, ct);
            var oldCheckpoint = await ReadCheckpointEventAsync(db, predecessor, false, ct);
            var author = await ReadEngineeringRunAsync(db, adoption.AuthorJob, ct);
            var review = await ReadEngineeringRunAsync(db, adoption.ReviewJob, ct);
            if (saved != (intent with { AcceptedProjection = null }) ||
                successorRun.Job is not { State: ScheduledState.Queued } ||
                successorRun.Current?.Id != checkpoint || successorRun.Current.Inputs.EngineeringIntent != successor ||
                oldRun.Job is not { } oldParent || oldCheckpoint is null ||
                author.Job?.DispatchId != adoption.AuthorDispatch || !author.HasExactReceipt ||
                !author.ConfirmsGeneratedStage(oldParent, oldCheckpoint, "author", adoption.AuthorDispatch) ||
                review.Job is not { State: ScheduledState.ReconciliationRequired, TerminalConfirmed: false,
                    DispatchId: { } reviewDispatch } || reviewDispatch != adoption.ReviewDispatch ||
                review.HasExactReceipt || review.HasConflictingReceipt ||
                !ReviewIdentityMatches(review, oldParent, oldCheckpoint, adoption.ReviewJob) ||
                await db.ScalarAsync("""
                    SELECT EXISTS (SELECT FROM accounting.resource_reservations r
                        JOIN accounting.capacity_accounts a USING(account_id)
                        WHERE r.job_id=$1 AND r.actual_amount IS NULL
                          AND (r.reservation_class=2 OR
                               (r.reservation_class IS NULL AND a.resource_kind NOT IN (9,10)))
                          AND (r.held_amount>0 OR r.settlement_basis=2 AND r.reserved_amount>0))
                    """, ct, Uuid(adoption.ReviewJob)) is not true || !currentIdentity())
                return false;

            if (await db.ScalarAsync("""
                SELECT state FROM orchestration.engineering_runs
                WHERE run_id=$1 AND policy_digest=$2 AND stage=$3 AND stage_ordinal=0 FOR UPDATE
                """, ct, Uuid(intent.Run), Text(policy.Digest()), Small((short)BuildStage.Author)) is not short state ||
                BuildRunMachine.Next(new((BuildRunState)state, BuildStage.Author, 0),
                    new(BuildRunEventKind.AdoptAuthor, BuildStage.Author), policy, clock.ObservedAt,
                    clock.AdmittedAt.AddSeconds(policy.RunSeconds)) is not { } next)
                return false;

            await RequireOneAsync(db, """
                INSERT INTO orchestration.legacy_build_author_adoptions
                    (successor_run,predecessor_run,author_job,author_dispatch,review_job,review_dispatch,source_digest,output_digest)
                VALUES ($1,$2,$3,$4,$5,$6,$7,$8)
                """, ct, Uuid(intent.Run), Uuid(predecessor), Uuid(adoption.AuthorJob), Uuid(adoption.AuthorDispatch),
                Uuid(adoption.ReviewJob), Uuid(adoption.ReviewDispatch), Text(adoption.SourceDigest), Text(adoption.OutputDigest));
            await RequireOneAsync(db, """
                UPDATE orchestration.engineering_runs SET state=$2,stage=$3,version=version+1,updated_at=GREATEST(updated_at,$4)
                WHERE run_id=$1 AND state=$5
                """, ct, Uuid(intent.Run), Small((short)next.State), Small((short)next.Stage),
                Time(clock.ObservedAt), Small(state));
            if (!currentIdentity()) return false;
            committing();
            await transaction.CommitAsync(ct);
            return true;
        }, token);

        static bool ValidDigest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
        static bool ReviewIdentityMatches(EngineeringRunEvidence evidence, ScheduledJob parent,
            ClarificationEvent checkpoint, Guid job) =>
            evidence.Job is { } review && evidence.Current is { Kind: ClarificationEventKind.Dispatched } current &&
            current.Inputs.Definition is { Mode: WorkflowMode.Analyze, Step: "review" } &&
            current.Inputs.Authority.Scope == checkpoint.Inputs.Authority.Scope &&
            current.Inputs.Authority.Requester == checkpoint.Inputs.Authority.Requester &&
            review.Work.Id == job && review.Work.TaskId == parent.Work.TaskId &&
            review.Work.ProjectId == parent.Work.ProjectId && review.Work.WorkVersion == parent.Work.WorkVersion &&
            SchedulingTransaction.TryGeneratedStage(review.Work.WorkReference, out var run, out var version, out var role) &&
            run == parent.Work.Id && version == checkpoint.Id && role == "review" &&
            review.Governed && review.DispatchId is not null;
    }

    private static async Task<LegacyBuildAuthorAdoption?> ReadLegacyBuildAuthorAdoptionAsync(Session db, Guid run,
        CancellationToken ct)
    {
        using var command = db.Command("""
            SELECT predecessor_run,author_job,author_dispatch,review_job,review_dispatch,source_digest,output_digest
            FROM orchestration.legacy_build_author_adoptions WHERE successor_run=$1
            """, Uuid(run));
        await using var row = await command.ExecuteReaderAsync(ct);
        return await row.ReadAsync(ct)
            ? new(run, row.GetGuid(0), row.GetGuid(1), row.GetGuid(2), row.GetGuid(3), row.GetGuid(4),
                row.GetString(5), row.GetString(6))
            : null;
    }
}
