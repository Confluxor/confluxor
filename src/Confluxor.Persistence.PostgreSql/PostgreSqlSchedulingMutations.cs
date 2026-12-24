using System.Collections.Immutable;
using Npgsql;
using NpgsqlTypes;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : ISchedulingMutations, IBuildCheckAuthorityReader
{
    public Task<bool> MayRunBuildChecksAsync(ScheduledJob job, CancellationToken token) =>
        UseAsync(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
            var db = new Session(connection, transaction);
            await db.ExecuteAsync("SET TRANSACTION READ ONLY", ct);
            await CheckSchedulingFormatAsync(db, false, ct);
            var now = new DateTimeOffset((DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
                ?? throw new InvalidOperationException("The database clock is unavailable.")));
            var dependencies = new MutationDependencies(job.Work.Id);
            var selected = await dependencies.ReadIdsAsync(db, now, ct);
            var snapshot = await LoadSchedulingAsync(db, ct, selected, dependencies, now);
            var outside = snapshot.Accounts.IsEmpty ? ImmutableDictionary<Guid, ReservationTotals>.Empty :
                await ReadOutsideTotalsAsync(db, selected, snapshot.Accounts.Select(a => a.Definition.Id).ToArray(), ct);
            var current = new SchedulingTransaction(snapshot, now, outside).MayRunBuildChecks(job);
            await transaction.RollbackAsync(ct);
            return current;
        }, token);

    public Task<SchedulingResult> ApplyAsync(SchedulingMutation mutation, CancellationToken token)
    {
        SchedulingResult? budgetRefusal = null;
        // The engineering cancellation visits all child stages and requester authority.
        return mutation is SchedulingMutation.ConfigureWorkspaceFunding funding ? ApplyWorkspaceFundingAsync(funding, token) :
            TransactAsync(mutation.Apply, mutation is SchedulingMutation.CancelEngineering ? null :
            MutationDependencies.For(mutation), token, mutation,
            mayApply: mutation switch
            {
                { Registration: { } registration } => async (db, ct) =>
                    await MayUseLegacyRunIdAsync(db, registration.Work.Id, ct) &&
                    await GeneratedStageAuthorityCurrentAsync(db, registration.Work.WorkReference, ct, registration.Work.Id,
                        recoveryRegistration: mutation.StageRecovery is not null) &&
                    (mutation.StageRecovery is not { } recovery ||
                        await db.ScalarAsync("""
                            SELECT NOT EXISTS (SELECT FROM orchestration.clarification_events
                            WHERE event_kind=5 AND job_id<>$1 AND payload#>>'{Inputs,BuildAttempt,Recovery,Approval}'=$2)
                            """, ct, Uuid(registration.Work.Id), Text(recovery.Approval.ToString("D"))) is true),
                SchedulingMutation.Acquire { EngineeringIntent: { } intent } =>
                    async (db, ct) => !await IsRunSupersededAsync(db, intent.Intent.Run, ct) &&
                        !await IsUnclassifiedLegacyBuildAsync(db, intent.Intent.Run, ct) &&
                        await IntentBindingIsCurrentAsync(db, intent.Intent, intent.Source, ct,
                            committedDispatch: intent.Intent.Policy.BuildPolicy is not null) &&
                        (intent.Intent.Policy.BuildPolicy is null || await BuildStageStartCurrentAsync(db, intent.Intent, BuildStage.Verify, ct)),
                SchedulingMutation.GovernedDispatch { Inputs.EngineeringIntent: { } intent } dispatch =>
                    async (db, ct) => !await IsRunSupersededAsync(db, intent.Intent.Run, ct) &&
                        !await IsUnclassifiedLegacyBuildAsync(db, intent.Intent.Run, ct) &&
                        await IntentBindingIsCurrentAsync(db, intent.Intent, intent.Source, ct) &&
                        await BuildDispatchProviderCurrentAsync(db, dispatch, ct),
                SchedulingMutation.Acquire acquire => (db, ct) => MayAcquireStageAsync(db, acquire.Job, ct),
                SchedulingMutation.ResumeGeneratedBuild resume =>
                    async (db, ct) => !await IsRunSupersededAsync(db, resume.Job.Work.Id, ct) &&
                        !await IsUnclassifiedLegacyBuildAsync(db, resume.Job.Work.Id, ct),
                SchedulingMutation.RejectBuildOutput reject => async (db, ct) =>
                    reject.Binding.Intent.Policy.BuildPolicy is { } policy &&
                    await ReadBuildStageClockAsync(db, reject.Binding.Intent, policy.Digest(), ct) is
                        { Revoked: false, State: BuildRunState.Authoring or BuildRunState.Revising } clock &&
                    clock.Stage == reject.Stage && !await IsRunSupersededAsync(db, reject.Job.Work.Id, ct) &&
                    await IntentBindingIsCurrentAsync(db, reject.Binding.Intent, reject.Binding.Source, ct, committedDispatch: true),
                SchedulingMutation.ApproveDraft approve =>
                    async (db, ct) => !await IsRunSupersededAsync(db, approve.Manifest.Run, ct) &&
                        await BuildDraftMutationAllowedAsync(db, approve.Manifest.Run, approve.Digest, approval: true, ct),
                SchedulingMutation.ClaimDraft claim =>
                    async (db, ct) => !await IsRunSupersededAsync(db, claim.Run, ct) &&
                        await BuildDraftMutationAllowedAsync(db, claim.Run, claim.Digest, approval: false, ct, BuildStage.PushBranch),
                SchedulingMutation.AdvanceDraft { Stage: DraftContinuationStage.DraftIntent } draft =>
                    (db, ct) => BuildDraftMutationAllowedAsync(db, draft.Run, draft.Digest, approval: false, ct, BuildStage.CreateDraft),
                SchedulingMutation.GovernedDispatch stage =>
                    async (db, ct) => await GeneratedStageAuthorityCurrentAsync(db, stage.Job.Work.WorkReference, ct, stage.Job.Work.Id) &&
                        await BuildDispatchProviderCurrentAsync(db, stage, ct),
                SchedulingMutation.CompleteIntentBuild complete => async (db, ct) =>
                    await ReadCheckpointEventAsync(db, complete.Job.Work.Id, false, ct) is { } latest &&
                    latest.Id == complete.Checkpoint && latest.Inputs.EngineeringIntent == complete.Binding &&
                    !await IsRunSupersededAsync(db, complete.Binding.Intent.Run, ct) &&
                    (complete.Binding.Intent.Policy.BuildPolicy is not { } build ||
                        await ReadBuildStageClockAsync(db, complete.Binding.Intent, build.Digest(), ct) is
                            { State: BuildRunState.Verifying, Stage: BuildStage.Verify, Revoked: false }) &&
                    await IntentBindingIsCurrentAsync(db, complete.Binding.Intent, complete.Binding.Source, ct,
                        committedDispatch: complete.Binding.Intent.Policy.BuildPolicy is not null),
                SchedulingMutation.CancelEngineering cancellation =>
                    (db, ct) => MayCancelEngineeringIntentAsync(db, cancellation, ct),
                _ => null
            },
            deny: () => mutation is SchedulingMutation.CancelEngineering
                ? new SchedulingResult(SchedulingStatus.NotFound)
                : budgetRefusal ?? new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.PolicyDenied));

        async Task<bool> MayAcquireStageAsync(Session db, Guid id, CancellationToken ct)
        {
            budgetRefusal = null;
            if (await IsRunSupersededAsync(db, id, ct) || await IsUnclassifiedLegacyBuildAsync(db, id, ct)) return false;
            if (await ReadAuthorityJobAsync(db, id, ct) is not { } job) return true;
            if (!await GeneratedStageAuthorityCurrentAsync(db, job.Work.WorkReference, ct, job.Work.Id)) return false;
            budgetRefusal = await CheckBuildBudgetAsync(db, job, ct);
            return budgetRefusal is null;
        }
    }

    private static async Task<bool> BuildDispatchProviderCurrentAsync(Session db, SchedulingMutation.GovernedDispatch dispatch,
        CancellationToken token) => dispatch.Inputs.BuildAttempt is null && dispatch.PlannedProviderDispatch?.CredentialGeneration is null ||
        !await BuildProviderRevokedAsync(db, dispatch.PlannedProviderDispatch, token);

    private static async Task<bool> BuildProviderRevokedAsync(Session db, ProviderDispatchBinding? dispatch, CancellationToken token)
    {
        if (dispatch is null) return false;
        return await db.ScalarAsync("""
            SELECT EXISTS (SELECT FROM orchestration.engineering_revocations WHERE revoked_at<=clock_timestamp() AND
                ((scope_kind=2 AND scope_id=$1) OR (scope_kind=3 AND scope_id=$2)))
            """, token, Text(dispatch.Provider), Text(dispatch.CredentialGeneration?.ToString("D"))) is true;
    }

    private static async Task<bool> GeneratedStageAuthorityCurrentAsync(Session db, string reference, CancellationToken token,
        Guid? job = null, bool recoveryRegistration = false, bool starting = true)
    {
        if (!reference.StartsWith("v02-stage:", StringComparison.Ordinal)) return true;
        if (!SchedulingTransaction.TryGeneratedStage(reference, out var parent, out var checkpoint, out var role)) return false;
        if (await IsRunSupersededAsync(db, parent, token) ||
            starting && await IsUnclassifiedLegacyBuildAsync(db, parent, token)) return false;
        var current = await ReadCheckpointEventAsync(db, parent, false, token);
        if (current?.Id != checkpoint || current.Inputs.EngineeringIntent is { } binding &&
            !await IntentBindingIsCurrentAsync(db, binding.Intent, binding.Source, token, committedDispatch: !starting)) return false;
        if (current.Inputs.EngineeringIntent?.Intent is { Policy.BuildPolicy: { } policy } build)
        {
            if (starting)
            {
                if (BuildStageAttempt.First(parent, role, reference[(reference.LastIndexOf(':') + 1)..]) is not { } attempt ||
                    !await BuildStageStartCurrentAsync(db, build, attempt.Stage, token, job, recoveryRegistration, attempt.Ordinal)) return false;
            }
            else if (await ReadBuildStageClockAsync(db, build, policy.Digest(), token) is not { Revoked: false }) return false;
        }
        var prerequisites = EngineeringStageGraph.RequiredSettlements(role, current.Inputs.StageGraph?.ParallelAuthors == true).ToArray();
        if (prerequisites.Length == 0) return true;
        if (await ReadAuthorityJobAsync(db, parent, token) is not { } parentJob) return false;
        foreach (var previous in prerequisites)
        {
            // A renewal-carried author is the only author of its checkpoint: it settled under the original one.
            if (previous == "author" && current.Inputs.CarriedBuildAuthor is { } carried)
            {
                if (!await CarriedAuthorCurrentAsync(db, parentJob, current, carried, token)) return false;
                continue;
            }
            // A renewal-carried review or author revision settled under its original checkpoint too.
            if (current.Inputs.CarriedStage(previous) is { } carriedStage)
            {
                if (!await CarriedStageCurrentAsync(db, parentJob, current, carriedStage, token)) return false;
                continue;
            }
            if (await ReadGeneratedStageAsync(db, parent, checkpoint, previous, token) is { } child &&
                child.ConfirmsGeneratedStage(parentJob, current, previous)) continue;
            if (previous != "author" ||
                !await AdoptedAuthorCurrentAsync(db, parent, current, token)) return false;
        }
        return true;
    }

    /// <summary>
    /// Confirms a renewal-carried author against its original checkpoint: the exact settled dispatch, its
    /// single accepted output, the unchanged source and the renewed checkpoint's unchanged authority.
    /// </summary>
    private static async Task<bool> CarriedAuthorCurrentAsync(Session db, ScheduledJob parentJob,
        ClarificationEvent current, BuildAuthorCarryover carried, CancellationToken token)
    {
        if (!carried.Valid || current.Inputs.EngineeringIntent?.Source.Digest != carried.SourceDigest ||
            await ReadCheckpointEventByIdAsync(db, parentJob.Work.Id, carried.Checkpoint, token) is not { } original ||
            !SchedulingTransaction.CarriedAuthorCheckpointMatches(current, original) ||
            await db.ScalarAsync("""
                SELECT count(*) FROM orchestration.engineering_stage_outputs
                WHERE run_id=$1 AND job_id=$2 AND stage=$3 AND ordinal=0 AND artifact_ref=$4 AND output_digest=$5
                """, token, Uuid(parentJob.Work.Id), Uuid(carried.Job), Small((short)BuildStage.Author),
                Text(carried.Dispatch.ToString("N")), Text(carried.OutputDigest)) is not 1L)
            return false;
        var author = await ReadEngineeringRunAsync(db, carried.Job, token);
        return author.Job?.DispatchId == carried.Dispatch && author.HasExactReceipt && !author.HasConflictingReceipt &&
            author.ConfirmsGeneratedStage(parentJob, original, "author", carried.Dispatch);
    }

    /// <summary>
    /// Confirms a renewal-carried review or author revision against its original checkpoint: the exact settled
    /// dispatch and its single accepted output for that stage, under the renewed checkpoint's unchanged authority.
    /// </summary>
    private static async Task<bool> CarriedStageCurrentAsync(Session db, ScheduledJob parentJob,
        ClarificationEvent current, BuildStageCarryover carried, CancellationToken token)
    {
        if (!carried.Valid ||
            await ReadCheckpointEventByIdAsync(db, parentJob.Work.Id, carried.Checkpoint, token) is not { } original ||
            !SchedulingTransaction.CarriedStageCheckpointMatches(current, original, carried.Role) ||
            await db.ScalarAsync("""
                SELECT count(*) FROM orchestration.engineering_stage_outputs
                WHERE run_id=$1 AND job_id=$2 AND stage=$3 AND ordinal=$4 AND artifact_ref=$5 AND output_digest=$6
                """, token, Uuid(parentJob.Work.Id), Uuid(carried.Job), Small((short)carried.Stage), Int(carried.Ordinal),
                Text(carried.Dispatch.ToString("N")), Text(carried.OutputDigest)) is not 1L)
            return false;
        var stage = await ReadEngineeringRunAsync(db, carried.Job, token);
        return stage.Job?.DispatchId == carried.Dispatch && stage.HasExactReceipt && !stage.HasConflictingReceipt &&
            stage.ConfirmsGeneratedStage(parentJob, original, carried.Role, carried.Dispatch);
    }

    private static async Task<bool> AdoptedAuthorCurrentAsync(Session db, Guid successor,
        ClarificationEvent current, CancellationToken token)
    {
        var adoption = await ReadLegacyBuildAuthorAdoptionAsync(db, successor, token);
        if (adoption is null || current.Inputs.EngineeringIntent is not { } binding ||
            binding.Intent.Supersedes != adoption.PredecessorRun ||
            binding.Source.Digest != adoption.SourceDigest ||
            await ReadAuthorityJobAsync(db, adoption.PredecessorRun, token) is not { } oldParent ||
            await ReadCheckpointEventAsync(db, adoption.PredecessorRun, false, token) is not { } oldCheckpoint ||
            oldCheckpoint.Inputs.EngineeringIntent?.Source.SourcePolicy != binding.Source.SourcePolicy ||
            oldCheckpoint.Inputs.EngineeringIntent?.Source.Repository != binding.Source.Repository)
            return false;
        var author = await ReadEngineeringRunAsync(db, adoption.AuthorJob, token);
        var review = await ReadEngineeringRunAsync(db, adoption.ReviewJob, token);
        return author.Job?.DispatchId == adoption.AuthorDispatch && author.HasExactReceipt &&
            !author.HasConflictingReceipt &&
            author.ConfirmsGeneratedStage(oldParent, oldCheckpoint, "author", adoption.AuthorDispatch) &&
            review.Job is { State: ScheduledState.ReconciliationRequired, TerminalConfirmed: false,
                DispatchId: { } original } && original == adoption.ReviewDispatch &&
            !review.HasExactReceipt && !review.HasConflictingReceipt;
    }

    private static async Task<bool> BuildStageStartCurrentAsync(Session db, EngineeringRunIntent intent, BuildStage stage,
        CancellationToken token, Guid? job = null, bool recoveryRegistration = false, int? ordinal = null)
    {
        if (intent.Policy.BuildPolicy is not { } policy ||
            await ReadBuildStageClockAsync(db, intent, policy.Digest(), token) is not { } clock) return false;
        var queuedAt = job is { } id ? (await ReadAuthorityJobAsync(db, id, token))?.EnqueuedAt : null;
        return clock.Deadlines(policy, stage, queuedAt ?? (recoveryRegistration ? clock.ObservedAt : null), ordinal) is not null;
    }

    private static async Task<bool> MayCancelEngineeringIntentAsync(Session db,
        SchedulingMutation.CancelEngineering cancellation, CancellationToken token)
    {
        var checkpoint = await ReadCheckpointEventAsync(db, cancellation.Run, false, token);
        if (checkpoint?.Inputs.EngineeringIntent is not { } binding) return true;
        var intent = binding.Intent;
        return intent.Workspace == cancellation.Workspace && intent.Task == cancellation.Task &&
            intent.Run == cancellation.Run && intent.Principal == cancellation.Principal &&
            await IntentBindingIsCurrentAsync(db, intent, binding.Source, token);
    }

    private static async Task<bool> MayUseLegacyRunIdAsync(Session db, Guid run, CancellationToken ct)
    {
        // Legacy registration cannot consume a provisional server-issued run identifier.
        // Both intake and scheduling hold the same scheduler writer fence.
        if (await db.ScalarAsync("SELECT to_regclass('orchestration.engineering_run_intents') IS NOT NULL", ct) is not true)
            return true;
        return await db.ScalarAsync(
            "SELECT NOT EXISTS (SELECT FROM orchestration.engineering_run_intents WHERE run_id=$1)", ct, Uuid(run)) is true;
    }

    private async Task<SchedulingResult> ApplyWorkspaceFundingAsync(SchedulingMutation.ConfigureWorkspaceFunding funding,
        CancellationToken token)
    {
        try
        {
            return await TransactAsync(funding.Apply, null, token, funding, beforeCommit: result =>
            {
                if (result.Status != SchedulingStatus.NotFound && !funding.IdentityIsCurrent())
                    throw new FundingIdentityWithdrawn();
            });
        }
        catch (FundingIdentityWithdrawn)
        {
            // The pending allocation and its governance entry rolled back together. Record only the refusal.
            var denial = new SchedulingResult(SchedulingStatus.NotFound);
            await AppendGovernanceAsync(AuditSchedulingDecision(funding, denial, SchedulingSnapshot.Empty, default)!, token);
            return denial;
        }
    }

    private sealed class FundingIdentityWithdrawn : Exception;

    public Task<int> RecoverExpiredAsync(CancellationToken token) =>
        TransactAsync(tx => tx.Recover(), new MutationDependencies(Expired: true, WakeWaiters: true), token);

    private sealed record MutationDependencies(Guid? Target = null, Guid? Lease = null, Guid? Dispatch = null,
        Guid? Settlement = null, bool Acquire = false, bool Expired = false, bool WakeWaiters = false, string? Digest = null,
        SchedulingMutation.RegistrationScope? Registration = null, Guid? StageParent = null)
    {
        internal static MutationDependencies For(SchedulingMutation command) => command switch
        {
            { Registration: { } registration } => new(Registration: registration),
            SchedulingMutation.ApproveDraft a => new(a.Manifest.Run, Digest: a.Digest),
            SchedulingMutation.ClaimDraft c => new(c.Run, Digest: c.Digest),
            SchedulingMutation.AdvanceDraft a => new(a.Run, Digest: a.Digest),
            SchedulingMutation.DraftReceipt r => new(r.Run, Digest: r.Digest),
            SchedulingMutation.Acquire a => new(a.Job, Lease: a.Token, Acquire: true,
                StageParent: a.EngineeringIntent?.Intent.Policy.BuildPolicy is null ? null : a.Job),
            SchedulingMutation.Dispatch d => new(d.Lease.JobId, Dispatch: d.Identity, WakeWaiters: true),
            SchedulingMutation.GovernedDispatch g => new(g.Job.Work.Id, Dispatch: g.Identity, WakeWaiters: true,
                StageParent: DispatchAuthorityEvidence.ReferencedParent(g.Job.Work)),
            SchedulingMutation.ResumeGeneratedBuild r => new(r.Job.Work.Id),
            SchedulingMutation.CompleteIntentBuild c => new(c.Job.Work.Id, WakeWaiters: true, StageParent: c.Job.Work.Id),
            SchedulingMutation.RejectBuildOutput r => new(r.Job.Work.Id, StageParent: r.Job.Work.Id),
            SchedulingMutation.Prerequisites p => new(p.Job.Work.Id, WakeWaiters: true),
            SchedulingMutation.Defer d => new(d.Lease.JobId, WakeWaiters: true),
            SchedulingMutation.Cancel c => new(c.Job, WakeWaiters: true),
            SchedulingMutation.Settle s => new(s.Evidence.JobId, Settlement: s.Evidence.Id, WakeWaiters: true),
            SchedulingMutation.RecordProviderOutcome p => new(p.Observation.Dispatch.Job, Settlement: p.Observation.Receipt, WakeWaiters: true),
            SchedulingMutation.RecordHeldComputation p => new(p.Computation.Dispatch.Job, Settlement: p.EventId, WakeWaiters: true),
            SchedulingMutation.Reconcile r => new(r.Evidence.JobId, Settlement: r.Evidence.Id, WakeWaiters: true),
            _ => throw new InvalidOperationException("Unknown scheduling dependencies.")
        };

        internal async Task<Guid[]> ReadIdsAsync(Session db, DateTimeOffset now, CancellationToken ct)
        {
            if (Registration is not null) return await ReadRegistrationIdsAsync(db, Registration, ct);
            // Each branch matches a domain dependency. Explicit identities retain replay protection
            // even for terminal work. Rate policy counts all recent starts on the requested provider.
            using var command = db.Command("""
                WITH relevant AS (
                    SELECT job_id FROM orchestration.scheduled_jobs WHERE job_id=$1 OR lease_token=$2 OR dispatch_id=$3
                    UNION SELECT job_id FROM accounting.settlement_events WHERE event_id=$4
                    UNION SELECT job_id FROM orchestration.scheduled_jobs WHERE work_reference >= $10 AND work_reference < $11
                    UNION SELECT history.job_id FROM orchestration.scheduled_jobs target
                        JOIN orchestration.scheduled_jobs history ON
                            history.work_reference >= ('v02-stage:' || split_part(target.work_reference, ':', 2) || ':')
                            AND history.work_reference < ('v02-stage:' || split_part(target.work_reference, ':', 2) || ';')
                        WHERE $5 AND target.job_id=$1 AND target.step_key IS NOT NULL
                    UNION SELECT job_id FROM orchestration.scheduled_jobs WHERE $5 AND state IN (2,3,4)
                    UNION SELECT job_id FROM orchestration.scheduled_jobs WHERE $6 AND state IN (2,3) AND lease_expires_at <= $8
                    UNION SELECT job_id FROM orchestration.scheduled_jobs WHERE $7 AND state=1 AND reason=$9
                    UNION SELECT c.job_id FROM orchestration.clarification_events c
                        JOIN orchestration.scheduled_jobs recent ON recent.job_id=c.job_id
                        JOIN orchestration.scheduled_jobs target ON target.job_id=$1 AND target.provider_id=recent.provider_id
                        WHERE $5 AND c.event_kind=7 AND (c.payload->>'RecordedAt')::timestamptz > $8 - interval '1 minute'
                        AND EXISTS (SELECT FROM orchestration.clarification_events registration
                            WHERE registration.job_id=$1 AND registration.event_kind=5
                            AND registration.payload->'Inputs'->'Capacity'->>'StartsPerMinute' IS NOT NULL)
                )
                SELECT j.job_id,j.work_reference FROM relevant r JOIN orchestration.scheduled_jobs j USING(job_id)
                """, Uuid(Target), Uuid(Lease), Uuid(Dispatch), Uuid(Settlement), Bool(Acquire), Bool(Expired), Bool(WakeWaiters), Time(now), Small((short)SchedulingReason.CapacityExhausted),
                Text(StageBoundary(StageParent, ':')), Text(StageBoundary(StageParent, ';')));
            return await ReadJobIdsWithParentsAsync(command, ct);
        }
    }

    // Operational events for a changed generated stage carry the durable parent run identity.
    private static async Task<Guid[]> ReadJobIdsWithParentsAsync(NpgsqlCommand command, CancellationToken token)
    {
        await using var reader = await command.ExecuteReaderAsync(token);
        var ids = new HashSet<Guid>();
        while (await reader.ReadAsync(token))
        {
            ids.Add(reader.GetGuid(0));
            if (reader.GetString(1).Split(':') is ["v02-stage", var parent, _, _, _] &&
                Guid.TryParseExact(parent, "N", out var id)) ids.Add(id);
        }
        return ids.ToArray();
    }

    private static async Task<Guid[]> ReadRegistrationIdsAsync(Session db, SchedulingMutation.RegistrationScope scope,
        CancellationToken token)
    {
        var exact = new HashSet<Guid> { scope.Work.Id };
        Guid? stageParent = null;
        if (scope.EngineeringTask.HasValue && scope.Work.WorkReference?.Split(':') is ["v02-stage", var text, _, _, _]
            && Guid.TryParseExact(text, "N", out var parent))
        {
            exact.Add(parent);
            stageParent = parent;
        }
        if (scope.FallbackFrom is { } predecessor)
            exact.Add(predecessor);
        // Include every earlier claimed role for the same parent, even across checkpoint changes,
        // and every fallback claim against the predecessor. Core determines their meaning.
        using var query = db.Command("""
            WITH registration_jobs AS (
                SELECT job_id FROM orchestration.scheduled_jobs WHERE job_id=ANY($1)
                UNION SELECT job_id FROM orchestration.scheduled_jobs WHERE $2 AND state=1 AND reason=$3
                UNION SELECT job_id FROM orchestration.scheduled_jobs WHERE work_reference >= $4 AND work_reference < $5
                UNION SELECT job_id FROM orchestration.scheduled_jobs WHERE work_reference >= $6 AND work_reference < $7
                UNION SELECT job_id FROM orchestration.clarification_events WHERE payload#>>'{Inputs,FallbackFrom}'=$8
            )
            SELECT j.job_id,j.work_reference FROM registration_jobs r JOIN orchestration.scheduled_jobs j USING(job_id)
            """, Ids(exact.ToArray()), Bool(scope.MayWakeCapacityWaiters), Small((short)SchedulingReason.CapacityExhausted),
            Text(StageBoundary(stageParent, ':')), Text(StageBoundary(stageParent, ';')),
            Text(StageBoundary(scope.FallbackFrom, ':')), Text(StageBoundary(scope.FallbackFrom, ';')),
            Text(scope.FallbackFrom?.ToString("D")));
        return await ReadJobIdsWithParentsAsync(query, token);

    }

    // work_reference uses C collation. The successor of the final ASCII colon is a semicolon.
    private static string? StageBoundary(Guid? id, char last) => id.HasValue ? $"v02-stage:{id.Value:N}{last}" : null;

    // Include every held account, even if it no longer applies to a new admission. For each
    // in-scope policy series, preserve every current definition or one inactive witness, so
    // Core can still deny a missing period. Core determines applicable funding and amounts.
    private const string LifecycleAccountFilter = """
         WHERE account_id=ANY($1) OR (resource_kind=11 AND split_part(scope_id, ':', 1)=ANY($2))
            OR account_id IN (
                WITH applicable AS (
                    SELECT account_id,scope,scope_id,task_project_id,resource_kind,currency,quota_window,
                        (starts_at IS NULL OR (starts_at <= $7 AND ends_at > $7)) AS active
                    FROM accounting.capacity_accounts
                    WHERE $3::text IS NOT NULL AND resource_kind<>11 AND (
                        scope IN (0,4,5) OR (scope=1 AND scope_id=$3)
                        OR (scope=2 AND scope_id IN ($4,$6))
                        OR (scope=3 AND scope_id=$5 AND task_project_id IS NOT DISTINCT FROM $4))
                ), representatives AS (
                    SELECT DISTINCT ON (scope,scope_id,task_project_id,resource_kind,currency,quota_window) account_id
                    FROM applicable ORDER BY scope,scope_id,task_project_id,resource_kind,currency,quota_window,
                        active DESC,account_id
                )
                SELECT account_id FROM applicable WHERE active
                UNION SELECT account_id FROM representatives
            )
        """;

    private static NpgsqlParameter Ids(Guid[] ids) => Param(NpgsqlDbType.Array | NpgsqlDbType.Uuid, ids);

    private static async Task<ImmutableDictionary<Guid, ReservationTotals>> ReadOutsideTotalsAsync(Session db,
        Guid[] selected, Guid[] accounts, CancellationToken ct)
    {
        using var command = db.Command("""
            SELECT account_id,sum(held_amount),sum(coalesce(actual_amount,0)),
                COALESCE(SUM(reserved_amount) FILTER (WHERE settlement_basis=2),0)
            FROM accounting.resource_reservations WHERE account_id=ANY($2) AND NOT (job_id=ANY($1)) GROUP BY account_id
            """, Ids(selected), Ids(accounts));
        await using var reader = await command.ExecuteReaderAsync(ct);
        var totals = ImmutableDictionary.CreateBuilder<Guid, ReservationTotals>();
        while (await reader.ReadAsync(ct))
            totals.Add(reader.GetGuid(0), new(reader.GetDecimal(1), reader.GetDecimal(2), reader.GetDecimal(3)));
        return totals.ToImmutable();
    }
}
