namespace Confluxor.Core.Workflows;

// Values are persisted by the forward Build lifecycle migration.
public enum BuildRunState : short
{
    Admitted = 1, SourceSealed, Authoring, Reviewing, Revising, Verifying, CandidateReady,
    AwaitingApproval, Publishing, Published, Blocked, Failed, Cancelled, Superseded
}

public enum BuildReasonCode : short
{
    None, LegacyStateUnclassified, CustodyLost, AuthorityRevoked, BuildCancelled, BuildSuperseded,
    RunDeadlineExceeded, BudgetExhausted, AuthorityRenewalPending, ResourceBusy, AwaitingOperator,
    UncertainDispatch, ExecutionDeadlineExceeded, CoordinationDeadlineExceeded, ArtifactIntegrityError,
    BaseAdvanced, RequiredChecksFailed, ReviewRejected, InvalidTransition, CustodyMaintenance,
    TaskExecutionConflict, SourceChanged, ApprovalExpired, InputLimitExceeded
}

public enum BuildRunEventKind
{
    SourceCaptured, StartStage, StageSucceeded, ReviewAccepted, RevisionRequested, ReviewRejected,
    VerificationFailed, CommitMaterialized, PublicationApproved, BranchConfirmed, DraftConfirmed,
    Block, Resume, Cancel, Supersede, AdoptAuthor, VerificationRevisionRequested
}

public enum BuildAttemptOutcome : short
{
    NotSent = 1, ReceivedValid, ReceivedInvalid, ProviderRejected, Uncertain
}

public enum BuildReservationClass : short { Occupancy = 1, Consumption }

public enum BuildSettlementBasis : short { Reported = 1, AssumedCeiling, ReconciliationPending }

public sealed record BuildStageRecovery(Guid Approval, Guid Operator, Guid PredecessorJob, Guid PredecessorDispatch,
    long PredecessorVersion, Guid SuccessorJob, int Attempt, DateTimeOffset ExpiresAt)
{
    /// <summary>
    /// The operator's explicit authorization to retry a predecessor that was sent and whose outcome is unresolved.
    /// </summary>
    /// <remarks>
    /// An attempt the sender attested as never sent made no provider attempt and never counts against the sealed
    /// attempt cap. A sent attempt does count, so a run sealed with one attempt per stage can never retry it. This
    /// authorization exempts exactly the named predecessor. The predecessor must be fenced: the run's current
    /// checkpoint is an admitted stage renewal that named its dispatch while it was unresolved (uncertain,
    /// unconfirmed, without any terminal settlement or receipt). No outcome of the predecessor can then become the
    /// stage's accepted output, which the successor alone may supply, so a late outcome settles only the
    /// predecessor's own accounting. The predecessor keeps its uncertain outcome and its assumed-ceiling accounting
    /// until such an outcome, and its sender claim still refuses a second send. At most one such exemption applies
    /// to a step, because the successor must be exactly the next attempt and the exempted count is one.
    /// </remarks>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool UncertainPredecessor { get; init; }

    internal Guid SuccessorParent(string reference) =>
        Scheduling.SchedulingTransaction.TryGeneratedStage(reference, out var parent, out _, out _) ? parent : Guid.Empty;

    // unsentAttempts counts the earlier attempts of this step, the predecessor included, that the sender
    // attested as never sent. They made no provider attempt, so the configured cap applies to the others. It also
    // counts the step's retired output-limited attempt, of which there is at most one: the admitted stage renewal
    // that retired it granted exactly one replacement.
    // predecessorFenced is the caller's evidence that the run's current checkpoint is the admitted stage renewal that
    // named the predecessor's dispatch, which the renewal admitted only while the predecessor was unresolved. No
    // outcome of it can then become the stage's output. Before registration the operator's exact predecessor version
    // still binds the authorization, whether the predecessor is still unresolved or a late outcome resolved it
    // (completed, or awaiting reconciliation of incompletely reported usage). registered is true when the successor is
    // already registered under this recovery: a late outcome or version change of the fenced predecessor then no
    // longer withdraws it.
    public bool Matches(Scheduling.ScheduledJob predecessor, Guid successor, int lastAttempt, int maximumAttempts,
        DateTimeOffset now, bool senderConfirmedNotSent = false, int? unsentAttempts = null,
        bool predecessorFenced = false, bool registered = false) =>
        (unsentAttempts ?? (senderConfirmedNotSent ? 1 : 0)) is var unsent &&
        unsent >= (senderConfirmedNotSent ? 1 : 0) && unsent < Attempt &&
        Approval != Guid.Empty && Operator != Guid.Empty &&
        PredecessorJob == predecessor.Work.Id && PredecessorDispatch != Guid.Empty &&
        PredecessorDispatch == predecessor.DispatchId &&
        (predecessor.Version == PredecessorVersion || registered && UncertainPredecessor && predecessorFenced) &&
        (UncertainPredecessor
            ? !senderConfirmedNotSent && predecessorFenced && (registered ||
                predecessor.State is Scheduling.ScheduledState.ReconciliationRequired or Scheduling.ScheduledState.Completed)
            : predecessor is { State: Scheduling.ScheduledState.ReconciliationRequired, TerminalConfirmed: false } ||
                senderConfirmedNotSent && predecessor is { State: Scheduling.ScheduledState.Completed, TerminalConfirmed: true }) &&
        SuccessorJob == successor && SuccessorJob != Guid.Empty && SuccessorJob != PredecessorJob &&
        lastAttempt > 0 && Attempt > lastAttempt && Attempt - lastAttempt == 1 &&
        Attempt - unsent - (UncertainPredecessor ? 1 : 0) <= maximumAttempts &&
        ExpiresAt.Offset == TimeSpan.Zero && ExpiresAt > now;
}

