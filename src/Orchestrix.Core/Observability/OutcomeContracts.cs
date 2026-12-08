using System.Collections.Immutable;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Core.Observability;

public enum OutcomeSignalKind { Admission, Attempt, Review, Intake, Clarification, FollowUp }
public enum OutcomeDisposition { Open, Accepted, Rejected, Cancelled }
public enum OutcomeWorkType { Unknown, Bug, Feature, Task }
public enum OutcomeRisk { Unknown, Low, Medium, High }
public enum OutcomeTemplateKind { Unknown, None, Catalog, Fork }
public enum OutcomeReadiness { Unknown, Ready, MissingRequiredInput }
public enum OutcomeCause { Unknown, InitialInputGap, OwnerDecision, PermissionWait, ScopeChange, ConnectorFailure, InfrastructureRetry, RepeatedResolvedQuestion, ConfirmedPolicyViolation }
public enum OutcomeTokenSemantics { Unknown, CacheIncludedInInput, CacheSeparateFromInput }

/// <summary>Opaque versioned template identity. Unknown never means no template.</summary>
public sealed record OutcomeTemplate(OutcomeTemplateKind Kind, string? Id = null, string? Version = null,
    string? ParentId = null, string? ParentVersion = null);
public sealed record OutcomeAdmission(Guid? Requester, Guid? OwnerAtIntake, WorkflowMode Mode,
    string Revision, OutcomeWorkType WorkType = OutcomeWorkType.Unknown, OutcomeRisk Risk = OutcomeRisk.Unknown,
    bool HumanInitiated = false, bool Synthetic = false, OutcomeTemplate? Template = null);
/// <summary>Input/output are disjoint. Reasoning is a subset of output; cache is counted according to Semantics.</summary>
public sealed record OutcomeAttempt(Guid Attempt, long? InputTokens, long? OutputTokens,
    string? Regime, OutcomeTokenSemantics Semantics = OutcomeTokenSemantics.Unknown,
    long? CachedInputTokens = null, long? ReasoningOutputTokens = null, bool Estimated = false);
public sealed record OutcomeReview(OutcomeDisposition Disposition, bool HumanConfirmed,
    int Submission = 1, bool MaterialRework = false, WorkflowMode? ReviewedMode = null);
public sealed record OutcomeIntake(string Revision, OutcomeReadiness Readiness, string? RubricVersion = null,
    bool MissingExpectedBehavior = false, bool MissingReproducer = false, OutcomeTemplate? Template = null,
    OutcomeWorkType? WorkType = null, OutcomeRisk? Risk = null);
public sealed record OutcomeClarification(OutcomeCause Cause, DateTimeOffset StartedAt,
    DateTimeOffset? ResolvedAt = null, bool HumanConfirmed = false);
/// <summary>CompleteThrough is explicit observable follow-up, never inferred from absence of incidents.</summary>
public sealed record OutcomeFollowUp(DateTimeOffset? CompleteThrough, bool? ConfirmedLinkedRegression,
    bool HumanConfirmed, bool MissingReproducingTest = false);

/// <summary>Structured metadata only; one matching payload per event. Source/EventId is workspace-scoped.
/// Corrections append a new event with Supersedes pointing to an event in the same source/task/kind.</summary>
public sealed record OutcomeSignal(Guid Workspace, string Source, Guid EventId, int Version,
    DateTimeOffset OccurredAt, DateTimeOffset ObservedAt, Guid Task, OutcomeSignalKind Kind,
    Guid? Actor = null, Guid? Evidence = null, Guid? Supersedes = null,
    OutcomeAdmission? Admission = null, OutcomeAttempt? Attempt = null, OutcomeReview? Review = null,
    OutcomeIntake? Intake = null, OutcomeClarification? Clarification = null, OutcomeFollowUp? FollowUp = null, Guid? Run = null);

public sealed record OutcomeMembership(Guid Workspace, Guid Principal, DateTimeOffset FromUtc,
    DateTimeOffset? ToUtc, bool Eligible, bool? Human);
public sealed record OutcomePolicy(int Version = 1, int MinimumPeople = 5, int MinimumTasks = 10,
    int MinimumAffectedTasks = 3, int FollowUpDays = 14, int EligibleHours = 24);
public sealed record OutcomeQuery(Guid Workspace, DateTimeOffset FromUtc, DateTimeOffset ToUtc,
    DateTimeOffset AsOfUtc, Guid? Subject = null, OutcomePolicy? Policy = null);
public sealed record OutcomeAdoption(int EligibleHumans, int ActiveHumans, int RepeatEligibleHumans,
    int RepeatActiveHumans, int UnknownHumanClassification, decimal? ActiveRate, decimal? RepeatRate);
public sealed record OutcomeTotals(int Admitted, int Accepted, int Rejected, int Cancelled, int Open,
    int Reviewed, int FirstPassAccepted, int Rework, int Unattributed, decimal? AcceptanceRate, decimal? FirstPassRate,
    int FirstReviews = 0, int UnknownFirstReview = 0);
