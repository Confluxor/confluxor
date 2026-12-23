namespace Confluxor.Core.Workflows;

public sealed record BuildRunProgress(string State, string Stage, int Ordinal, long Version, string? ReasonCode,
    string? Remediation, DateTimeOffset UpdatedAt, DateTimeOffset ObservedAt, DateTimeOffset? RunDeadline,
    DateTimeOffset? StageDeadline, DateTimeOffset? ApprovalDeadline)
{
    public static string? Remedy(BuildReasonCode reason) => reason switch
    {
        BuildReasonCode.None => null,
        BuildReasonCode.LegacyStateUnclassified => "Reconcile the historical run and its retained evidence before resuming.",
        BuildReasonCode.CustodyLost or BuildReasonCode.ArtifactIntegrityError => "Check private artifact custody against the original verified evidence.",
        BuildReasonCode.AuthorityRevoked => "Review the recorded revocation with the workspace administrator.",
        BuildReasonCode.BuildCancelled => "Inspect the retained evidence for the cancelled run.",
        BuildReasonCode.BuildSuperseded => "Open the successor run to continue work.",
        BuildReasonCode.RunDeadlineExceeded or BuildReasonCode.ExecutionDeadlineExceeded or BuildReasonCode.CoordinationDeadlineExceeded =>
            "Review the pinned deadlines and reconcile any unfinished attempt before recovery.",
        BuildReasonCode.BudgetExhausted => "Inspect effective committed capacity, including outstanding exposure, before approving recovery.",
        BuildReasonCode.AuthorityRenewalPending => "Check the configured source or provider renewal and retry after authority is available.",
        BuildReasonCode.ResourceBusy => "Wait for the conflicting execution or local verification slot to drain.",
        BuildReasonCode.AwaitingOperator => "Inspect the run evidence for the outstanding operator decision.",
        BuildReasonCode.UncertainDispatch => "Check the original dispatch receipt and reservation before authorizing a successor.",
        BuildReasonCode.BaseAdvanced or BuildReasonCode.SourceChanged => "Compare the current source with the pinned revision before a new approval.",
        BuildReasonCode.RequiredChecksFailed => "Inspect the failed required checks in the verification report.",
        BuildReasonCode.ReviewRejected => "Read the final independent review before starting a replacement run.",
        BuildReasonCode.InvalidTransition => "Reconcile the durable stage and attempt evidence before resuming.",
        BuildReasonCode.CustodyMaintenance => "Wait for engineering maintenance to finish before dispatching new work.",
        BuildReasonCode.TaskExecutionConflict => "Open the active run for the same task.",
        BuildReasonCode.ApprovalExpired => "Present the exact candidate for renewed owner approval.",
        BuildReasonCode.InputLimitExceeded => "Compare the measured stage request with the enforced input limits before renewing the stage.",
        _ => throw new ArgumentOutOfRangeException(nameof(reason))
    };
}

public sealed record BuildAttemptProgress(string Stage, int Ordinal, int Attempt, Guid Job, Guid? Dispatch,
    string State, string? Outcome, DateTimeOffset? LeaseExpiresAt, bool TerminalConfirmed);
