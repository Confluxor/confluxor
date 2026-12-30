using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IBuildRunFaultStore, IBuildStageOutputStore,
    IBuildRunRevocationStore, IBuildCommitStore, ILegacyBuildAuthorAdoptionStore
{
    public Task<bool> RecordBuildCommitAsync(EngineeringIntentExecution binding, Guid checkpoint,
        DraftReviewManifest manifest, CancellationToken token)
    {
        var intent = binding.Intent;
        if (intent is not { Mode: WorkflowMode.Build, Policy: { BuildPolicy: { } policy, SourceKind: "remote-git" } } ||
            manifest.Run != intent.Run || manifest.Task != intent.Task || manifest.Workspace != intent.Workspace ||
            manifest.Reviewer != intent.Principal || manifest.TaskRevision != intent.TaskRevision ||
            !GitObjectId(manifest.Git.BaseCommit) || !GitObjectId(manifest.Git.CandidateCommit) ||
            !GitObjectId(manifest.Git.CandidateTree) || manifest.Git.BaseCommit == manifest.Git.CandidateCommit ||
            manifest.Git.BaseCommit.Length != manifest.Git.CandidateCommit.Length ||
            manifest.Git.CandidateCommit.Length != manifest.Git.CandidateTree!.Length)
            return Task.FromResult(false);

        var seal = manifest.Seal().ToLowerInvariant();
        return UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            if (await CheckBuildRuntimeFenceAsync(db, requireLive: true, ct) != BuildReasonCode.None) return false;
            var state = await ReadEngineeringRunAsync(db, intent.Run, ct);
            if (state.Current is not { Kind: ClarificationEventKind.Dispatched } current || current.Id != checkpoint ||
                current.Inputs.EngineeringIntent != binding || current.Inputs.EngineeringPolicyDigest != manifest.PolicyDigest ||
                state.AcceptedIntegratedCandidate != manifest.AcceptedEvidence ||
                await IsRunSupersededAsync(db, intent.Run, ct) ||
                !await IntentBindingIsCurrentAsync(db, intent, binding.Source, ct, committedDispatch: true) ||
                await ReadBuildStageClockAsync(db, intent, policy.Digest(), ct) is not { Revoked: false } clock)
                return false;

            if (clock.State is BuildRunState.AwaitingApproval or BuildRunState.Publishing or BuildRunState.Published)
                return await db.ScalarAsync("""
                    SELECT EXISTS (SELECT FROM orchestration.engineering_stage_outputs
                        WHERE run_id=$1 AND stage=$2 AND job_id=$1 AND output_digest=$3 AND artifact_ref=$4)
                    """, ct, Uuid(intent.Run), Small((short)BuildStage.CreateCommit), Text(seal), Text(manifest.AcceptedEvidence)) is true;

            var runDeadline = clock.AdmittedAt.AddSeconds(policy.RunSeconds);
            if (clock is not { State: BuildRunState.CandidateReady, Stage: BuildStage.CreateCommit } ||
                clock.ObservedAt >= runDeadline ||
                await db.ScalarAsync("""
                    SELECT stage_ordinal FROM orchestration.engineering_runs WHERE run_id=$1 FOR UPDATE
                    """, ct, Uuid(intent.Run)) is not int ordinal ||
                BuildRunMachine.Next(new(clock.State, clock.Stage, ordinal), new(BuildRunEventKind.CommitMaterialized, clock.Stage),
                    policy, clock.ObservedAt, runDeadline) is not { } next)
                return false;

            await RequireOneAsync(db, """
                INSERT INTO orchestration.engineering_stage_outputs
                    (run_id,stage,ordinal,attempt,job_id,input_digest,output_digest,artifact_ref)
                VALUES ($1,$2,$3,1,$1,$4,$5,$6)
                """, ct, Uuid(intent.Run), Small((short)clock.Stage), Int(ordinal), Text(policy.Digest()),
                Text(seal), Text(manifest.AcceptedEvidence));
            await RequireOneAsync(db, """
                UPDATE orchestration.engineering_runs SET state=$2,stage=$3,version=version+1,updated_at=GREATEST(updated_at,$4)
                WHERE run_id=$1
                """, ct, Uuid(intent.Run), Small((short)next.State), Small((short)next.Stage), Time(clock.ObservedAt));
            committing();
            await transaction.CommitAsync(ct);
            return true;
        }, token);

        static bool GitObjectId(string? value) => value is { Length: 40 or 64 } && value.All(char.IsAsciiHexDigitLower);
    }

    public async Task<SchedulingResult> RevokeBuildRunAsync(Guid workspace, Guid task, Guid run, Guid actor, Guid operation,
        Func<bool> currentIdentity, CancellationToken token)
    {
        if (workspace == Guid.Empty || task == Guid.Empty || run == Guid.Empty || actor == Guid.Empty || operation == Guid.Empty)
            return new(SchedulingStatus.NotFound);

        bool replay = false;
        SchedulingResult denial = new(SchedulingStatus.NotFound);
        try
        {
            return await TransactAsync(tx =>
            {
                tx.FenceRevokedBuildRun(run);
                return new SchedulingResult(replay ? SchedulingStatus.AlreadyApplied : SchedulingStatus.Applied);
            }, new MutationDependencies(run, WakeWaiters: true, StageParent: run), token,
                acknowledged: Audit, beforeCommit: _ =>
                {
                    if (!currentIdentity()) throw new BuildRevocationIdentityWithdrawn();
                }, mayApply: AuthorizeAsync, deny: () => denial);
        }
        catch (BuildRevocationIdentityWithdrawn)
        {
            return new(SchedulingStatus.NotFound);
        }

        OperationalEvent Audit(SchedulingResult result, DateTimeOffset now)
        {
            bool allowed = result.Status is SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied;
            var entry = allowed
                ? new OperationalEvent(0, 1, "job", workspace, task, run, null, null,
                    null, null, null, null, null, now, default, null, null)
                : SecurityEvent(SecurityDecision.AuthorizationDenied, null, null, null, null, SchedulingReason.PolicyDenied, now);
            return entry with
            {
                Governance = new(GovernanceRule.EngineeringContinuation,
                    allowed ? replay ? GovernanceOutcome.Replayed : GovernanceOutcome.Changed : GovernanceOutcome.Denied,
                    operation, actor, After: allowed ? (int)BuildReasonCode.AuthorityRevoked : null)
                    { Workspace = allowed ? workspace : null }
            };
        }

        async Task<bool> AuthorizeAsync(Session db, CancellationToken ct)
        {
            denial = new(SchedulingStatus.NotFound);
            replay = false;
            if (!currentIdentity() || !await BuildLifecycleSchemaAvailableAsync(db, ct) ||
                await CurrentMembershipAsync(db, workspace, actor, ct) is not
                    { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator } ||
                await db.ScalarAsync("""
                    SELECT EXISTS(SELECT FROM orchestration.engineering_runs r
                    JOIN orchestration.engineering_run_intents i USING(run_id)
                    WHERE r.run_id=$1 AND i.workspace_id=$2 AND i.task_id=$3 AND r.policy_digest IS NOT NULL
                      AND (r.state BETWEEN 1 AND 9 OR r.state=11))
                    """, ct, Uuid(run), Uuid(workspace), Uuid(task)) is not true) return false;

            var now = await DirectoryClockAsync(db, ct);
            var inserted = await db.ExecuteAsync("""
                INSERT INTO orchestration.engineering_revocations (revocation_id,scope_kind,scope_id,reason,revoked_at,revoked_by)
                VALUES ($1,6,$2,$3,$4,$5) ON CONFLICT (revocation_id) DO NOTHING
                """, ct, Uuid(operation), Text(run.ToString("D")), Small((short)BuildReasonCode.AuthorityRevoked), Time(now), Uuid(actor));
            replay = inserted == 0;
            if (replay && await db.ScalarAsync("""
                SELECT EXISTS(SELECT FROM orchestration.engineering_revocations
                    WHERE revocation_id=$1 AND scope_kind=6 AND scope_id=$2 AND revoked_by=$3 AND reason=$4)
                """, ct, Uuid(operation), Text(run.ToString("D")), Uuid(actor), Small((short)BuildReasonCode.AuthorityRevoked)) is not true)
            {
                denial = new(SchedulingStatus.Conflict);
                return false;
            }
            if (!replay)
                await db.ExecuteAsync("""
                    UPDATE orchestration.engineering_runs SET state=11, blocked_reason=$2,
                        resume_to=CASE WHEN state=11 THEN resume_to ELSE state END,
                        version=version+1, updated_at=GREATEST(updated_at,$3)
                    WHERE run_id=$1 AND (state BETWEEN 1 AND 9 OR state=11 AND blocked_reason<>$2)
                    """, ct, Uuid(run), Small((short)BuildReasonCode.AuthorityRevoked), Time(now));
            return true;
        }
    }

    private sealed class BuildRevocationIdentityWithdrawn : Exception;

    private static async Task RecordBuildVerificationAsync(Session db, SchedulingMutation.CompleteIntentBuild complete,
        BuildExecutionPolicy policy, DateTimeOffset now, CancellationToken token)
    {
        var id = complete.Binding.Intent.Run;
        var policyDigest = policy.Digest();
        if (await db.ScalarAsync("""
            SELECT stage_ordinal FROM orchestration.engineering_runs
            WHERE run_id=$1 AND state=$2 AND stage=$3 AND policy_digest=$4 FOR UPDATE
            """, token, Uuid(id), Small((short)BuildRunState.Verifying), Small((short)BuildStage.Verify), Text(policyDigest)) is not int ordinal ||
            BuildRunMachine.Next(new(BuildRunState.Verifying, BuildStage.Verify, ordinal),
                new(complete.Passed ? BuildRunEventKind.StageSucceeded : BuildRunEventKind.VerificationFailed, BuildStage.Verify),
                policy, now, DateTimeOffset.MaxValue) is not { } next)
            throw new InvalidOperationException("A completed local verification cannot advance a different Build position.");

        await RequireOneAsync(db, """
            UPDATE orchestration.engineering_runs SET state=$2,stage=$3,version=version+1,updated_at=GREATEST(updated_at,$4)
            WHERE run_id=$1
            """, token, Uuid(id), Small((short)next.State), Small((short)next.Stage), Time(now));
        if (next.Reason != BuildReasonCode.None)
            await RequireOneAsync(db, "UPDATE orchestration.scheduled_jobs SET reason_code=$2 WHERE job_id=$1",
                token, Uuid(id), Small((short)next.Reason));
    }

    // The caller holds scheduler_state throughout this check and the subsequent lease reservation.
    private static async Task<SchedulingResult?> CheckBuildBudgetAsync(Session db, ScheduledJob job, CancellationToken token)
    {
        if (job.State is not (ScheduledState.Queued or ScheduledState.Deferred) ||
            !SchedulingTransaction.TryGeneratedStage(job.Work.WorkReference, out var run, out _, out _) ||
            (await ReadCheckpointEventAsync(db, run, false, token))?.Inputs.EngineeringIntent?.Intent is not
                { Policy.BuildPolicy: { } policy } intent)
            return null;

        var output = new ResourceKey(ResourceKind.OutputTokens);
        var outputDemand = job.Work.Resources.FirstOrDefault(row => row.Resource == output)?.Amount ?? 0;
        if (outputDemand > policy.MaximumOutputTokensPerAttempt ||
            outputDemand > 0 && outputDemand + await CommittedRunAmountAsync(output, token) > policy.MaximumOutputTokensPerRun)
            return Refuse(output, CapacityScope.Task);

        if (job.Work.Funding != Confluxor.Core.ExecutionFunding.MeteredMonetary) return null;
        var money = new ResourceKey(ResourceKind.MonetarySpend, "USD");
        if (job.Work.Resources.FirstOrDefault(row => row.Resource == money) is not { } estimate ||
            job.Work.Resources.Any(row => row.Resource.Kind == ResourceKind.MonetarySpend && row.Resource != money))
            return new(SchedulingStatus.Denied, SchedulingReason.MissingEstimate, job) { RefusedResource = money };
        if (estimate.Amount + await CommittedRunAmountAsync(money, token) > policy.MaximumRunUsd)
            return Refuse(money, CapacityScope.Task);

        // Carry outstanding workspace exposure across midnight. An earlier day's settled
        // consumption stays in its original window. Group shared funding accounts once.
        var daily = (decimal)(await db.ScalarAsync("""
            WITH utc AS (SELECT date_trunc('day', clock_timestamp(), 'UTC') AS start_at)
            SELECT COALESCE(SUM(committed),0) FROM (
                SELECT MAX(COALESCE(r.actual_amount,0) + r.held_amount) AS committed
                FROM accounting.resource_reservations r
                JOIN accounting.capacity_accounts a USING(account_id)
                JOIN orchestration.scheduled_jobs j USING(job_id)
                CROSS JOIN utc
                WHERE a.scope=2 AND a.scope_id=$1 AND a.resource_kind=$2 AND a.currency='USD'
                  AND (r.held_amount>0 OR COALESCE(j.dispatched_at,
                      (SELECT MAX((e.payload->>'RecordedAt')::timestamptz) FROM orchestration.clarification_events e
                       WHERE e.job_id=j.job_id AND e.event_kind=7), j.enqueued_at)>=utc.start_at)
                GROUP BY r.job_id,r.lease_epoch
            ) exposure
            """, token, Text(CapacityDefinition.WorkspaceFundingScope(intent.Workspace)), Small((short)money.Kind)) ?? 0m);
        return estimate.Amount + daily > policy.MaximumDailyUsd ? Refuse(money, CapacityScope.Daily) : null;

        async Task<decimal> CommittedRunAmountAsync(ResourceKey resource, CancellationToken cancel) =>
            (decimal)(await db.ScalarAsync("""
                SELECT COALESCE(SUM(committed),0) FROM (
                    SELECT MAX(COALESCE(r.actual_amount,0) + r.held_amount +
                        CASE WHEN r.settlement_basis=2 THEN r.reserved_amount ELSE 0 END) AS committed
                    FROM accounting.resource_reservations r
                    JOIN accounting.capacity_accounts a USING(account_id)
                    JOIN orchestration.scheduled_jobs j USING(job_id)
                    WHERE j.work_reference >= $1 AND j.work_reference < $2
                      AND a.resource_kind=$3 AND a.currency IS NOT DISTINCT FROM $4
                    GROUP BY r.job_id,r.lease_epoch
                ) exposure
                """, cancel, Text(StageBoundary(run, ':')), Text(StageBoundary(run, ';')), Small((short)resource.Kind),
                Text(resource.Currency)) ?? 0m);

        SchedulingResult Refuse(ResourceKey resource, CapacityScope scope) =>
            new(SchedulingStatus.Deferred, SchedulingReason.CapacityExhausted, job)
                { RefusedResource = resource, RefusalScope = scope };
    }

    public Task<BuildStageClock?> ReadBuildStageClockAsync(EngineeringRunIntent intent, CancellationToken token) =>
        intent.Policy.BuildPolicy is { } policy
        ? ReadEngineeringAsync((db, ct) => ReadBuildStageClockAsync(db, intent, policy.Digest(), ct), token)
        : Task.FromResult<BuildStageClock?>(null);

    private static async Task<BuildStageClock?> ReadBuildStageClockAsync(Session db, EngineeringRunIntent intent,
        string digest, CancellationToken token)
    {
        using var command = db.Command("""
            SELECT r.state,r.stage,COALESCE((SELECT (c.payload->>'RecordedAt')::timestamptz
                FROM orchestration.clarification_events c WHERE c.job_id=r.run_id AND c.event_kind=8
                ORDER BY c.job_version DESC LIMIT 1),i.created_at),r.updated_at,clock_timestamp(),
                EXISTS (SELECT FROM orchestration.engineering_revocations e WHERE e.revoked_at<=clock_timestamp() AND (
                    (e.scope_kind=1 AND e.scope_id='installation') OR
                    (e.scope_kind=4 AND e.scope_id=i.project_id::text) OR
                    (e.scope_kind=5 AND e.scope_id=i.principal_id::text) OR
                    (e.scope_kind=6 AND e.scope_id=i.run_id::text))),r.stage_ordinal
            FROM orchestration.engineering_runs r JOIN orchestration.engineering_run_intents i USING (run_id)
            WHERE r.run_id=$1 AND r.policy_digest=$2 AND i.workspace_id=$3 AND i.principal_id=$4 AND i.operation_id=$5
            """, Uuid(intent.Run), Text(digest), Uuid(intent.Workspace), Uuid(intent.Principal), Uuid(intent.Operation));
        await using var row = await command.ExecuteReaderAsync(token);
        return await row.ReadAsync(token) ? new((BuildRunState)row.GetInt16(0), (BuildStage)row.GetInt16(1),
            row.GetFieldValue<DateTimeOffset>(2), row.GetFieldValue<DateTimeOffset>(3), row.GetFieldValue<DateTimeOffset>(4),
            row.GetBoolean(5)) { Ordinal = row.GetInt32(6) } : null;
    }

    public Task<BuildStageOutput?> ReadBuildStageOutputAsync(EngineeringIntentExecution binding, BuildStage stage,
        int ordinal, CancellationToken token) => binding.Intent.Policy.BuildPolicy is { } policy
        ? ReadEngineeringAsync((db, ct) => ReadBuildStageOutputAsync(db, binding.Intent, policy.Digest(), stage, ordinal, ct), token)
        : Task.FromResult<BuildStageOutput?>(null);

    private static async Task<BuildStageOutput?> ReadBuildStageOutputAsync(Session db, EngineeringRunIntent intent, string policyDigest,
        BuildStage stage, int ordinal, CancellationToken token)
    {
        using var command = db.Command("""
            SELECT o.attempt,o.input_digest,o.job_id,o.artifact_ref,o.output_digest,c.payload::text
            FROM orchestration.engineering_stage_outputs o JOIN orchestration.engineering_runs r ON r.run_id=o.run_id
            JOIN orchestration.engineering_run_intents i ON i.run_id=r.run_id
            JOIN orchestration.clarification_events c ON c.job_id=o.job_id AND c.event_kind=5
            WHERE o.run_id=$1 AND r.policy_digest=$2 AND o.stage=$3 AND o.ordinal=$4
                AND i.workspace_id=$5 AND i.principal_id=$6 AND i.operation_id=$7
            """, Uuid(intent.Run), Text(policyDigest), Small((short)stage), Int(ordinal), Uuid(intent.Workspace),
                Uuid(intent.Principal), Uuid(intent.Operation));
        await using var rows = await command.ExecuteReaderAsync(token);
        if (!await rows.ReadAsync(token)) return null;
        if (!Guid.TryParseExact(rows.GetString(3), "N", out var dispatch) || dispatch == Guid.Empty)
            throw new InvalidDataException("Invalid Build stage artifact identity.");
        var job = rows.GetGuid(2);
        if (JsonSerializer.Deserialize(rows.GetString(5), SchedulingTypes.ClarificationEvent) is not
            { JobId: var registeredJob, Inputs.BuildAttempt: { } attempt } || registeredJob != job ||
            attempt.Run != intent.Run || attempt.Stage != stage || attempt.Ordinal != ordinal ||
            attempt.Number != rows.GetInt32(0) || attempt.InputDigest.ToLowerInvariant() != rows.GetString(1))
            throw new InvalidDataException("Stored Build artifact differs from the registered attempt.");
        return new(attempt, job, dispatch, rows.GetString(4));
    }

    public Task<bool> AcceptBuildStageOutputAsync(EngineeringIntentExecution binding, Guid checkpoint,
        BuildStageOutput output, BuildRunEventKind completion, Func<bool> currentIdentity, CancellationToken token)
    {
        var intent = binding.Intent;
        var attempt = output.Attempt;
        var review = attempt.Stage is BuildStage.Review or BuildStage.ReviewRevision;
        if (intent.Policy.BuildPolicy is not { } policy || attempt.Run != intent.Run ||
            output.Digest is not { Length: 64 } || !output.Digest.All(char.IsAsciiHexDigitLower) ||
            !(review ? completion is BuildRunEventKind.ReviewAccepted or BuildRunEventKind.RevisionRequested or BuildRunEventKind.ReviewRejected
                : attempt.Stage is BuildStage.Author or BuildStage.AuthorRevision && completion == BuildRunEventKind.StageSucceeded))
            return Task.FromResult(false);

        return UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            var now = await DirectoryClockAsync(db, ct);
            var digest = policy.Digest();
            if (await CheckBuildRuntimeFenceAsync(db, requireLive: false, ct) != BuildReasonCode.None) return false;
            var saved = await ReadRunIntentAsync(db, intent.Workspace, intent.Principal, intent.Operation, intent.Policy, ct);
            if (!currentIdentity() || saved != (intent with { AcceptedProjection = null }) ||
                await IsRunSupersededAsync(db, intent.Run, ct) ||
                await ReadBuildStageClockAsync(db, intent, digest, ct) is not { Revoked: false }) return false;
            var outcome = BuildAttemptOutcome.ReceivedValid;
            if (review)
            {
                var decision = await ReadReviewDecisionAsync(db, intent, output.Dispatch, ct);
                var recordedCompletion = decision?.Disposition switch
                {
                    "accept" => BuildRunEventKind.ReviewAccepted,
                    "revise" => BuildRunEventKind.RevisionRequested,
                    "reject" or "invalid" => BuildRunEventKind.ReviewRejected,
                    _ => (BuildRunEventKind?)null
                };
                if (recordedCompletion != completion) return false;
                if (decision?.Disposition == "invalid") outcome = BuildAttemptOutcome.ReceivedInvalid;
            }
            // The scheduler-state lock precedes the per-run lock in all writers.
            if (await ReadBuildStageOutputAsync(db, intent, digest, attempt.Stage, attempt.Ordinal, ct) is { } existing)
                return existing == output;
            if (await db.ScalarAsync("""
                SELECT state FROM orchestration.engineering_runs
                WHERE run_id=$1 AND policy_digest=$2 AND stage=$3 AND stage_ordinal=$4 FOR UPDATE
                """, ct, Uuid(intent.Run), Text(digest), Small((short)attempt.Stage), Int(attempt.Ordinal)) is not short state)
                return false;
            var next = BuildRunMachine.Next(new((BuildRunState)state, attempt.Stage, attempt.Ordinal),
                new(completion, attempt.Stage), policy, now, DateTimeOffset.MaxValue);
            if (next is not { } position) return false;
            var parentJob = await ReadAuthorityJobAsync(db, intent.Run, ct);
            var parent = await ReadCheckpointEventAsync(db, intent.Run, false, ct);
            var child = await ReadEngineeringRunAsync(db, output.Job, ct);
            if (parentJob is not { State: ScheduledState.Queued } || parent is null || parent.Id != checkpoint ||
                parent.Inputs.EngineeringIntent != binding || child.Current?.Inputs.BuildAttempt != attempt ||
                child.Job is not { Work: var work } ||
                !SchedulingTransaction.TryGeneratedStage(work.WorkReference, out _, out _, out var role) ||
                !child.HasExactReceipt || !child.ConfirmsGeneratedStage(parentJob, parent, role, output.Dispatch) ||
                !currentIdentity()) return false;

            if (position.State == BuildRunState.Failed &&
                !await RejectParentForTerminalReviewAsync(db, new(parentJob, checkpoint, binding, output.Job,
                    output.Dispatch, attempt.Stage, position.Reason, currentIdentity), now, ct)) return false;

            await RequireOneAsync(db, """
                INSERT INTO orchestration.engineering_stage_outputs
                    (run_id,stage,ordinal,attempt,job_id,input_digest,output_digest,artifact_ref)
                VALUES ($1,$2,$3,$4,$5,$6,$7,$8)
                """, ct, Uuid(attempt.Run), Small((short)attempt.Stage), Int(attempt.Ordinal), Int(attempt.Number),
                Uuid(output.Job), Text(attempt.InputDigest.ToLowerInvariant()), Text(output.Digest), Text(output.Dispatch.ToString("N")));
            await RequireOneAsync(db, """
                UPDATE orchestration.scheduled_jobs SET outcome_class=$3
                WHERE job_id=$1 AND dispatch_id=$2 AND terminal_confirmed AND step_key IS NOT NULL
                """, ct, Uuid(output.Job), Uuid(output.Dispatch), Small((short)outcome));
            await RequireOneAsync(db, """
                UPDATE orchestration.engineering_runs SET state=$2,stage=$3,stage_ordinal=$4,
                    version=version+1,updated_at=GREATEST(updated_at,$5) WHERE run_id=$1 AND state=$6
                """, ct, Uuid(intent.Run), Small((short)position.State), Small((short)position.Stage),
                Int(position.Ordinal), Time(now), Small(state));
            if (!currentIdentity()) return false;
            committing();
            await transaction.CommitAsync(ct);
            return true;
        }, token);
    }

    private static async Task<bool> RejectParentForTerminalReviewAsync(Session db, SchedulingMutation.RejectBuildOutput rejection,
        DateTimeOffset now, CancellationToken token)
    {
        Guid[] selected = [rejection.Job.Work.Id, rejection.StageJob];
        var before = await LoadSchedulingAsync(db, token, selected, clock: now);
        var outside = before.Accounts.IsEmpty ? ImmutableDictionary<Guid, ReservationTotals>.Empty :
            await ReadOutsideTotalsAsync(db, selected, before.Accounts.Select(a => a.Definition.Id).ToArray(), token);
        var changes = new SchedulingTransaction(before, now, outside);
        if (rejection.Apply(changes).Status != SchedulingStatus.Applied) return false;
        var after = changes.Snapshot;
        await SaveSchedulingAsync(db, before, after, token);
        await AppendOperationalEventsAsync(db, SchedulingEventProjection.Changes(before, after, now), token);
        await AdvanceSchedulingVersionAsync(db, now, token);
        await RequireOneAsync(db, """
            UPDATE orchestration.scheduled_jobs SET reason_code=$2 WHERE job_id=$1
            """, token, Uuid(rejection.Job.Work.Id), Small((short)rejection.Reason));
        return true;
    }

    private static async Task RecordRejectedBuildOutputAsync(Session db, SchedulingMutation.RejectBuildOutput rejection,
        DateTimeOffset now, CancellationToken token)
    {
        await RequireOneAsync(db, """
            UPDATE orchestration.engineering_runs SET state=$2,version=version+1,updated_at=GREATEST(updated_at,$3)
            WHERE run_id=$1 AND stage=$4 AND state IN ($5,$6) AND policy_digest=$7
            """, token, Uuid(rejection.Job.Work.Id), Small((short)BuildRunState.Failed), Time(now),
            Small((short)rejection.Stage), Small((short)BuildRunState.Authoring), Small((short)BuildRunState.Revising),
            Text(rejection.Binding.Intent.Policy.BuildPolicy!.Digest()));
        await RequireOneAsync(db, """
            UPDATE orchestration.scheduled_jobs SET outcome_class=$3,reason_code=$4
            WHERE job_id=$1 AND dispatch_id=$2 AND terminal_confirmed AND step_key IS NOT NULL
            """, token, Uuid(rejection.StageJob), Uuid(rejection.StageDispatch), Small((short)BuildAttemptOutcome.ReceivedInvalid),
            Small((short)rejection.Reason));
        await RequireOneAsync(db, """
            UPDATE orchestration.scheduled_jobs SET reason_code=$2 WHERE job_id=$1
            """, token, Uuid(rejection.Job.Work.Id), Small((short)rejection.Reason));
    }

    public Task<bool> RecordBuildRunFaultAsync(EngineeringRunIntent intent, BuildReasonCode reason, CancellationToken token,
        (string Role, Guid Job)? onlyWhileLatest = null)
    {
        if (intent is not { Mode: WorkflowMode.Build, Policy.BuildPolicy: { } policy } ||
            reason is not (BuildReasonCode.AuthorityRevoked or BuildReasonCode.RunDeadlineExceeded or BuildReasonCode.ExecutionDeadlineExceeded or
                BuildReasonCode.ArtifactIntegrityError or BuildReasonCode.CoordinationDeadlineExceeded or
                BuildReasonCode.AwaitingOperator or BuildReasonCode.BudgetExhausted or BuildReasonCode.BaseAdvanced or
                BuildReasonCode.InputLimitExceeded))
            return Task.FromResult(false);
        return UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            if (await CheckBuildRuntimeFenceAsync(db, requireLive: false, ct) != BuildReasonCode.None) return false;
            var now = await DirectoryClockAsync(db, ct);
            var saved = await ReadRunIntentAsync(db, intent.Workspace, intent.Principal, intent.Operation, intent.Policy, ct);
            if (saved != (intent with { AcceptedProjection = null })) return false;
            if (await IsRunSupersededAsync(db, intent.Run, ct)) return true;
            // Registration holds the same scheduler lock, so no successor can appear between this read and the update.
            // A successor outdates the caller's deadline, but never a revocation or a run deadline that holds now.
            var recorded = reason;
            if (onlyWhileLatest is { } expected &&
                await ReadLatestStageAttemptAsync(db, intent.Run, expected.Role, ct) != expected.Job)
            {
                if (await ReadBuildStageClockAsync(db, intent, policy.Digest(), ct) is not { } current) return false;
                if (current.Revoked) recorded = BuildReasonCode.AuthorityRevoked;
                else if (current.ObservedAt >= current.AdmittedAt.AddSeconds(policy.RunSeconds))
                    recorded = BuildReasonCode.RunDeadlineExceeded;
                else return false;
            }

            var changed = await db.ExecuteAsync("""
                UPDATE orchestration.engineering_runs SET state=$2, blocked_reason=$3, resume_to=state,
                    version=version+1, updated_at=GREATEST(updated_at,$4)
                WHERE run_id=$1 AND policy_digest=$5 AND state >= $6 AND state <= $7
                """, ct, Uuid(intent.Run), Small((short)BuildRunState.Blocked), Small((short)recorded), Time(now),
                Text(policy.Digest()), Small((short)BuildRunState.Admitted), Small((short)BuildRunState.Publishing));
            if (changed == 0)
                return await db.ScalarAsync("""
                    SELECT state >= $3 FROM orchestration.engineering_runs WHERE run_id=$1 AND policy_digest=$2
                    """, ct, Uuid(intent.Run), Text(policy.Digest()), Small((short)BuildRunState.Published)) is true;
            await AppendOperationalEventsAsync(db, [new OperationalEvent(0, 1, "job", intent.Workspace,
                intent.Task, intent.Run, null, null, null, null, null, null, null, now, default, null, null)
                {
                    Governance = new(GovernanceRule.EngineeringContinuation, GovernanceOutcome.Denied,
                        Guid.NewGuid(), intent.Principal, After: (int)recorded) { Workspace = intent.Workspace }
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

    private static async Task RegisterBuildStageAttemptAsync(Session db, ScheduledJob job, BuildStageAttempt attempt,
        CancellationToken token)
    {
        if (!job.Governed || !SchedulingTransaction.TryGeneratedStage(job.Work.WorkReference, out var run, out _, out var role) ||
            !attempt.MatchesReference(run, role, job.Work.WorkReference[(job.Work.WorkReference.LastIndexOf(':') + 1)..]))
            throw new InvalidDataException("The Build attempt does not match its stage registration.");

        if (await db.ScalarAsync("""
            SELECT state FROM orchestration.engineering_runs
            WHERE run_id=$1 AND stage=$2 AND stage_ordinal=$3 AND policy_digest IS NOT NULL FOR UPDATE
            """, token, Uuid(run), Small((short)attempt.Stage), Int(attempt.Ordinal)) is not short state ||
            (BuildRunState)state != (attempt.Stage switch
            {
                BuildStage.Author => attempt.Number == 1 ? BuildRunState.SourceSealed : BuildRunState.Authoring,
                BuildStage.AuthorRevision => BuildRunState.Revising,
                _ => BuildRunState.Reviewing
            }))
            throw new InvalidOperationException("The Build stage was not eligible under its durable position.");

        if (attempt.Stage == BuildStage.Author && attempt.Number == 1)
            await RequireOneAsync(db, """
                UPDATE orchestration.engineering_runs SET state=$2, version=version+1 WHERE run_id=$1 AND state=$3
                """, token, Uuid(run), Small((short)BuildRunState.Authoring),
                Small((short)BuildRunState.SourceSealed));
    }
}
