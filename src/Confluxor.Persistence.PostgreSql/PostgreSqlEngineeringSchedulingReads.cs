using System.Collections.Immutable;
using System.Data;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Core.Observability;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IEngineeringSchedulingReads
{
    private Func<ProviderDispatchBinding, CancellationToken, Task<PendingMeteredComputation?>>? heldComputationReader;

    public void BindHeldComputationReader(Func<ProviderDispatchBinding, CancellationToken, Task<PendingMeteredComputation?>> reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        heldComputationReader = reader;
    }

    private Session AuthoritySession(Npgsql.NpgsqlConnection connection, Npgsql.NpgsqlTransaction transaction) =>
        new(connection, transaction) { HeldComputationReader = heldComputationReader };

    private static async Task<PendingMeteredComputation?> VerifyHeldComputationAsync(Session db, SchedulingSnapshot snapshot,
        ScheduledJob job, CancellationToken token)
    {
        if (db.HeldComputationReader is not { } reader ||
            job is not { State: ScheduledState.ReconciliationRequired, TerminalConfirmed: false, DispatchId: { } dispatch,
                Lease: { } lease } ||
            snapshot.Clarifications.LastOrDefault(c => c.JobId == job.Work.Id) is not
                { RetainsEngineeringOutput: true, ProviderDispatch: { } binding } ||
            binding.Dispatch != dispatch || binding.Job != job.Work.Id || binding.LeaseEpoch != lease.Epoch)
            return null;

        var relevant = snapshot.Settlements.Where(s => s.Evidence.JobId == job.Work.Id &&
            (s.Evidence.TerminalConfirmed || s.Evidence.EvidenceReference.StartsWith("held-computation:", StringComparison.Ordinal)))
            .Take(2).ToArray();
        if (relevant is not [{ Evidence: { TerminalConfirmed: false, Observations.IsEmpty: true } recorded }] ||
            await reader(binding, token) is not { } outcome || outcome.Dispatch != binding ||
            outcome.EvidenceReference != recorded.EvidenceReference ||
            !outcome.MatchesFullHold(snapshot.Reservations.Where(r => r.JobId == binding.Job && r.Epoch == binding.LeaseEpoch)
                .Join(snapshot.Accounts, r => r.AccountId, a => a.Definition.Id, (r, a) => (r, a.Definition))))
            return null;
        return outcome;
    }

    private Task<T> ReadEngineeringAsync<T>(Func<Session, CancellationToken, Task<T>> read, CancellationToken token) =>
        UseAsync(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var db = AuthoritySession(connection, transaction);
            await db.ExecuteAsync("SET TRANSACTION READ ONLY", ct);
            await CheckSchedulingFormatAsync(db, false, ct);
            return await read(db, ct);
        }, token);

    public Task<PriorEngineeringStage?> ReadPriorStageAsync(string referencePrefix, CancellationToken token) =>
        ReadEngineeringAsync((db, ct) => ReadPriorStageAsync(db, referencePrefix, ct), token);

    public Task<Guid?> ReadLatestStageAttemptAsync(Guid run, string role, CancellationToken token) =>
        ReadEngineeringAsync((db, ct) => ReadLatestStageAttemptAsync(db, run, role, ct), token);

    private static async Task<Guid?> ReadLatestStageAttemptAsync(Session db, Guid run, string role, CancellationToken token) =>
        await db.ScalarAsync("""
            SELECT job_id FROM orchestration.scheduled_jobs
            WHERE work_reference >= $1 AND work_reference < $2 AND split_part(work_reference,':',4)=$3
            ORDER BY attempt DESC NULLS LAST, job_id LIMIT 1
            """, token, Text($"v02-stage:{run:N}:"), Text($"v02-stage:{run:N};"), Text(role)) as Guid?;

    private static async Task<PriorEngineeringStage?> ReadPriorStageAsync(Session db, string referencePrefix,
        CancellationToken token, bool denyAmbiguity = false)
    {
        // work_reference has C collation. The next ASCII byte after ':' bounds this whole role prefix.
        if (!referencePrefix.EndsWith(':')) throw new ArgumentException("Invalid stage reference prefix.", nameof(referencePrefix));
        using var command = db.Command("""
            SELECT j.job_id,j.work_reference,j.step_key,j.attempt FROM orchestration.scheduled_jobs j
            LEFT JOIN orchestration.engineering_stage_outputs o ON o.job_id=j.job_id
            WHERE j.work_reference >= $1 AND j.work_reference < $2
            ORDER BY (o.job_id IS NOT NULL) DESC, (j.state=5 AND j.terminal_confirmed AND j.reason=0
                AND j.outcome_class IS DISTINCT FROM 1) DESC,
                j.attempt DESC NULLS LAST, j.job_id LIMIT 2
            """, Text(referencePrefix), Text(referencePrefix[..^1] + ";"));
        await using var rows = await command.ExecuteReaderAsync(token);
        if (!await rows.ReadAsync(token)) return null;
        var stage = new PriorEngineeringStage(rows.GetGuid(0), rows.GetString(1));
        var key = OptionalText(rows, 2);
        int? attempt = rows.IsDBNull(3) ? null : rows.GetInt32(3);
        if (await rows.ReadAsync(token))
        {
            if (key is null || key != OptionalText(rows, 2) || stage.Reference != rows.GetString(1) ||
                attempt is null || rows.IsDBNull(3) || attempt == rows.GetInt32(3))
                return denyAmbiguity ? null : throw new InvalidOperationException("Ambiguous generated stage identity.");
        }
        return stage;
    }

    private static async Task<EngineeringRunEvidence?> ReadGeneratedStageAsync(Session db, Guid parent,
        Guid checkpoint, string role, CancellationToken token) =>
        await ReadPriorStageAsync(db, $"v02-stage:{parent:N}:{checkpoint:N}:{role}:", token, denyAmbiguity: true)
            is { } stage ? await ReadEngineeringRunAsync(db, stage.Job, token) : null;

    public Task<EngineeringRunEvidence> ReadEngineeringRunAsync(Guid run, CancellationToken token) =>
        ReadEngineeringAsync((db, ct) => ReadEngineeringRunAsync(db, run, ct), token);

    public Task<ClarificationEvent?> ReadEngineeringCheckpointAsync(Guid job, Guid checkpoint, CancellationToken token) =>
        ReadEngineeringAsync((db, ct) => ReadCheckpointEventByIdAsync(db, job, checkpoint, ct), token);

    public Task<bool> HasAcceptedImportedReviewAsync(EngineeringIntentExecution binding, string reference,
        EngineeringCandidate candidate, CancellationToken token) =>
        ReadEngineeringAsync(async (db, ct) => await HasAcceptedImportedReviewAsync(db,
            await ReadEngineeringRunAsync(db, binding.Intent.Run, ct), binding, reference, candidate, ct), token);

    private static async Task<bool> HasAcceptedImportedReviewAsync(Session db, EngineeringRunEvidence accepted,
        EngineeringIntentExecution binding, string reference, EngineeringCandidate candidate, CancellationToken token)
    {
        var intent = binding.Intent;
        if (candidate.AcceptedRound is not { } round) return false;
        var authorRole = round == 0 ? "author" : BuildStageRole.AuthorRevision(round);
        var reviewRole = round == 0 ? "review" : BuildStageRole.ReviewRevision(round);
        if (candidate.ReviewDispatch is not { } dispatch || dispatch == Guid.Empty ||
            accepted.AcceptedIntegratedCandidate != reference || accepted.Current?.Inputs.EngineeringIntent != binding ||
            await ReadCheckpointEventAsync(db, intent.Run, false, token, previous: true) is not { } stageCheckpoint)
            return false;
        // The local verification dispatch appended the terminal checkpoint. The stages retain
        // the preceding checkpoint in their identities. A renewal-carried author retains its original one.
        var carried = stageCheckpoint.Inputs.CarriedBuildAuthor;
        ClarificationEvent? carriedCheckpoint = null;
        EngineeringRunEvidence? carriedAuthor = null;
        if (carried is not null)
        {
            if (!carried.Valid || carried.SourceDigest != binding.Source.Digest ||
                await ReadCheckpointEventByIdAsync(db, intent.Run, carried.Checkpoint, token) is not { } original ||
                await db.ScalarAsync("""
                    SELECT count(*) FROM orchestration.engineering_stage_outputs
                    WHERE run_id=$1 AND job_id=$2 AND stage=$3 AND ordinal=0 AND artifact_ref=$4 AND output_digest=$5
                    """, token, Uuid(intent.Run), Uuid(carried.Job), Small((short)BuildStage.Author),
                    Text(carried.Dispatch.ToString("N")), Text(carried.OutputDigest)) is not 1L)
                return false;
            carriedCheckpoint = original;
            carriedAuthor = await ReadEngineeringRunAsync(db, carried.Job, token);
        }
        // A renewal-carried review or author revision retains its original checkpoint as well.
        // Round 0 has no separate initial review: a carried one is the accepting review itself.
        var initialReview = round == 0 ? null : stageCheckpoint.Inputs.CarriedBuildReview;
        var (carriedReviewCheckpoint, carriedReview) = await ReadCarriedStageAsync(db, intent.Run, initialReview, token);
        var acceptingReview = stageCheckpoint.Inputs.CarriedStage(reviewRole);
        var (acceptingReviewCheckpoint, carriedReviewer) = await ReadCarriedStageAsync(db, intent.Run, acceptingReview, token);
        var finalRevision = round == 0 ? stageCheckpoint.Inputs.CarriedBuildRevision : stageCheckpoint.Inputs.CarriedStage(authorRole);
        var (carriedRevisionCheckpoint, carriedRevision) = await ReadCarriedStageAsync(db, intent.Run, finalRevision, token);
        if (initialReview is not null && carriedReview is null || acceptingReview is not null && carriedReviewer is null ||
            finalRevision is not null && carriedRevision is null)
            return false;
        var author = candidate.Revised
            ? carriedRevision ?? await ReadGeneratedStageAsync(db, intent.Run, stageCheckpoint.Id, authorRole, token)
            : carriedAuthor ?? await ReadGeneratedStageAsync(db, intent.Run, stageCheckpoint.Id, "author", token);
        var adoption = candidate.Revised ? null : await ReadLegacyBuildAuthorAdoptionAsync(db, intent.Run, token);
        EngineeringRunEvidence? predecessor = null;
        ClarificationEvent? predecessorCheckpoint = null;
        if (adoption is not null)
        {
            predecessor = await ReadEngineeringRunAsync(db, adoption.PredecessorRun, token);
            predecessorCheckpoint = await ReadCheckpointEventAsync(db, adoption.PredecessorRun, false, token);
            author = await ReadEngineeringRunAsync(db, adoption.AuthorJob, token);
            if (adoption.SuccessorRun != intent.Run || intent.Supersedes != adoption.PredecessorRun ||
                predecessorCheckpoint?.Inputs.EngineeringIntent?.Source.SourcePolicy != binding.Source.SourcePolicy ||
                predecessorCheckpoint?.Inputs.EngineeringIntent?.Source.Repository != binding.Source.Repository ||
                adoption.SourceDigest != binding.Source.Digest ||
                predecessorCheckpoint?.Inputs.EngineeringIntent?.Intent.Task != intent.Task)
                return false;
        }
        var reviewer = carriedReviewer ?? await ReadGeneratedStageAsync(db, intent.Run, stageCheckpoint.Id, reviewRole, token);
        var coauthor = candidate.CoauthorDispatch.HasValue
            ? await ReadGeneratedStageAsync(db, intent.Run, stageCheckpoint.Id, "coauthor", token) : null;
        EngineeringRunEvidence? initialAuthor = null, initialReviewer = null;
        OperationalReviewEvidence? revisionRequest = null;
        var earlierRounds = ImmutableArray.CreateBuilder<EarlierRevisionRound>();
        if (candidate.Revised)
        {
            initialAuthor = carriedAuthor ?? await ReadGeneratedStageAsync(db, intent.Run, stageCheckpoint.Id, "author", token);
            initialReviewer = carriedReview ?? await ReadGeneratedStageAsync(db, intent.Run, stageCheckpoint.Id, "review", token);
            if (initialReviewer?.Job?.DispatchId is { } initialDispatch)
                revisionRequest = await ReadRevisionRequestAsync(0, initialDispatch);
            for (var number = 1; number < round; number++)
            {
                if (await ReadRoundStageAsync(BuildStageRole.AuthorRevision(number)) is not { Stage: { } roundAuthor } revising ||
                    await ReadRoundStageAsync(BuildStageRole.ReviewRevision(number)) is not
                        { Stage: { Job.DispatchId: { } roundDispatch } roundReviewer } reviewing) return false;
                earlierRounds.Add(new(roundAuthor, revising.Checkpoint, roundReviewer, reviewing.Checkpoint,
                    await ReadRevisionRequestAsync(number, roundDispatch)));
            }
        }
        if (!accepted.MatchesAcceptedImportedSettlements(candidate, stageCheckpoint, author, reviewer, coauthor,
            initialAuthor, initialReviewer, revisionRequest, adoption, predecessor, predecessorCheckpoint, carriedCheckpoint,
            carriedReviewCheckpoint, carriedRevisionCheckpoint, earlierRounds.ToImmutable(), acceptingReviewCheckpoint))
            return false;
        var decision = await ReadReviewDecisionAsync(db, intent, dispatch, token);
        return accepted.MatchesAcceptedImportedReview(binding, reference, candidate, decision);

        // A round continues because its reviewer asked for it, or because the checks failed on the candidate it accepted.
        async Task<OperationalReviewEvidence?> ReadRevisionRequestAsync(int ordinal, Guid review)
        {
            var request = await ReadReviewDecisionAsync(db, intent, review, token);
            return request is { Disposition: "accept" } &&
                await ReadBuildVerificationFailureAsync(db, intent.Run, ordinal, token) is { } failure &&
                failure.ReviewDispatch == review &&
                string.Equals(failure.CandidateDigest, request.CandidateDigest, StringComparison.OrdinalIgnoreCase)
                ? request with { ChecksFailed = true } : request;
        }

        async Task<(ClarificationEvent? Checkpoint, EngineeringRunEvidence? Stage)> ReadRoundStageAsync(string role) =>
            stageCheckpoint.Inputs.CarriedStage(role) is { } carry
                ? await ReadCarriedStageAsync(db, intent.Run, carry, token)
                : (null, await ReadGeneratedStageAsync(db, intent.Run, stageCheckpoint.Id, role, token));
    }

    /// <summary>The original checkpoint and evidence of a carried stage, with its single exact accepted output.</summary>
    private static async Task<(ClarificationEvent? Checkpoint, EngineeringRunEvidence? Stage)> ReadCarriedStageAsync(Session db,
        Guid run, BuildStageCarryover? carried, CancellationToken token)
    {
        if (carried is null || !carried.Valid ||
            await ReadCheckpointEventByIdAsync(db, run, carried.Checkpoint, token) is not { } original ||
            await db.ScalarAsync("""
                SELECT count(*) FROM orchestration.engineering_stage_outputs
                WHERE run_id=$1 AND job_id=$2 AND stage=$3 AND ordinal=$4 AND artifact_ref=$5 AND output_digest=$6
                """, token, Uuid(run), Uuid(carried.Job), Small((short)carried.Stage), Int(carried.Ordinal),
                Text(carried.Dispatch.ToString("N")), Text(carried.OutputDigest)) is not 1L)
            return (null, null);
        return (original, await ReadEngineeringRunAsync(db, carried.Job, token));
    }

    private static async Task<OperationalReviewEvidence?> ReadReviewDecisionAsync(Session db, EngineeringRunIntent intent,
        Guid dispatch, CancellationToken token)
    {
        using var query = db.Command("""
            SELECT candidate_digest,disposition,info,warnings,errors FROM observability.review_observations
            WHERE workspace_id=$1 AND task_id=$2 AND run_id=$3 AND dispatch_id=$4
            """, Uuid(intent.Workspace), Uuid(intent.Task), Uuid(intent.Run), Uuid(dispatch));
        await using var row = await query.ExecuteReaderAsync(token);
        return await row.ReadAsync(token)
            ? new(intent.Workspace, intent.Task, intent.Run, dispatch, row.GetString(0), row.GetString(1),
                row.GetInt16(2), row.GetInt16(3), row.GetInt16(4))
            : null;
    }

    private static async Task<EngineeringRunEvidence> ReadEngineeringRunAsync(Session db, Guid run, CancellationToken ct)
    {
        var job = await ReadAuthorityJobAsync(db, run, ct);
        var current = await ReadCheckpointEventAsync(db, run, false, ct);
        new JobCheckpoint(job, current, null, []).Validate();
        if (job?.DispatchId is not { } dispatch) return new(job, current, false, false, null);
        var held = job.State == ScheduledState.ReconciliationRequired && db.HeldComputationReader is not null
            ? await VerifyHeldComputationAsync(db, await LoadSchedulingAsync(db, ct, [run]), job, ct)
            : null;
        using var command = db.Command("""
            SELECT EXISTS(SELECT FROM accounting.settlement_events
                WHERE job_id=$1 AND terminal_confirmed AND evidence_reference=$2),
                EXISTS(SELECT FROM accounting.settlement_events
                WHERE job_id=$1 AND terminal_confirmed AND lower(evidence_reference) LIKE 'execution:%' AND lower(evidence_reference)<>$2),
                (SELECT evidence_reference FROM accounting.settlement_events
                WHERE job_id=$1 AND terminal_confirmed ORDER BY event_id DESC LIMIT 1)
            """, Uuid(run), Text($"execution:{dispatch:N}"));
        await using var rows = await command.ExecuteReaderAsync(ct);
        if (!await rows.ReadAsync(ct)) throw new InvalidOperationException("Missing settlement projection.");
        return new(job, current, rows.GetBoolean(0), rows.GetBoolean(1), OptionalText(rows, 2)) { HeldComputation = held };
    }

    public async Task<(Guid Dispatch, WorkflowMode Mode)?> ReadAuthorizedOutputAsync(Guid workspace, Guid task, Guid requester,
        Guid run, CancellationToken token) =>
        await ReadAuthorizedOutputEvidenceAsync(workspace, task, requester, run, token) is { } accepted
            ? (accepted.Dispatch, accepted.Mode) : null;

    public Task<EngineeringOutputAuthority?> ReadAuthorizedOutputEvidenceAsync(Guid workspace, Guid task, Guid requester,
        Guid run, CancellationToken token) =>
        ReadEngineeringAsync<EngineeringOutputAuthority?>(async (db, ct) =>
        {
            var source = await ReadAuthoritySourceAsync(db, task, ct);
            if (source is null || source.Registration.Key.Workspace != workspace) return null;
            var members = await ReadSourceMembersAsync(db, workspace, source, requester, ct);
            var now = (DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
                ?? throw new InvalidOperationException("The database clock is unavailable."));
            var result = await ReadEngineeringRunAsync(db, run, ct);
            var intent = result.Current?.Inputs.EngineeringIntent?.Intent;
            var authority = SchedulingTransaction.ResolveBacklogAuthority(workspace, task, requester,
                source, members, new DateTimeOffset(now), intent);
            if (authority is null) return null;
            return result.AuthorizeOutputEvidence(authority);
        }, token);
}