public sealed record BuildStageAttempt(Guid Run, BuildStage Stage, int Ordinal, int Number, string InputDigest)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BuildStageRecovery? Recovery { get; init; }

    /// <summary>The confirmed output-limited attempt that an admitted stage renewal retired, which this one follows.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Scheduling.RetiredBuildStage? Retired { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string StepKey => FormattableString.Invariant($"{Run:N}:{(short)Stage}:{Ordinal}");

    public static BuildStageAttempt? First(Guid run, string role, string inputDigest) =>
        BuildStageRole.TryParse(role, out var stage, out var ordinal) ? new(run, stage, ordinal, 1, inputDigest) : null;

    public bool MatchesReference(Guid run, string role, string inputDigest) =>
        First(run, role, inputDigest) == (this with { Number = 1, Recovery = null, Retired = null }) &&
        (Number == 1 ? Recovery is null && Retired is null : Number > 1 && (Recovery is { } recovery
            ? Retired is null && recovery.Attempt == Number
            : Retired is { Valid: true } retired && retired.Role == role && retired.Attempt == Number - 1));
}

public readonly record struct BuildRunPosition(BuildRunState State, BuildStage Stage, int Ordinal,
    BuildReasonCode Reason = BuildReasonCode.None, BuildRunState? ResumeTo = null)
{
    public bool Terminal => State is BuildRunState.Published or BuildRunState.Failed or
        BuildRunState.Cancelled or BuildRunState.Superseded;
}

public readonly record struct BuildRunEvent(BuildRunEventKind Kind, BuildStage Stage,
    BuildReasonCode Reason = BuildReasonCode.None);

public interface IBuildRunFaultStore
{
    /// <summary>With <paramref name="onlyWhileLatest"/>, a deadline decided by the caller is recorded only while
    /// that job is still the latest attempt of its stage role. A successor registered after the decision keeps the run
    /// open, unless its authority is revoked or its run deadline has passed when the fault is recorded.</summary>
    Task<bool> RecordBuildRunFaultAsync(EngineeringRunIntent intent, BuildReasonCode reason, CancellationToken token,
        (string Role, Guid Job)? onlyWhileLatest = null);
}

