using System.Collections.Immutable;
using Confluxor.Core.Workflows;
using Confluxor.Core.Observability;

namespace Confluxor.Core.Scheduling;

/// <summary>
/// The settled evidence of one revision round before the accepted round. A checkpoint is present only when an admitted
/// stage renewal carried that stage.
/// </summary>
public sealed record EarlierRevisionRound(EngineeringRunEvidence? Author, ClarificationEvent? AuthorCheckpoint,
    EngineeringRunEvidence? Reviewer, ClarificationEvent? ReviewerCheckpoint, OperationalReviewEvidence? Request);

public sealed record PriorEngineeringStage(Guid Job, string Reference);
public sealed record EngineeringOutputAuthority(Guid Dispatch, WorkflowMode Mode,
    bool RetainsEngineeringOutput, ProviderDispatchBinding? ProviderDispatch);
public sealed record EngineeringRunEvidence(ScheduledJob? Job, ClarificationEvent? Current,
    bool HasExactReceipt, bool HasConflictingReceipt, string? LastTerminalReference)
{
    public PendingMeteredComputation? HeldComputation { get; init; }

    public bool SenderConfirmedNotSent(Guid dispatch) => Job is
        { State: ScheduledState.Completed, TerminalConfirmed: true, DispatchId: { } id } && id == dispatch &&
        !HasExactReceipt && !HasConflictingReceipt && LastTerminalReference == SchedulingTransaction.BuildNotSentReference(dispatch);

    /// <summary>
    /// A request that was sent and whose outcome is unresolved: uncertain, unconfirmed and claimed once, its latest
    /// record the exact dispatch binding, with no receipt and no terminal settlement of any kind. Unlike an attested
    /// non-send it may have had a provider effect, so it keeps its assumed-ceiling accounting.
    /// </summary>
    public bool SentOutcomeUnresolved(Guid dispatch) => Job is
        { State: ScheduledState.ReconciliationRequired, TerminalConfirmed: false, Governed: true, Claims: 1,
            DispatchId: { } id } job && id == dispatch && job.Lease is not null &&
        !HasExactReceipt && !HasConflictingReceipt && LastTerminalReference is null &&
        Current is { Kind: ClarificationEventKind.Dispatched, ProviderDispatch: { } binding } &&
        binding.Job == job.Work.Id && binding.Dispatch == dispatch && binding.LeaseEpoch == job.Lease.Epoch;

    /// <summary>
    /// A request that was answered and confirmed, whose response was larger than its sealed limit: it has no receipt for a
    /// usable output, and its usage is settled.
    /// </summary>
    public bool ConfirmedOutputLimited(Guid dispatch) => Job is
        { State: ScheduledState.Completed, TerminalConfirmed: true, Reason: SchedulingReason.None, Governed: true, Claims: 1,
            DispatchId: { } id } && id == dispatch && !HasExactReceipt && !HasConflictingReceipt &&
        LastTerminalReference == SchedulingTransaction.BuildOutputLimitReference(dispatch);

    public string? AcceptedIntegratedCandidate =>
        Job is { State: ScheduledState.Completed, Reason: SchedulingReason.None, TerminalConfirmed: true, DispatchId: not null } &&
        Current is { Kind: ClarificationEventKind.Dispatched, Inputs.StageGraph: not null, Inputs.EngineeringIntent: not null } &&
        !HasExactReceipt && !HasConflictingReceipt && LastTerminalReference is { Length: 78 } reference &&
        reference.StartsWith("t04-candidate:", StringComparison.Ordinal) && reference[14..].All(char.IsAsciiHexDigit)
            ? reference : null;

    public bool MatchesAcceptedImportedReview(EngineeringIntentExecution binding, string reference,
        EngineeringCandidate candidate, OperationalReviewEvidence? decision) =>
        AcceptedIntegratedCandidate is { } accepted && accepted == reference &&
        Current?.Inputs is { EngineeringIntent: { } registered, StageGraph: { } graph } && registered == binding &&
        binding.Intent is { Imported: true, Mode: WorkflowMode.Build, Policy.SourceKind: "remote-git" } intent &&
        Job?.Work.Id == intent.Run && Job.Work.WorkVersion == intent.TaskRevision && Current.JobId == intent.Run &&
        binding.Source.Valid && graph.Within(binding.MaximumAllowanceUsd) &&
        candidate.Run == intent.Run && candidate.TaskRevision == intent.TaskRevision &&
        candidate.BaseRevisions.Count == 1 &&
        candidate.BaseRevisions.GetValueOrDefault(binding.Source.Repository.ToString("D")) == binding.Source.Digest &&
        candidate.HasSeparateReview() && graph.ParallelAuthors == candidate.CoauthorDispatch.HasValue &&
        decision is { Valid: true, Disposition: "accept" } &&
        (decision.Errors == 0 || intent.Policy.BuildPolicy?.AcceptsOpenErrors(candidate.AcceptedRound) == true) &&
        decision.Workspace == intent.Workspace && decision.Task == intent.Task && decision.Run == intent.Run &&
        decision.Dispatch == candidate.ReviewDispatch && decision.CandidateDigest == candidate.DiffDigest;

    public bool MatchesAcceptedImportedSettlements(EngineeringCandidate candidate, ClarificationEvent stageCheckpoint,
        EngineeringRunEvidence? author, EngineeringRunEvidence? reviewer, EngineeringRunEvidence? coauthor,
        EngineeringRunEvidence? initialAuthor = null, EngineeringRunEvidence? initialReviewer = null,
        OperationalReviewEvidence? revisionRequest = null, LegacyBuildAuthorAdoption? adoption = null,
        EngineeringRunEvidence? predecessor = null, ClarificationEvent? predecessorCheckpoint = null,
        ClarificationEvent? carriedAuthorCheckpoint = null, ClarificationEvent? carriedReviewCheckpoint = null,
        ClarificationEvent? carriedRevisionCheckpoint = null, ImmutableArray<EarlierRevisionRound> earlierRounds = default,
        ClarificationEvent? acceptingReviewCheckpoint = null)
    {
        if (candidate.AcceptedRound is not { } round) return false;
        var authorRole = round == 0 ? "author" : BuildStageRole.AuthorRevision(round);
        var reviewRole = round == 0 ? "review" : BuildStageRole.ReviewRevision(round);
        // A renewal-carried review or author revision is confirmed against the checkpoint it ran under. Only a
        // revised candidate has either: the renewal that carries them precedes the revision or its review.
        // A renewal of the verification itself also carries the accepting review, with every stage before it.
        var acceptingReview = stageCheckpoint.Inputs.CarriedStage(reviewRole);
        var carriedReview = round == 0 ? null : stageCheckpoint.Inputs.CarriedBuildReview;
        var carriedRevision = round == 0 ? stageCheckpoint.Inputs.CarriedBuildRevision : stageCheckpoint.Inputs.CarriedStage(authorRole);
        if (!CarriedStageMatches(carriedReview, carriedReviewCheckpoint, initialReviewer) ||
            !CarriedStageMatches(carriedRevision, carriedRevisionCheckpoint, author) ||
            !CarriedStageMatches(acceptingReview, acceptingReviewCheckpoint, reviewer) ||
            acceptingReview is not null && (adoption is not null || EngineeringStageGraph.Roles(false, round)
                .TakeWhile(role => role != reviewRole).Any(role => role == "author"
                    ? stageCheckpoint.Inputs.CarriedBuildAuthor is null : stageCheckpoint.Inputs.CarriedStage(role) is null)) ||
            (carriedReview is not null || carriedRevision is not null) && (!candidate.Revised || adoption is not null) ||
            carriedRevision is not null && carriedReview is null ||
            round == 0 && stageCheckpoint.Inputs.CarriedBuildRounds is not null ||
            stageCheckpoint.Inputs.CarriedBuildRounds is { } rounds && (rounds.IsDefault || rounds.Any(stage => stage.Ordinal > round)))
            return false;
        var reviewCheckpoint = carriedReview is null ? stageCheckpoint : carriedReviewCheckpoint!;
        var revisionCheckpoint = carriedRevision is null ? stageCheckpoint : carriedRevisionCheckpoint!;

        bool CarriedStageMatches(BuildStageCarryover? carry, ClarificationEvent? original, EngineeringRunEvidence? evidence) =>
            carry is null ? original is null : carry.Valid && original is not null && original.Id == carry.Checkpoint &&
                SchedulingTransaction.CarriedStageCheckpointMatches(stageCheckpoint, original, carry.Role) &&
                evidence?.Job is { } job && job.Work.Id == carry.Job && job.DispatchId == carry.Dispatch;

        // A renewal-carried author is confirmed against the original checkpoint it ran under.
        var carried = stageCheckpoint.Inputs.CarriedBuildAuthor;
        if (carried is not null && (adoption is not null || !carried.Valid || carriedAuthorCheckpoint is null ||
                carriedAuthorCheckpoint.Id != carried.Checkpoint ||
                !SchedulingTransaction.CarriedAuthorCheckpointMatches(stageCheckpoint, carriedAuthorCheckpoint) ||
                (candidate.Revised ? initialAuthor : author)?.Job is not { } carriedJob ||
                carriedJob.Work.Id != carried.Job || carriedJob.DispatchId != carried.Dispatch))
            return false;
        var authorCheckpoint = carried is null ? stageCheckpoint : carriedAuthorCheckpoint!;
        if (AcceptedIntegratedCandidate is null || Job is not { } parent ||
            Current is not { Inputs: { StageGraph: { } graph, EngineeringIntent: { } binding } } checkpoint ||
            stageCheckpoint.JobId != parent.Work.Id || stageCheckpoint.Version >= checkpoint.Version ||
            stageCheckpoint.Kind == ClarificationEventKind.Dispatched ||
            stageCheckpoint.Inputs is not { Definition.Mode: WorkflowMode.Build, StageGraph: { } original } inputs ||
            inputs.EngineeringIntent != binding || inputs.Authority.Scope != checkpoint.Inputs.Authority.Scope ||
            inputs.Authority.Requester != checkpoint.Inputs.Authority.Requester ||
            inputs.EngineeringPolicyDigest != checkpoint.Inputs.EngineeringPolicyDigest ||
            !graph.Within(binding.MaximumAllowanceUsd) || !original.Within(binding.MaximumAllowanceUsd) ||
            graph.QualifiedIntentGrant != original.QualifiedIntentGrant ||
            graph.QualifiedGrantExpiresAt != original.QualifiedGrantExpiresAt ||
            graph.ParallelAuthors != original.ParallelAuthors || !graph.Grants.SequenceEqual(original.Grants) ||
            !candidate.HasSeparateReview() || graph.ParallelAuthors != candidate.CoauthorDispatch.HasValue ||
            !(adoption is not null && !candidate.Revised && adoption.SuccessorRun == parent.Work.Id &&
                adoption.AuthorDispatch == candidate.AuthorDispatch &&
                author?.Job?.Work.Id == adoption.AuthorJob && predecessor?.Job is { } oldParent &&
                predecessorCheckpoint is { } oldStage &&
                author.ConfirmsGeneratedStage(oldParent, oldStage, "author", candidate.AuthorDispatch) ||
              adoption is null && author?.ConfirmsGeneratedStage(parent, candidate.Revised ? revisionCheckpoint : authorCheckpoint,
                  authorRole, candidate.AuthorDispatch) == true) ||
            reviewer?.ConfirmsGeneratedStage(parent, acceptingReviewCheckpoint ?? stageCheckpoint, reviewRole,
                candidate.ReviewDispatch) != true ||
            (graph.ParallelAuthors
                ? coauthor?.ConfirmsGeneratedStage(parent, stageCheckpoint, "coauthor", candidate.CoauthorDispatch) != true
                : coauthor is not null))
            return false;

        if (!candidate.Revised)
            return initialAuthor is null && initialReviewer is null && revisionRequest is null && earlierRounds.IsDefaultOrEmpty;

        var intent = binding.Intent;
        return initialAuthor?.ConfirmsGeneratedStage(parent, authorCheckpoint, "author", carried?.Dispatch) == true &&
            RequestsRevision(revisionRequest) &&
            initialReviewer?.ConfirmsGeneratedStage(parent, reviewCheckpoint, "review", revisionRequest!.Dispatch) == true &&
            (earlierRounds.IsDefault ? 0 : earlierRounds.Length) == round - 1 &&
            Enumerable.Range(1, round - 1).All(number => ConfirmsEarlierRound(number, earlierRounds[number - 1]));

        // Every round before the accepted one keeps its own settled revision, settled review and revision request.
        bool ConfirmsEarlierRound(int number, EarlierRevisionRound earlier)
        {
            var (revising, reviewing) = (BuildStageRole.AuthorRevision(number), BuildStageRole.ReviewRevision(number));
            return CarriedStageMatches(stageCheckpoint.Inputs.CarriedStage(revising), earlier.AuthorCheckpoint, earlier.Author) &&
                CarriedStageMatches(stageCheckpoint.Inputs.CarriedStage(reviewing), earlier.ReviewerCheckpoint, earlier.Reviewer) &&
                earlier.Author?.ConfirmsGeneratedStage(parent, earlier.AuthorCheckpoint ?? stageCheckpoint, revising) == true &&
                RequestsRevision(earlier.Request) &&
                earlier.Reviewer?.ConfirmsGeneratedStage(parent, earlier.ReviewerCheckpoint ?? stageCheckpoint, reviewing,
                    earlier.Request!.Dispatch) == true;
        }

        bool RequestsRevision(OperationalReviewEvidence? request) =>
            request is { Valid: true } &&
            (request.Disposition == "revise" && request.Info + request.Warnings + request.Errors > 0 ||
                request is { Disposition: "accept", ChecksFailed: true }) &&
            request.Workspace == intent.Workspace && request.Task == intent.Task && request.Run == intent.Run &&
            !string.Equals(request.CandidateDigest, candidate.DiffDigest, StringComparison.OrdinalIgnoreCase);
    }

    public bool ConfirmsGeneratedStage(ScheduledJob parent, ClarificationEvent parentCheckpoint, string role,
        Guid? expectedDispatch = null)
    {
        if (HasConflictingReceipt || Job is not { Governed: true, DispatchId: { } dispatch } stage ||
            !(HasExactReceipt && stage is { State: ScheduledState.Completed, Reason: SchedulingReason.None, TerminalConfirmed: true } ||
                HeldComputation is { } held && Current?.ProviderDispatch == held.Dispatch &&
                stage is { State: ScheduledState.ReconciliationRequired, TerminalConfirmed: false } &&
                BuildStageRole.IsAuthor(role) &&
                parentCheckpoint.Inputs.EngineeringIntent?.Intent.Imported == true) ||
            dispatch == Guid.Empty || expectedDispatch is { } expected && dispatch != expected ||
            !SchedulingTransaction.TryGeneratedStage(stage.Work.WorkReference, out var parentId, out var checkpointId, out var stageRole) ||
            parentId != parent.Work.Id || checkpointId != parentCheckpoint.Id || stageRole != role ||
            stage.Work.TaskId != parent.Work.TaskId || stage.Work.ProjectId != parent.Work.ProjectId ||
            stage.Work.WorkVersion != parent.Work.WorkVersion ||
            Current is not { Kind: ClarificationEventKind.Dispatched, Inputs.Definition.Mode: WorkflowMode.Analyze } current ||
            current.Inputs.Definition.Step != role || current.Inputs.Authority.Scope != parentCheckpoint.Inputs.Authority.Scope ||
            current.Inputs.Authority.Requester != parentCheckpoint.Inputs.Authority.Requester)
            return false;

        if (parentCheckpoint.Inputs.StageGraph is not { } graph)
            return stage.Work.ProviderId == parent.Work.ProviderId && role != "coauthor";

        // Older checkpoints may omit model metadata. Any recorded model must match the stage grant.
        return graph.Find(role) is { } grant && grant.Provider == stage.Work.ProviderId &&
            grant.Funding == stage.Work.Funding &&
            (graph.QualifiedIntentGrant is not { } revision ||
                current.Inputs.Definition.DefinitionRevision == EngineeringStageGraph.QualifiedStageRevision(revision, stage.Work.Id, role) &&
                graph.QualifiedGrantExpiresAt > current.RecordedAt &&
                parentCheckpoint.Inputs.EngineeringIntent is { } qualified &&
                SchedulingTransaction.QualifiedStageDispatchMatches(stage, dispatch, qualified, graph, current.ProviderDispatch) &&
                SchedulingTransaction.GeneratedStageReceiptMatches(stage.Work, parentCheckpoint.Inputs, current.Inputs)) &&
            (current.Inputs.ContextReceipt is not { } context || context.Model == grant.Model) &&
            (current.ProviderDispatch is not { } binding || binding.Model == grant.Model);
    }

    public (Guid Dispatch, WorkflowMode Mode)? AuthorizedOutput(StepInputAuthority? currentAuthority)
    {
        var inputs = Current?.Inputs;
        if (currentAuthority is null || inputs?.Authority.Scope != currentAuthority.Scope ||
            inputs.Authority.Requester != currentAuthority.Requester || inputs.EngineeringPolicyDigest is null ||
            inputs.Definition?.Mode is not (WorkflowMode.Assist or WorkflowMode.Analyze) ||
            Job is not { Governed: true, State: ScheduledState.Completed, TerminalConfirmed: true, DispatchId: { } dispatch } ||
            Job.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal) ||
            HasConflictingReceipt || LastTerminalReference is not { } reference ||
            !reference.StartsWith("execution:", StringComparison.Ordinal) ||
            !Guid.TryParseExact(reference.AsSpan(10), "N", out var recorded) || recorded != dispatch) return null;
        return (dispatch, inputs.Definition.Mode);
    }

    public EngineeringOutputAuthority? AuthorizeOutputEvidence(StepInputAuthority? currentAuthority) =>
        AuthorizedOutput(currentAuthority) is { } accepted
            ? new(accepted.Dispatch, accepted.Mode, Current!.RetainsEngineeringOutput, Current.ProviderDispatch)
            : null;

    public static EngineeringRunEvidence FromSnapshot(SchedulingSnapshot snapshot, Guid run)
    {
        var job = snapshot.Jobs.SingleOrDefault(j => j.Work.Id == run);
        var checkpoint = snapshot.Clarifications.LastOrDefault(c => c.JobId == run);
        return FromRecords(job, checkpoint, snapshot.Settlements.Where(s => s.Evidence.JobId == run));
    }

    internal static EngineeringRunEvidence FromRecords(ScheduledJob? job, ClarificationEvent? checkpoint,
        IEnumerable<RecordedSettlement> settlements)
    {
        new JobCheckpoint(job, checkpoint, null, []).Validate();
        var terminal = settlements.Where(s => s.Evidence.TerminalConfirmed)
            .OrderBy(s => s.Evidence.Id).Select(s => s.Evidence.EvidenceReference).ToArray();
        var exact = job?.DispatchId is { } dispatch ? $"execution:{dispatch:N}" : null;
        return new(job, checkpoint, terminal.Contains(exact), terminal.Any(r =>
            r.StartsWith("execution:", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(r, exact, StringComparison.OrdinalIgnoreCase)), terminal.LastOrDefault());
    }
}