public sealed record OutcomeMetering(int KnownAttempts, int ExpectedAttempts, long KnownTokens,
    long TokensOnUnacceptedTasks, decimal? TokensPerAcceptedTask, string State,
    ImmutableArray<string> Regimes, long KnownCachedInputTokens, long KnownReasoningOutputTokens);
public sealed record OutcomeReadinessSummary(int Assessed, int Ready, int MissingRequiredInput, int Unknown,
    int InitialInputGapTasks, int OwnerDecisionTasks, int InfrastructureRetryTasks,
    int OtherPauseTasks, decimal? MedianResolvedWaitSeconds, int UnresolvedWaits, decimal? OldestUnresolvedWaitSeconds);
public sealed record OutcomeRegressionSummary(int MatureAcceptedBuild, int ConfirmedLinkedRegressions,
    int ImmatureAcceptedBuild, int UnknownFollowUp, decimal? Rate);
public sealed record OutcomeTemplateSummary(OutcomeTemplateKind Kind, string? Id, string? Version,
    string? ParentId, string? ParentVersion, int Tasks);
public sealed record OutcomeTask(Guid Task, Guid? Requester, Guid? OwnerAtIntake, WorkflowMode FirstMode,
    ImmutableArray<WorkflowMode> Modes, string InitialRevision, OutcomeWorkType WorkType, OutcomeRisk Risk,
    DateTimeOffset AdmittedAt, OutcomeDisposition Disposition, DateTimeOffset? AcceptedAt,
    int ExpectedAttempts, int KnownAttempts, long KnownTokens, OutcomeReadiness Readiness,
    OutcomeTemplate Template, ImmutableArray<Guid> Evidence, WorkflowMode? ReviewedMode = null);
public sealed record OutcomeSuggestion(string RuleId, int AffectedTasks, int Denominator,
    string Observation, string Action, string Limitation, string FollowUp,
    ImmutableArray<Guid> Tasks, ImmutableArray<Guid> Evidence, int EvidenceStrength,
    OutcomeWorkType WorkType = OutcomeWorkType.Unknown, WorkflowMode? Mode = null, OutcomeRisk Risk = OutcomeRisk.Unknown, string? Regime = null);
public sealed record OutcomeReport(int Version, Guid Workspace, DateTimeOffset FromUtc, DateTimeOffset ToUtc,
    DateTimeOffset AsOfUtc, DateTimeOffset? WatermarkUtc, bool Provisional, string Coverage,
    OutcomePolicy Policy, OutcomeAdoption Adoption, OutcomeTotals Outcomes, OutcomeMetering Metering,
    OutcomeReadinessSummary Readiness, OutcomeRegressionSummary Regressions,
    ImmutableArray<OutcomeTemplateSummary> Templates, ImmutableArray<OutcomeSuggestion> Suggestions,
    ImmutableArray<OutcomeTask> Tasks);

public interface IOutcomeSignalSource
{
    int Version { get; }
    Task<ImmutableArray<OutcomeSignal>> ReadAsync(Guid workspace, DateTimeOffset asOfUtc, CancellationToken token);
}
public interface IOutcomeConfirmationAdapter
{
    int Version { get; }
    Task<ImmutableArray<OutcomeSignal>> ReadConfirmationsAsync(Guid workspace, CancellationToken token);
}
/// <summary>Allowlisted aggregate interchange. No member, task, evidence, source label or raw signal is exported.</summary>
public sealed record OutcomeAggregateExport(int Version, Guid DeliveryId, Guid Workspace,
    DateTimeOffset FromUtc, DateTimeOffset ToUtc, DateTimeOffset AsOfUtc, string MetricVersion,
    int EligibleHumans, int ActiveHumans, int AdmittedTasks, int AcceptedTasks,
    int KnownAttempts, int ExpectedAttempts, long KnownTokens, decimal? TokensPerAcceptedTask);
public interface IOutcomeAggregateSink
{
    int Version { get; }
    Task DeliverAsync(OutcomeAggregateExport aggregate, CancellationToken token);
}

/// <summary>Provisioned by the deployment for a specific reporting recipient.</summary>
public interface IRegisteredOutcomeAggregateSink : IOutcomeAggregateSink
{
    Guid Recipient { get; }
}

public interface IOutcomeProjection
{
    int Version { get; }
    OutcomeReport Build(OutcomeQuery query, IEnumerable<OutcomeSignal> signals, IEnumerable<OutcomeMembership> membership);
}
public sealed class DefaultOutcomeProjection : IOutcomeProjection
{
    public int Version => 1;
    public OutcomeReport Build(OutcomeQuery query, IEnumerable<OutcomeSignal> signals, IEnumerable<OutcomeMembership> membership) =>
        OutcomeProjection.Build(query, signals, membership);
}
public sealed record OutcomeMetricDefinition(string Id, int Version, string Unit, string Denominator, string CoverageRule);
public interface IOutcomeMetricCatalog
{
    int Version { get; }
    ImmutableArray<OutcomeMetricDefinition> Definitions { get; }
}
public interface IOutcomeRecommendationRule
{
    int Version { get; }
    string Id { get; }
    ImmutableArray<OutcomeSuggestion> Evaluate(OutcomeReport authorizedReport);
}