/// <summary>Atomically renews an admitted, undispatched review without changing its run or accepted author.</summary>
/// <remarks>The accepted author is either a recorded legacy adoption or the run's own completed author, which the
/// renewed checkpoint then carries. <paramref name="reviewEvidence"/> is optional, bounded operator evidence for the
/// reviewers of a carried author; it replaces any earlier evidence, and null keeps it.</remarks>
public interface IAdmittedBuildReviewRenewalStore
{
    Task<bool> RenewAdmittedReviewAsync(EngineeringIntentExecution binding, EngineeringIntentExecution renewedBinding, Guid checkpoint,
        EngineeringStageGraph graph, string policyDigest, Guid operatorId, Guid operation,
        Func<bool> currentIdentity, CancellationToken token, string? reviewEvidence = null);
}

/// <summary>
/// Renews an admitted Build run at an inference stage whose latest attempt was sent and remains unresolved, so that an
/// explicitly authorized recovery may retry exactly that attempt under the renewed checkpoint. Without a dispatch, it
/// renews a run whose current stage was never registered: no request exists, so the stage then runs normally. If the
/// stage has only attempts attested as never sent, it is reopened for an ordinary approved recovery. When the
/// run is blocked because the latest attempt's response was confirmed larger than its limit, naming that attempt retires
/// it, and the stage round runs once more as the next attempt.
/// </summary>
public interface IAdmittedBuildStageRenewalStore
{
    Task<string?> RenewAdmittedStageAsync(EngineeringIntentExecution binding, EngineeringIntentExecution renewedBinding,
        Guid checkpoint, EngineeringStageGraph graph, string policyDigest, BuildStage stage, Guid? uncertainDispatch,
        Guid operatorId, Guid operation, Func<bool> currentIdentity, CancellationToken token);
}

public interface IBuildRunRevocationStore
{
    Task<Scheduling.SchedulingResult> RevokeBuildRunAsync(Guid workspace, Guid task, Guid run, Guid actor, Guid operation,
        Func<bool> currentIdentity, CancellationToken token);
}

public interface IBuildCommitStore
{
    Task<bool> RecordBuildCommitAsync(EngineeringIntentExecution binding, Guid checkpoint,
        DraftReviewManifest manifest, CancellationToken token);
}

public sealed record BuildStageOutput(BuildStageAttempt Attempt, Guid Job, Guid Dispatch, string Digest);

/// <summary>An immutable link from a typed successor to a completed legacy author and unresolved review.</summary>
public sealed record LegacyBuildAuthorAdoption(Guid SuccessorRun, Guid PredecessorRun, Guid AuthorJob,
    Guid AuthorDispatch, Guid ReviewJob, Guid ReviewDispatch, string SourceDigest, string OutputDigest);

/// <summary>Verifies two immutable source artifacts and compares their execution-relevant content.</summary>
public interface IEngineeringSourceEquivalence
{
    Task<bool> SameContentAsync(EngineeringSourceBaseline predecessor, EngineeringSourceBaseline successor,
        string? successorInstructionRevision, CancellationToken token);
}

public interface ILegacyBuildAuthorAdoptionStore
{
    Task<LegacyBuildAuthorAdoption?> ReadLegacyBuildAuthorAdoptionAsync(Guid successorRun, CancellationToken token);
    Task<bool> AdoptLegacyBuildAuthorAsync(EngineeringIntentExecution successor, Guid checkpoint,
        LegacyBuildAuthorAdoption adoption, string predecessorSourceDigest,
        Func<bool> currentIdentity, CancellationToken token);
}