public interface IEngineeringSchedulingReads
{
    Task<PriorEngineeringStage?> ReadPriorStageAsync(string referencePrefix, CancellationToken token);

    /// <summary>The latest attempt of one stage role of a run, under any of the run's checkpoints.</summary>
    Task<Guid?> ReadLatestStageAttemptAsync(Guid run, string role, CancellationToken token) => Task.FromResult<Guid?>(null);

    Task<EngineeringRunEvidence> ReadEngineeringRunAsync(Guid run, CancellationToken token);
    Task<(Guid Dispatch, WorkflowMode Mode)?> ReadAuthorizedOutputAsync(Guid workspace, Guid task, Guid requester,
        Guid run, CancellationToken token);

    Task<bool> HasAcceptedImportedReviewAsync(EngineeringIntentExecution binding, string reference,
        EngineeringCandidate candidate, CancellationToken token) => Task.FromResult(false);

    /// <summary>The exact recorded checkpoint of a job, current or historical.</summary>
    Task<ClarificationEvent?> ReadEngineeringCheckpointAsync(Guid job, Guid checkpoint, CancellationToken token) =>
        Task.FromResult<ClarificationEvent?>(null);

    async Task<EngineeringOutputAuthority?> ReadAuthorizedOutputEvidenceAsync(Guid workspace, Guid task, Guid requester,
        Guid run, CancellationToken token) =>
        await ReadAuthorizedOutputAsync(workspace, task, requester, run, token) is { } accepted
            ? new(accepted.Dispatch, accepted.Mode, false, null) : null;
}

