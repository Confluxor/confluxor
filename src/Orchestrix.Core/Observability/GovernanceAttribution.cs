using Orchestrix.Core.Scheduling;
using System.Text.Json.Serialization;

namespace Orchestrix.Core.Observability;

public enum GovernanceRule
{
    EngineeringAdmission = 1, EngineeringContinuation, DraftReview, DraftApproval, DraftPublication,
    DraftReconciliation, Cancellation, WorkspaceAuthorization, GuardrailEligibility, DeploymentControls,
    SourceAuthority, MembershipAuthority, FinancialAuthority, DispatchAuthority, ClarificationAuthority,
    RouteScope, ManagedTool, OperationalMonitoring, OutcomeReporting, PrerequisiteAuthority, DeliveryAuthority, EngineeringDisclosure, ProviderRegistrationAuthority, EngineeringRoutingAuthority, EngineeringExecutionAuthority, TelemetryConfigurationAuthority, FundingAllocationAuthority = 27
}

public enum GovernanceAdapter { Filesystem = 1, Process, Network, Credentials, Git }

public enum GovernanceOutcome { Allowed = 1, Denied, Conflict, Unconfirmed, Resolved, Changed, Replayed, Unavailable }

/// <summary>Versioned audit attribution. Only trusted code, identifiers, enums and exact SHA-256 seals.</summary>
public sealed record GovernanceAttribution(GovernanceRule Rule, GovernanceOutcome Outcome, Guid Request,
    Guid? Actor = null, string? ArtifactDigest = null, string? PolicyDigest = null, int? Before = null, int? After = null,
    int? WarningVersion = null, bool? Acknowledged = null, int? BeforeRole = null, int? AfterRole = null, Guid? Deployment = null,
    ResourceKind? Resource = null, CapacityScope? CapacityScope = null, GovernanceAdapter? Adapter = null)
{
    public int Version => 1;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? Workspace { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? Recipient { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PrivilegedEffectEvidence? PrivilegedEffect { get; init; }
}

/// <summary>Versioned redacted authority details for a registered privileged operation.</summary>
public sealed record PrivilegedEffectEvidence(int RegistryVersion, long RegistryEpoch, int RuleVersion,
    string Rule, string Operation, int Exposure, decimal MaximumUsd, DateTimeOffset ExpiresAt, int Restoration,
    string ReasonSha256, Guid? ResourceId = null, int? ResourceKind = null);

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