public readonly record struct BuildStageClock(BuildRunState State, BuildStage Stage, DateTimeOffset AdmittedAt,
    DateTimeOffset StageAvailableAt, DateTimeOffset ObservedAt, bool Revoked = false)
{
    public int Ordinal { get; init; }

    public bool PublicationWindowOpen(BuildExecutionPolicy policy) => !Revoked && State == BuildRunState.Publishing &&
        Stage is BuildStage.PushBranch or BuildStage.CreateDraft && ObservedAt < AdmittedAt.AddSeconds(policy.RunSeconds) &&
        ObservedAt < StageAvailableAt.AddSeconds(policy.Stage(Stage).ScheduleToCloseSeconds);

    public BuildAttemptDeadlines? Deadlines(BuildExecutionPolicy policy, BuildStage requested, DateTimeOffset? queuedAt = null,
        int? ordinal = null)
    {
        if (Revoked || requested != Stage || ordinal is { } expected && expected != Ordinal || State is not (BuildRunState.SourceSealed or BuildRunState.Authoring or BuildRunState.Reviewing or
            BuildRunState.Revising or BuildRunState.Verifying or BuildRunState.CandidateReady or BuildRunState.Publishing) ||
            queuedAt < StageAvailableAt) return null;
        var limits = policy.Stage(requested);
        var runCloseBy = AdmittedAt.AddSeconds(policy.RunSeconds);
        // No worker schedules the commit: the first manifest request creates it. Its attempt starts with that request and
        // may start at any time before the sealed run deadline.
        if (requested == BuildStage.CreateCommit) return BuildAttemptDeadlines.Create(limits, ObservedAt, ObservedAt, runCloseBy);
        var stageCloseBy = StageAvailableAt.AddSeconds(limits.ScheduleToCloseSeconds);
        return BuildAttemptDeadlines.Create(limits, queuedAt ?? StageAvailableAt, ObservedAt,
            runCloseBy < stageCloseBy ? runCloseBy : stageCloseBy);
    }
}

public interface IBuildStageOutputStore
{
    Task<BuildStageClock?> ReadBuildStageClockAsync(EngineeringRunIntent intent, CancellationToken token);

    Task<BuildStageOutput?> ReadBuildStageOutputAsync(EngineeringIntentExecution binding, BuildStage stage,
        int ordinal, CancellationToken token);

    Task<bool> AcceptBuildStageOutputAsync(EngineeringIntentExecution binding, Guid checkpoint,
        BuildStageOutput output, BuildRunEventKind completion, Func<bool> currentIdentity, CancellationToken token);
}

/// <summary>Callers prove authority, artifact custody and effect identity before submitting a lifecycle event.</summary>
public static class BuildRunMachine
{
    public static BuildRunPosition Initial { get; } = new(BuildRunState.Admitted, BuildStage.SourceCapture, 0);