public sealed partial class DurableScheduling
{
    internal async Task<PriorEngineeringStage?> ReadPriorStageAsync(string prefix, CancellationToken token)
    {
        if (storage is IEngineeringSchedulingReads reads) return await reads.ReadPriorStageAsync(prefix, token);
        var snapshot = await storage.ReadAsync(token);
        var candidates = snapshot.Jobs.Where(job => job.Work.WorkReference.StartsWith(prefix, StringComparison.Ordinal))
            .Select(job => (Job: job, Evidence: EngineeringRunEvidence.FromSnapshot(snapshot, job.Work.Id)))
            .OrderByDescending(stage => snapshot.AcceptedBuildStageJobs.Contains(stage.Job.Work.Id))
            .ThenByDescending(stage => stage.Job is { State: ScheduledState.Completed, TerminalConfirmed: true,
                Reason: SchedulingReason.None, DispatchId: { } dispatch } && !stage.Evidence.SenderConfirmedNotSent(dispatch))
            .ThenByDescending(stage => stage.Evidence.Current?.Inputs.BuildAttempt?.Number)
            .Take(2).ToArray();
        if (candidates.Length == 0) return null;
        var first = candidates[0];
        if (candidates.Length == 2 && (first.Evidence.Current?.Inputs.BuildAttempt is not { } latest ||
            candidates[1].Evidence.Current?.Inputs.BuildAttempt is not { } earlier || latest.StepKey != earlier.StepKey ||
            latest.Number == earlier.Number || first.Job.Work.WorkReference != candidates[1].Job.Work.WorkReference))
            throw new InvalidOperationException("Ambiguous generated stage identity.");
        return new(first.Job.Work.Id, first.Job.Work.WorkReference);
    }

