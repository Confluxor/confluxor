namespace Orchestrix.Core.Observability;

public enum GovernanceRule
{
    EngineeringAdmission = 1, EngineeringContinuation, DraftReview, DraftApproval, DraftPublication,
    DraftReconciliation, Cancellation, WorkspaceAuthorization, GuardrailEligibility, DeploymentControls,
    SourceAuthority, MembershipAuthority, FinancialAuthority, DispatchAuthority, ClarificationAuthority,
    RouteScope, ManagedTool, OperationalMonitoring, OutcomeReporting, PrerequisiteAuthority
}

public enum GovernanceOutcome { Allowed = 1, Denied, Conflict, Unconfirmed, Resolved, Changed, Replayed }

/// <summary>Versioned audit attribution. Only trusted code, identifiers, enums and exact SHA-256 seals.</summary>
public sealed record GovernanceAttribution(GovernanceRule Rule, GovernanceOutcome Outcome, Guid Request,
    Guid? Actor = null, string? ArtifactDigest = null, string? PolicyDigest = null, int? Before = null, int? After = null,
    int? WarningVersion = null, bool? Acknowledged = null, int? BeforeRole = null, int? AfterRole = null, Guid? Deployment = null)
{
    public int Version => 1;
}

public interface IGovernanceDecisionJournal
{
    Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification,
        CancellationToken token);
}


/// <summary>Only the engine's effect boundary can record a scoped dispatch evaluation.</summary>
public interface IDispatchGovernanceJournal
{
    Task RecordDispatchEvaluationAsync(OperationalEvent evaluation, CancellationToken token);
}


public interface IScopedGovernanceJournal
{
    Task AppendGovernanceAsync(OperationalEvent entry, CancellationToken token);
}