    public static BuildRunPosition? Next(BuildRunPosition run, BuildRunEvent change, BuildExecutionPolicy policy,
        DateTimeOffset dbNow, DateTimeOffset runDeadline)
    {
        if (run.Terminal || run.Stage != change.Stage) return null;
        if (change.Kind is (BuildRunEventKind.StartStage or BuildRunEventKind.Resume) &&
            dbNow >= runDeadline)
            return run.State == BuildRunState.Blocked ? null : Block(run, BuildReasonCode.RunDeadlineExceeded);

        if (change.Kind == BuildRunEventKind.Block)
            return run.State == BuildRunState.Blocked || change.Reason == BuildReasonCode.None ? null : Block(run, change.Reason);
        if (change.Kind == BuildRunEventKind.Resume)
            return run.State == BuildRunState.Blocked && run.ResumeTo is { } resume
                ? new(resume, run.Stage, run.Ordinal) : null;
        if (change.Kind == BuildRunEventKind.Cancel)
            return new(BuildRunState.Cancelled, run.Stage, run.Ordinal, BuildReasonCode.BuildCancelled);
        if (change.Kind == BuildRunEventKind.Supersede)
            return new(BuildRunState.Superseded, run.Stage, run.Ordinal, BuildReasonCode.BuildSuperseded);

        return (run.State, run.Stage, change.Kind) switch
        {
            (BuildRunState.Admitted, BuildStage.SourceCapture, BuildRunEventKind.SourceCaptured) =>
                new(BuildRunState.SourceSealed, BuildStage.Author, 0),
            (BuildRunState.SourceSealed, BuildStage.Author, BuildRunEventKind.StartStage) =>
                new(BuildRunState.Authoring, BuildStage.Author, 0),
            (BuildRunState.SourceSealed, BuildStage.Author, BuildRunEventKind.AdoptAuthor) =>
                new(BuildRunState.Reviewing, BuildStage.Review, 0),
            (BuildRunState.Authoring, BuildStage.Author, BuildRunEventKind.StartStage) or
            (BuildRunState.Reviewing, BuildStage.Review or BuildStage.ReviewRevision, BuildRunEventKind.StartStage) or
            (BuildRunState.Revising, BuildStage.AuthorRevision, BuildRunEventKind.StartStage) or
            (BuildRunState.Verifying, BuildStage.Verify, BuildRunEventKind.StartStage) => run,
            (BuildRunState.Authoring, BuildStage.Author, BuildRunEventKind.StageSucceeded) =>
                new(BuildRunState.Reviewing, BuildStage.Review, 0),
            // The initial review has ordinal 0 and the review of round N has ordinal N.
            (BuildRunState.Reviewing, BuildStage.Review or BuildStage.ReviewRevision, BuildRunEventKind.RevisionRequested)
                when run.Ordinal < policy.MaximumRevisionRounds =>
                new(BuildRunState.Revising, BuildStage.AuthorRevision, run.Ordinal + 1),
            (BuildRunState.Reviewing, BuildStage.Review or BuildStage.ReviewRevision,
                BuildRunEventKind.RevisionRequested or BuildRunEventKind.ReviewRejected) =>
                new(BuildRunState.Failed, run.Stage, run.Ordinal, BuildReasonCode.ReviewRejected),
            (BuildRunState.Revising, BuildStage.AuthorRevision, BuildRunEventKind.StageSucceeded) =>
                new(BuildRunState.Reviewing, BuildStage.ReviewRevision, run.Ordinal),
            (BuildRunState.Reviewing, BuildStage.Review or BuildStage.ReviewRevision, BuildRunEventKind.ReviewAccepted) =>
                new(BuildRunState.Verifying, BuildStage.Verify, run.Ordinal),
            (BuildRunState.Verifying, BuildStage.Verify, BuildRunEventKind.StageSucceeded) =>
                new(BuildRunState.CandidateReady, BuildStage.CreateCommit, run.Ordinal),
            (BuildRunState.Verifying, BuildStage.Verify, BuildRunEventKind.VerificationFailed) =>
                new(BuildRunState.Failed, run.Stage, run.Ordinal, BuildReasonCode.RequiredChecksFailed),
            // Failed checks consume a revision round exactly as a reviewer's request does.
            (BuildRunState.Verifying, BuildStage.Verify, BuildRunEventKind.VerificationRevisionRequested)
                when run.Ordinal < policy.MaximumRevisionRounds =>
                new(BuildRunState.Revising, BuildStage.AuthorRevision, run.Ordinal + 1),
            (BuildRunState.CandidateReady, BuildStage.CreateCommit, BuildRunEventKind.CommitMaterialized) =>
                new(BuildRunState.AwaitingApproval, BuildStage.PushBranch, run.Ordinal),
            (BuildRunState.AwaitingApproval, BuildStage.PushBranch, BuildRunEventKind.PublicationApproved) =>
                new(BuildRunState.Publishing, BuildStage.PushBranch, run.Ordinal),
            (BuildRunState.Publishing, BuildStage.PushBranch, BuildRunEventKind.BranchConfirmed) =>
                new(BuildRunState.Publishing, BuildStage.CreateDraft, run.Ordinal),
            (BuildRunState.Publishing, BuildStage.CreateDraft, BuildRunEventKind.DraftConfirmed) =>
                new(BuildRunState.Published, run.Stage, run.Ordinal),
            _ => null
        };
    }

    private static BuildRunPosition Block(BuildRunPosition run, BuildReasonCode reason) =>
        new(BuildRunState.Blocked, run.Stage, run.Ordinal, reason, run.State);
}