    internal async Task<Guid?> ReadLatestStageAttemptAsync(Guid run, string role, CancellationToken token)
    {
        if (storage is IEngineeringSchedulingReads reads) return await reads.ReadLatestStageAttemptAsync(run, role, token);
        var snapshot = await storage.ReadAsync(token);
        return snapshot.Jobs.Where(job => SchedulingTransaction.TryGeneratedStage(job.Work.WorkReference, out var parent, out _,
                out var stageRole) && parent == run && stageRole == role)
            .OrderByDescending(job => EngineeringRunEvidence.FromSnapshot(snapshot, job.Work.Id).Current?.Inputs.BuildAttempt?.Number)
            .Select(job => (Guid?)job.Work.Id).FirstOrDefault();
    }

    internal async Task<ClarificationEvent?> ReadEngineeringCheckpointAsync(Guid job, Guid checkpoint, CancellationToken token) =>
        storage is IEngineeringSchedulingReads reads ? await reads.ReadEngineeringCheckpointAsync(job, checkpoint, token) :
            (await storage.ReadAsync(token)).Clarifications.FirstOrDefault(entry => entry.JobId == job && entry.Id == checkpoint);

    internal async Task<EngineeringRunEvidence> ReadEngineeringRunAsync(Guid run, CancellationToken token) =>
        storage is IEngineeringSchedulingReads reads ? await reads.ReadEngineeringRunAsync(run, token) :
            EngineeringRunEvidence.FromSnapshot(await storage.ReadAsync(token), run);

    internal Task<EngineeringOutputAuthority?> ReadAuthorizedOutputEvidenceAsync(Guid workspace, Guid task, Guid requester,
        Guid run, CancellationToken token) =>
        storage is IEngineeringSchedulingReads reads ? reads.ReadAuthorizedOutputEvidenceAsync(workspace, task, requester, run, token) :
            storage.TransactAsync(tx => EngineeringRunEvidence.FromSnapshot(tx.Snapshot, run)
                .AuthorizeOutputEvidence(tx.ResolveBacklogAuthority(workspace, task, requester)), token);
}
