using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Confluxor.Core.Workflows;
using Confluxor.Core.Context;

namespace Confluxor.Core.Scheduling;

/// <summary>Immutable checkpoint identifier and trusted prerequisite material for a single work version.</summary>
public sealed record ScheduledStepInputs(StepInputDefinition? Definition, StepInputAuthority Authority,
    string Checkpoint, ImmutableArray<StepInputEvidence> Evidence)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ExecutionContextReceipt? ContextReceipt { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequireWorkspaceFundingAllowance { get; init; }

    public MemberUsageQuote? UsageQuote { get; init; }

    public long? MembershipRevision { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RoutingDecision? RoutingEvidence { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? FallbackFrom { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EngineeringConcurrency? Capacity { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EngineeringStageGraph? StageGraph { get; init; }

    public string? EngineeringPolicyDigest { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EngineeringIntentExecution? EngineeringIntent { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BuildStageAttempt? BuildAttempt { get; init; }

    // Written only by an admitted review renewal; absent from every other checkpoint.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BuildAuthorCarryover? CarriedBuildAuthor { get; init; }

    // Written only by an admitted stage renewal that carries the accepted review (and author revision).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BuildStageCarryover? CarriedBuildReview { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BuildStageCarryover? CarriedBuildRevision { get; init; }

    // Written only by an admitted stage renewal after the first revision round: the accepted stages that follow
    // the first author revision, in execution order.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<BuildStageCarryover>? CarriedBuildRounds { get; init; }

    // Written only by an admitted stage renewal: the sent, unresolved attempt whose explicit retry it prepared.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? RenewedUncertainDispatch { get; init; }

    // Written only by an admitted stage renewal that retires a confirmed output-limited attempt, and kept by every later
    // renewal of the run: at most one per stage round, in the order they were retired.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<RetiredBuildStage>? RetiredBuildStages { get; init; }

    /// <summary>The retired output-limited attempt of a stage round, if any.</summary>
    public RetiredBuildStage? RetiredStage(string role) =>
        RetiredBuildStages is { IsDefault: false } retired ? retired.FirstOrDefault(stage => stage.Role == role) : null;

    /// <summary>The attempt that the renewal with this operation named, whether unresolved or retired.</summary>
    public Guid? DispatchNamedBy(Guid operation) => RenewedUncertainDispatch ??
        (RetiredBuildStages is { IsDefault: false } retired
            ? retired.FirstOrDefault(stage => stage.Operation == operation)?.Dispatch : null);

    /// <summary>
    /// Whether a stage's request states the response limit, and lets a reviser answer with replacements. Every revision
    /// round of a run sealed with compact revisions does, and so does an author that continues a rejected run. In another run only stages at or after the first retired attempt
    /// do: nothing after that attempt was registered when it was retired, and every earlier stage precedes it, so no input
    /// that was already registered changes.
    /// </summary>
    public bool StatesResponseLimit(string role) => BuildStageRole.TryParse(role, out var stage, out var ordinal) &&
        (CompactRevisions && (ordinal > 0 || stage == BuildStage.Author && ContinuesPredecessor) || RetiredBuildStages is { IsDefault: false } retired &&
            retired.Any(item => item.Valid && (item.Ordinal, (int)item.Stage).CompareTo((ordinal, (int)stage)) <= 0));

    /// <summary>Whether the run was sealed with compact revisions.</summary>
    [JsonIgnore]
    public bool CompactRevisions => EngineeringIntent?.Intent.Policy.BuildPolicy?.CompactRevisions == true;

    /// <summary>Whether the run's author starts from the rejected run that it supersedes.</summary>
    [JsonIgnore]
    public bool ContinuesPredecessor => EngineeringIntent?.Intent.Policy.BuildPolicy?.ContinuePredecessor == true;

    /// <summary>Whether revisers and reviewers receive the findings of the earlier reviews.</summary>
    [JsonIgnore]
    public bool StatesReviewHistory => EngineeringIntent?.Intent.Policy.BuildPolicy?.ReviewHistory == true;

    /// <summary>Whether the required checks run on every candidate before its review.</summary>
    [JsonIgnore]
    public bool ChecksCandidates => EngineeringIntent?.Intent.Policy.BuildPolicy?.CandidateChecks == true;

    /// <summary>Whether authors and reviewers receive the read-only text around every writable excerpt.</summary>
    [JsonIgnore]
    public bool StatesExcerptContext => EngineeringIntent?.Intent.Policy.BuildPolicy?.ExcerptContext == true;

    /// <summary>Whether a review without an error accepts a candidate whose checks passed.</summary>
    [JsonIgnore]
    public bool WarningsDoNotBlock => EngineeringIntent?.Intent.Policy.BuildPolicy?.WarningsDoNotBlock == true;

    /// <summary>The renewal-carried accepted stage for a role after the initial author, if any.</summary>
    public BuildStageCarryover? CarriedStage(string role) => role switch
    {
        "review" => CarriedBuildReview,
        "author-revision" => CarriedBuildRevision,
        _ => CarriedBuildRounds is { IsDefault: false } rounds ? rounds.FirstOrDefault(stage => stage.Role == role) : null
    };

    public StepInputEvaluation Evaluate(WorkflowBoundary boundary, DateTimeOffset now) =>
        StepInputGate.Evaluate(Definition, Authority,
            new(Definition?.DefinitionRevision ?? "", Definition?.Step ?? "", Definition?.Mode ?? WorkflowMode.Analyze, boundary),
            Evidence.IsDefault ? [] : Evidence, now);
}

/// <summary>
/// A completed author whose independent review was never dispatched, carried by an admitted review renewal.
/// </summary>
/// <remarks>
/// The renewal store writes this only after proving, inside the renewal transaction, that the author is the run's single
/// terminal-confirmed, exactly received and accepted author attempt, that every other stage attempt was attested as never
/// sent, and that nothing remains held. The author keeps its original checkpoint, dispatch, receipt, output and accounting;
/// later stages confirm it against that original checkpoint and never dispatch it again.
/// <see cref="ReviewEvidence"/> is optional evidence recorded by the authenticated operator for the reviewers, such as the
/// output of the configured checks run against this author output. It is bounded, credential-scanned and digested.
/// </remarks>
public sealed record BuildAuthorCarryover(int Version, Guid Checkpoint, Guid Job, Guid Dispatch, string OutputDigest,
    string SourceDigest)
{
    public const int MaximumReviewEvidenceBytes = 4096;
    private static readonly System.Text.UTF8Encoding StrictUtf8 = new(false, true);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReviewEvidence { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReviewEvidenceSha256 { get; init; }

    [JsonIgnore]
    public bool Valid => Version == 1 && Checkpoint != Guid.Empty && Job != Guid.Empty && Dispatch != Guid.Empty &&
        LowerHex(OutputDigest) && LowerHex(SourceDigest) &&
        (ReviewEvidence is null ? ReviewEvidenceSha256 is null :
            AcceptsReviewEvidence(ReviewEvidence) && ReviewEvidenceSha256 == Sha256(ReviewEvidence));

    public BuildAuthorCarryover WithReviewEvidence(string? evidence) => evidence is null
        ? this with { ReviewEvidence = null, ReviewEvidenceSha256 = null }
        : this with { ReviewEvidence = evidence, ReviewEvidenceSha256 = Sha256(evidence) };

    /// <summary>Non-empty strict UTF-8 text of at most 4096 bytes, without NUL or credentials.</summary>
    public static bool AcceptsReviewEvidence(string? evidence)
    {
        if (string.IsNullOrWhiteSpace(evidence) || evidence.Contains('\0') || evidence.Length > MaximumReviewEvidenceBytes) return false;
        try
        {
            return StrictUtf8.GetByteCount(evidence) <= MaximumReviewEvidenceBytes && !ContextDisclosure.ContainsCredential(evidence);
        }
        catch (System.Text.EncoderFallbackException) { return false; }
    }

    public static string Sha256(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(StrictUtf8.GetBytes(text)));

    private static bool LowerHex(string? value) => value is { Length: 64 } && value.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');
}

/// <summary>
/// An accepted review or revision stage carried by an admitted stage renewal to the renewed checkpoint.
/// </summary>
/// <remarks>
/// The renewal store writes this only after proving, inside the renewal transaction, that the stage is the run's single
/// terminal-confirmed, exactly received attempt of its step with the recorded accepted output, and that it ran under
/// <see cref="Checkpoint"/>, an earlier checkpoint of the same run with the same intent, source, grant identity and grants.
/// Later stages and publication confirm it against that checkpoint; it is never registered or dispatched again.
/// </remarks>
public sealed record BuildStageCarryover(int Version, string Role, Guid Checkpoint, Guid Job, Guid Dispatch, string OutputDigest)
{
    [JsonIgnore]
    public bool Valid => Version == 1 && Role != "author" && BuildStageRole.TryParse(Role, out _, out _) && Checkpoint != Guid.Empty &&
        Job != Guid.Empty && Dispatch != Guid.Empty &&
        OutputDigest is { Length: 64 } && OutputDigest.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    [JsonIgnore]
    public BuildStage Stage => BuildStageRole.TryParse(Role, out var stage, out _) ? stage : default;

    [JsonIgnore]
    public int Ordinal => BuildStageRole.TryParse(Role, out _, out var ordinal) ? ordinal : 0;
}

/// <summary>
/// A stage attempt whose response was confirmed larger than its sealed limit, retired by an admitted stage renewal.
/// </summary>
/// <remarks>
/// The renewal store writes this only after proving, inside the renewal transaction, that the attempt is the stage's
/// latest, ran under <see cref="Checkpoint"/>, is confirmed and terminally settled for exactly that reason, holds nothing
/// and has no accepted output. The attempt keeps its history and its settled usage. Its stage round may then be
/// registered once more, as the next attempt.
/// </remarks>
public sealed record RetiredBuildStage(int Version, string Role, Guid Checkpoint, Guid Job, Guid Dispatch, int Attempt,
    Guid Operation)
{
    [JsonIgnore]
    public bool Valid => Version == 1 && BuildStageRole.TryParse(Role, out _, out _) && Checkpoint != Guid.Empty &&
        Job != Guid.Empty && Dispatch != Guid.Empty && Attempt > 0 && Operation != Guid.Empty;

    [JsonIgnore]
    public BuildStage Stage => BuildStageRole.TryParse(Role, out var stage, out _) ? stage : default;

    [JsonIgnore]
    public int Ordinal => BuildStageRole.TryParse(Role, out _, out var ordinal) ? ordinal : 0;
}

public enum ClarificationEventKind { Opened, FollowUp, Assigned, Answered, Cancelled, Registered, Superseded, Dispatched, AuthorityRenewed }

/// <summary>Append-only question history. Opened and FollowUp records are notification outbox entries.</summary>
public sealed record ClarificationEvent(Guid Id, Guid JobId, long Version, ClarificationEventKind Kind,
    DateTimeOffset RecordedAt, Guid? Actor, ScheduledStepInputs Inputs, ImmutableArray<StepInputGap> Gaps, string? ReplacementRevision = null)
{
    // Captured only by the engine at registered admission. Historical entries deserialize with no trace link.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? AdmissionTraceParent { get; init; }

    private ProviderDispatchBinding? dispatch;
    private bool personalSubscription;

    [JsonIgnore]
    public ProviderDispatchBinding? ProviderDispatch
    {
        get => personalSubscription && dispatch is { } binding
            ? binding with { PersonalProviderManagedSubscription = true }
            : dispatch;
        init
        {
            personalSubscription = value?.PersonalProviderManagedSubscription == true;
            dispatch = WithoutPersonalPolicy(value);
        }
    }

    // The scoped PostgreSQL reader compares ProviderDispatch against its exact
    // legacy fields. The enclosing checkpoint carries the additional policy.
    [JsonPropertyName("ProviderDispatch")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProviderDispatchBinding? StoredProviderDispatch
    {
        get => dispatch;
        init
        {
            dispatch = WithoutPersonalPolicy(value);
            personalSubscription |= value?.PersonalProviderManagedSubscription == true;
        }
    }

    [JsonPropertyName("PersonalProviderManagedSubscription")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool StoredPersonalSubscription
    {
        get => personalSubscription;
        init => personalSubscription |= value;
    }

    private static ProviderDispatchBinding? WithoutPersonalPolicy(ProviderDispatchBinding? binding) =>
        binding is { PersonalProviderManagedSubscription: true }
            ? binding with { PersonalProviderManagedSubscription = false }
            : binding;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RetainsEngineeringOutput { get; init; }
}

public sealed partial class SchedulingTransaction
{
    private readonly List<ClarificationEvent> clarifications;

    internal void RegisterPrerequisites(ScheduledJob job, ScheduledStepInputs inputs) =>
        Record(job, ClarificationEventKind.Registered, inputs.Authority.Requester,
            inputs with
            {
                RequireWorkspaceFundingAllowance = inputs.MembershipRevision.HasValue && ProviderCostKind(job.Work.Funding).HasValue,
                Evidence = inputs.Evidence.Where(item => item.Provenance.Origin != ContextOrigin.OwnerDecision).ToImmutableArray()
            }, []);

    internal SchedulingResult DispatchGoverned(ScheduledJob leased, Guid dispatchId, ScheduledStepInputs inputs,
        ProviderDispatchBinding? provider = null, bool integratedVerification = false, bool retainsEngineeringOutput = false)
    {
        if (leased.Lease is not { } lease)
            return new(SchedulingStatus.Conflict, SchedulingReason.StaleLease);
        if (!integratedVerification && inputs.EngineeringIntent is { } intent && !intent.MatchesReceipt(inputs.ContextReceipt))
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        if (jobs.TryGetValue(lease.JobId, out var existing) && existing.Governed &&
            existing.Lease == lease && existing.DispatchId == dispatchId)
            return new(SchedulingStatus.AlreadyApplied, SchedulingReason.Replay, existing);
        if (CheckLease(lease, out _) is { } failure) return failure;
        if (TryGeneratedStage(leased.Work.WorkReference, out var parent, out _, out _) &&
            clarifications.LastOrDefault(item => item.JobId == parent) is { } stageParent)
        {
            if (!GeneratedStageReceiptMatches(leased.Work, stageParent.Inputs, inputs))
                return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
            if (stageParent.Inputs.StageGraph is { QualifiedIntentGrant: not null } graph &&
                stageParent.Inputs.EngineeringIntent is { } qualified)
            {
                var imported = qualified.Intent;
                if (leased.Work.Funding == ExecutionFunding.Local)
                    provider ??= new(imported.Workspace, imported.Principal, lease.JobId, dispatchId, lease.Epoch,
                    qualified.Route.ProviderId, qualified.Route.Model, leased.Work.Funding, qualified.RouteVersion,
                    null, imported.TaskRevision, "");
                // Commit only the stable route the parent admitted. The sender authority applies the
                // same equality, so a mismatch is refused here instead of at the dedicated sender.
                if (!QualifiedStageDispatchMatches(leased, dispatchId, qualified, graph, provider) ||
                    provider is not null && provider.StableBuildRoute != qualified.StableRouteVersion)
                    return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
            }
        }
        if (!GeneratedParentAllows(leased) || !GeneratedStagePrerequisitesSettled(leased.Work.WorkReference))
            return Defer(lease, null) with { Status = SchedulingStatus.Denied, Reason = SchedulingReason.PolicyDenied };
        if (leased.Claims > 1)
        {
            var retry = CheckPrerequisites(leased.Work.Id, leased.Version, inputs, WorkflowBoundary.Retry);
            if (retry.Status != SchedulingStatus.Applied) return retry;
        }
        var check = CheckPrerequisites(leased.Work.Id, leased.Version, inputs, WorkflowBoundary.Dispatch);
        if (check.Status != SchedulingStatus.Applied) return check;
        if (provider is not null &&
            (provider.Job != lease.JobId || provider.Dispatch != dispatchId || provider.LeaseEpoch != lease.Epoch ||
             provider.Provider != leased.Work.ProviderId || provider.Funding != leased.Work.Funding ||
             provider.WorkRevision != leased.Work.WorkVersion || provider.Principal != inputs.Authority.Requester ||
             !Guid.TryParseExact(inputs.Authority.Scope.Workspace, "D", out var workspace) || provider.Workspace != workspace ||
             provider.Qualification is not { Length: > 0 and <= 256 } || provider.Model is not { Length: > 0 and <= 256 }))
            return new(SchedulingStatus.Conflict, SchedulingReason.PolicyDenied);
        var result = Dispatch(lease, dispatchId, true);
        if (result.Status == SchedulingStatus.Applied)
        {
            var checkpoint = clarifications.Last(item => item.JobId == leased.Work.Id);
            var current = CurrentInputs(checkpoint, inputs);
            var evaluation = current.Evaluate(WorkflowBoundary.Dispatch, now);
            Record(result.Job!, ClarificationEventKind.Dispatched, null, current with { Evidence = evaluation.Citations }, []);
            if (provider is not null)
                clarifications[^1] = clarifications[^1] with
                {
                    ProviderDispatch = provider with { ReservationDigest = ReservationDigest(lease) },
                    RetainsEngineeringOutput = retainsEngineeringOutput
                };
        }
        return result;
    }

    public SchedulingResult CheckPrerequisites(Guid jobId, long version, ScheduledStepInputs inputs,
        WorkflowBoundary boundary)
    {
        if (!jobs.TryGetValue(jobId, out var job)) return new(SchedulingStatus.NotFound);
        if (job.State == ScheduledState.AwaitingClarification && CurrentQuestion(jobId) is { } open &&
            open.Inputs.Authority.Scope == inputs.Authority.Scope && open.Inputs.Definition?.Step == inputs.Definition?.Step)
            return BacklogAllows(open.Inputs.Authority)
                ? new(SchedulingStatus.AlreadyApplied, SchedulingReason.Replay, job)
                : new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        if (!job.Governed || job.Version != version || job.State is not (ScheduledState.Queued or ScheduledState.Leased) ||
            job.DispatchId is not null || !MatchesScope(job.Work, inputs) ||
            (job.Lease is { } lease && CheckLease(lease, out _) is not null))
            return new(SchedulingStatus.Conflict, SchedulingReason.PolicyDenied, job);
        var registered = clarifications.LastOrDefault(item => item.JobId == jobId);
        if (registered is null || registered.Inputs.Authority.Scope != inputs.Authority.Scope ||
            !SameDefinition(registered.Inputs.Definition, inputs.Definition) ||
            registered.Inputs.Checkpoint != inputs.Checkpoint ||
            registered.Inputs.EngineeringPolicyDigest != inputs.EngineeringPolicyDigest ||
            registered.Inputs.EngineeringIntent != inputs.EngineeringIntent)
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied, job);
        var current = CurrentInputs(registered, inputs);
        var verificationOnly = IsIndependentBuildVerification(job, current);
        if (!MembershipAllows(current, admittedSource: verificationOnly) || !verificationOnly && !ProviderPolicyAllows(job.Work, current))
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        var evaluation = current.Evaluate(boundary, now);
        if (evaluation.Covered) return new(SchedulingStatus.Applied, Job: job);

        ReleaseBeforeDispatch(job);
        var paused = Save(job with { State = ScheduledState.AwaitingClarification, EligibleAt = null,
            Lease = null, LeaseExpiresAt = null, Reason = SchedulingReason.PolicyDeferred, Version = job.Version + 1 },
            SchedulingStatus.Deferred);
        Record(paused.Job!, ClarificationEventKind.Opened, null, current, evaluation.Gaps);
        return paused;
    }

    public bool MayRunBuildChecks(ScheduledJob expected)
    {
        if (expected.Lease is not { } lease || CheckLease(lease, out var job) is not null ||
            job is not { State: ScheduledState.Leased, Governed: true } ||
            job.Version != expected.Version || job.Work.Funding != ExecutionFunding.Local ||
            !CreditAllowsDispatch(job) ||
            clarifications.LastOrDefault(item => item.JobId == job.Work.Id)?.Inputs is not
                { Definition.Mode: WorkflowMode.Build, EngineeringPolicyDigest: not null } inputs)
            return false;
        var verificationOnly = IsIndependentBuildVerification(job, inputs);
        if (!MembershipAllows(job, admittedSource: verificationOnly) || !verificationOnly && !CreditFor(job).Required) return false;
        return inputs.Evaluate(WorkflowBoundary.Dispatch, now).Covered &&
            (job.Claims == 1 || inputs.Evaluate(WorkflowBoundary.Retry, now).Covered);
    }

    internal SchedulingResult AcceptBuildCandidate(ScheduledJob job, string reference, bool verifiedStages = false)
    {
        if (!MayRunBuildChecks(job))
            return new(SchedulingStatus.Denied, SchedulingReason.StaleLease);
        var inputs = clarifications.Last(item => item.JobId == job.Work.Id).Inputs;
        var integrated = inputs.EngineeringIntent is not null && inputs.StageGraph is not null;
        if (integrated && !verifiedStages)
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        var dispatch = DispatchGoverned(job, Guid.NewGuid(), inputs,
            integratedVerification: integrated);
        if (dispatch.Status != SchedulingStatus.Applied) return dispatch;

        // This attempt ran local checks only. It did not acquire an inference provider.
        var observed = reservations.Values.Where(row => row.JobId == job.Work.Id && row.Epoch == job.Lease!.Epoch)
            .Select(row => accounts[row.AccountId].Definition.Resource)
            .Where(resource => !Occupancy(resource.Kind)).Distinct()
            .Select(resource => new ResourceObservation(resource, 0)).ToImmutableArray();
        return Settle(job.Lease!, new(Guid.NewGuid(), job.Work.Id, true, observed, reference));
    }

    internal SchedulingResult CancelEngineering(Guid workspace, Guid task, Guid principal, Guid run)
    {
        var checkpoint = clarifications.LastOrDefault(item => item.JobId == run);
        if (checkpoint?.Inputs is not { EngineeringPolicyDigest: not null } inputs ||
            inputs.Authority.Requester != principal ||
            inputs.EngineeringIntent is not null && !MembershipAllows(inputs) ||
            !MatchesEngineeringTask(workspace, task, principal, run, inputs))
            return new(SchedulingStatus.NotFound);
        if (jobs.TryGetValue(run, out var requested) && requested.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal))
            return new(SchedulingStatus.NotFound);
        var result = Cancel(run);
        if (result.Status == SchedulingStatus.Applied)
        {
            var prefix = $"v02-stage:{run:N}:";
            foreach (var child in jobs.Values.Where(j => j.Work.WorkReference.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
                if (child.State is ScheduledState.Queued or ScheduledState.Leased or ScheduledState.Deferred or ScheduledState.Dispatching)
                    Cancel(child.Work.Id);
        }
        return result;
    }

    // An approval consumer must bind to the exact returned job version and input scope.
    // This preflight conveys prerequisite coverage only.
    public bool CanPreparePublication(Guid jobId, long version, ScheduledStepInputs inputs, Guid actor)
    {
        var current = clarifications.LastOrDefault(item => item.JobId == jobId);
        if (!jobs.TryGetValue(jobId, out var job) || !job.Governed || job.State != ScheduledState.Completed ||
            job.Version != version || current is not { Kind: ClarificationEventKind.Dispatched } ||
            current.Inputs.EngineeringPolicyDigest is not null ||
            !MembershipAllows(current.Inputs) || !MayActInWorkspace(inputs.Authority.Scope.Workspace, actor) ||
            !current.Inputs.Authority.MayAnswer(inputs.Authority.Scope, actor) ||
            !SameDefinition(current.Inputs.Definition, inputs.Definition) || current.Inputs.Checkpoint != inputs.Checkpoint)
            return false;
        var evaluation = CurrentInputs(current, inputs).Evaluate(WorkflowBoundary.PreparePublication, now);
        return evaluation.Covered && EvidencedBy(current.Inputs.Evidence).SetEquals(EvidencedBy(evaluation.Citations));
    }

    public SchedulingResult Supersede(Guid jobId, long version, StepInputScope scope, Guid actor, string replacementRevision)
    {
        var current = clarifications.LastOrDefault(item => item.JobId == jobId);
        if (!jobs.TryGetValue(jobId, out var job) || current is null ||
            !MayActInWorkspace(scope.Workspace, actor) || !current.Inputs.Authority.MayAnswer(scope, actor) ||
            !BacklogAllows(current.Inputs.Authority) ||
            string.IsNullOrWhiteSpace(replacementRevision) || replacementRevision.Length > 256 || replacementRevision == scope.Revision)
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        if (current.Kind == ClarificationEventKind.Superseded || job.Version != version ||
            job.State is ScheduledState.Cancelled or ScheduledState.Rejected)
            return new(SchedulingStatus.Conflict, Job: job);
        // Preserve settled outcomes. A revised input invalidates the old publication preflight.
        var result = job.State == ScheduledState.Completed
            ? Save(job with { Version = job.Version + 1 }, SchedulingStatus.Applied)
            : Cancel(jobId, recordClarification: false);
        if (result.Status == SchedulingStatus.Applied)
            clarifications.Add(new(Guid.NewGuid(), jobId, result.Job!.Version, ClarificationEventKind.Superseded,
                now, actor, current.Inputs, [], replacementRevision));
        return result;
    }

    public ClarificationEvent? ReadQuestion(Guid jobId, StepInputScope scope, Guid actor) =>
        MayActInWorkspace(scope.Workspace, actor) && CurrentQuestion(jobId) is { } question &&
            BacklogAllows(question.Inputs.Authority) && question.Inputs.Authority.MayAnswer(scope, actor) ? question : null;

    public SchedulingResult AnswerQuestion(Guid jobId, long version, StepInputScope scope, Guid actor,
        IReadOnlyDictionary<string, string> answers)
    {
        if (!jobs.TryGetValue(jobId, out var job) || ReadQuestion(jobId, scope, actor) is not { } question)
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        if (job.Version != version || job.State != ScheduledState.AwaitingClarification)
            return new(SchedulingStatus.Conflict, Job: job);

        if (answers.Count > question.Gaps.Length || answers.Any(pair => pair.Value is null ||
                pair.Value.Length > 256 || !question.Gaps.Any(gap => gap.Key == pair.Key)))
            return new(SchedulingStatus.Denied, SchedulingReason.InvalidInput, job);
        var definition = question.Inputs.Definition;
        var evidence = question.Inputs.Evidence.Where(item =>
            item.Provenance.Origin != ContextOrigin.OwnerDecision || !answers.ContainsKey(item.Key)).ToImmutableArray();
        foreach (var pair in answers)
        {
            if (definition is null || definition.Requirements.IsDefaultOrEmpty ||
                !definition.Requirements.Any(rule => rule.Key == pair.Key &&
                    rule.AcceptedValues.Contains(pair.Value, StringComparer.Ordinal) &&
                    rule.AcceptedSources.Contains(new(ContextOrigin.OwnerDecision, "question-answer"))))
                continue;
            evidence = evidence.Add(new(scope, pair.Key, pair.Value,
                new(ContextOrigin.OwnerDecision, "question-answer", now, question.Id.ToString("N"))));
        }
        var inputs = question.Inputs with { Evidence = evidence };
        var evaluation = inputs.Evaluate(WorkflowBoundary.Resume, now);
        if (evaluation.Covered && !MembershipAllows(inputs))
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        if (evaluation.Covered)
        {
            // Use the same B admission rules without creating a live lease or holds.
            var probe = new SchedulingTransaction(Snapshot, now);
            probe.jobs[jobId] = job with { State = ScheduledState.Queued, EligibleAt = now };
            var capacity = probe.Acquire(jobId, "clarification-admission", Guid.NewGuid(), TimeSpan.FromMinutes(1));
            if (capacity.Status != SchedulingStatus.Applied)
            {
                var held = Save(job with { Version = job.Version + 1, Reason = capacity.Reason }, SchedulingStatus.Deferred);
                Record(held.Job!, ClarificationEventKind.FollowUp, actor, inputs,
                    [new("budget", "When will verified scheduling capacity be available?", StepInputIssue.Missing)]);
                return held;
            }
        }
        var updated = Save(job with { Version = job.Version + 1,
            State = evaluation.Covered ? ScheduledState.Queued : ScheduledState.AwaitingClarification,
            EligibleAt = evaluation.Covered ? now : null,
            Reason = evaluation.Covered ? SchedulingReason.None : SchedulingReason.PolicyDeferred
        }, evaluation.Covered ? SchedulingStatus.Applied : SchedulingStatus.Deferred);
        Record(updated.Job!, evaluation.Covered ? ClarificationEventKind.Answered : ClarificationEventKind.FollowUp,
            actor, inputs, evaluation.Gaps);
        return updated;
    }

    public SchedulingResult AssignQuestion(Guid jobId, long version, StepInputScope scope, Guid actor,
        Guid owner, ImmutableArray<Guid> delegates)
    {
        if (!jobs.TryGetValue(jobId, out var job) || ReadQuestion(jobId, scope, actor) is not { } question ||
            question.Inputs.Authority.Owner != actor || owner == Guid.Empty || delegates.IsDefault ||
            !MayActInWorkspace(scope.Workspace, owner) ||
            delegates.Any(id => id == Guid.Empty || !MayActInWorkspace(scope.Workspace, id)) ||
            !BacklogAllows(question.Inputs.Authority with { Owner = owner, Delegates = delegates }))
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        if (job.Version != version || job.State != ScheduledState.AwaitingClarification)
            return new(SchedulingStatus.Conflict, Job: job);
        var updated = Save(job with { Version = job.Version + 1 }, SchedulingStatus.Applied);
        Record(updated.Job!, ClarificationEventKind.Assigned, actor, question.Inputs with
        {
            Authority = question.Inputs.Authority with { Owner = owner, Delegates = delegates }
        }, question.Gaps);
        return updated;
    }

    private static HashSet<(string Key, string Value, ContextOrigin Origin, string Source, string Version)> EvidencedBy(
        ImmutableArray<StepInputEvidence> evidence) => evidence.Select(item =>
            (item.Key, item.Value, item.Provenance.Origin, item.Provenance.SourceId, item.Provenance.ContentVersion)).ToHashSet();

    internal bool MatchesEngineeringCheckpoint(Guid jobId, ScheduledStepInputs inputs) =>
        !jobs.ContainsKey(jobId) ||
        clarifications.LastOrDefault(item => item.JobId == jobId) is { Inputs: var existing } &&
        existing.EngineeringIntent == inputs.EngineeringIntent && existing.BuildAttempt == inputs.BuildAttempt &&
        existing.Checkpoint == inputs.Checkpoint && existing.FallbackFrom == inputs.FallbackFrom && existing.Capacity == inputs.Capacity && existing.EngineeringPolicyDigest == inputs.EngineeringPolicyDigest &&
        SameDefinition(existing.Definition, inputs.Definition);

    private static bool SameDefinition(StepInputDefinition? left, StepInputDefinition? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null) return left is null && right is null;
        return left.FormatVersion == right.FormatVersion && left.DefinitionRevision == right.DefinitionRevision &&
            left.Step == right.Step && left.Mode == right.Mode && Equal(left.Boundaries, right.Boundaries) &&
            !left.Requirements.IsDefault && !right.Requirements.IsDefault &&
            left.Requirements.Length == right.Requirements.Length &&
            left.Requirements.Zip(right.Requirements).All(pair =>
                pair.First.Key == pair.Second.Key && pair.First.Question == pair.Second.Question &&
                pair.First.MaximumAge == pair.Second.MaximumAge &&
                Equal(pair.First.AcceptedSources, pair.Second.AcceptedSources) &&
                Equal(pair.First.AcceptedValues, pair.Second.AcceptedValues));
    }

    private static bool Equal<T>(ImmutableArray<T> left, ImmutableArray<T> right) =>
        left.IsDefault || right.IsDefault ? left.IsDefault && right.IsDefault : left.SequenceEqual(right);

    internal static ScheduledStepInputs CurrentInputs(ClarificationEvent checkpoint, ScheduledStepInputs inputs) =>
        inputs with
        {
            Authority = checkpoint.Inputs.Authority,
            MembershipRevision = checkpoint.Inputs.MembershipRevision,
            RequireWorkspaceFundingAllowance = checkpoint.Inputs.RequireWorkspaceFundingAllowance,
            UsageQuote = checkpoint.Inputs.UsageQuote,
            EngineeringPolicyDigest = checkpoint.Inputs.EngineeringPolicyDigest,
            EngineeringIntent = checkpoint.Inputs.EngineeringIntent,
            BuildAttempt = checkpoint.Inputs.BuildAttempt,
            StageGraph = checkpoint.Inputs.StageGraph,
            Capacity = checkpoint.Inputs.Capacity,
            FallbackFrom = checkpoint.Inputs.FallbackFrom,
            RoutingEvidence = checkpoint.Inputs.RoutingEvidence,
            Evidence = inputs.Evidence.Where(item => item.Provenance.Origin != ContextOrigin.OwnerDecision)
                .Concat(checkpoint.Inputs.Evidence.Where(item => item.Provenance.Origin == ContextOrigin.OwnerDecision)).ToImmutableArray()
        };

    private ClarificationEvent? CurrentQuestion(Guid jobId) =>
        jobs.GetValueOrDefault(jobId)?.State == ScheduledState.AwaitingClarification
            ? clarifications.LastOrDefault(item => item.JobId == jobId)
            : null;

    internal static bool MatchesScope(ScheduledWork work, ScheduledStepInputs inputs) =>
        inputs.Authority.Scope.Task == work.TaskId && inputs.Authority.Scope.Revision == work.WorkVersion &&
        !string.IsNullOrWhiteSpace(inputs.Authority.Scope.Workspace) &&
        !string.IsNullOrWhiteSpace(inputs.Checkpoint) && !inputs.Evidence.IsDefault && !inputs.Authority.Delegates.IsDefault;

    private void Record(ScheduledJob job, ClarificationEventKind kind, Guid? actor,
        ScheduledStepInputs inputs, ImmutableArray<StepInputGap> gaps) =>
        clarifications.Add(new(Guid.NewGuid(), job.Work.Id, job.Version, kind, now, actor, inputs, gaps)
        {
            AdmissionTraceParent = kind == ClarificationEventKind.Registered && System.Diagnostics.Activity.Current is
                { Source.Name: Observability.EngineTrace.SourceName, IdFormat: System.Diagnostics.ActivityIdFormat.W3C } span
                ? span.Id : null
        });
}
