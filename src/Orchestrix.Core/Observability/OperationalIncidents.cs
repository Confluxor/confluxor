using System.Text.Json.Serialization;

namespace Orchestrix.Core.Observability;

[JsonConverter(typeof(JsonStringEnumConverter<OperationalMetric>))]
public enum OperationalMetric
{
    QueueAgeSeconds, ReconciliationBacklog, HeldUsd, SettledUsd, SettlementDiscrepancies,
    FailureRate, VerificationPassRate, FirstPassRate, MeanCostUsd, MeanOutputTokens,
    MeanLatencyMs, OutputTokensPerSecond, RoutingShare, ClarificationRate, ContextBudgetBytes,
    ProviderFailureRate, WorkingSetBytes, StorageFreeBytes, ProcessCpuCores, ServiceUnavailable,
    WorkerUnavailable, DatabaseUnavailable, UnavailableProviders, TelemetryLoss, ExportFailures, SampleFailures,
    Timeouts
}

public sealed record OperationalBaseline(int Version, string Definition, Guid Task, string InputDigest, string Provider,
    string Model, string ModelRevision, DateTimeOffset ReferenceStart, DateTimeOffset ReferenceEnd,
    DateTimeOffset ValidUntil, int ReferenceSamples, decimal Expected, decimal Variation, decimal Threshold, int OutputLimit, string Funding, string QualifiedRuntimeVersion);

/// <summary>Immutable workspace policy version. The policy identity is also the incident fingerprint within its workspace.</summary>
public sealed record OperationalRule(Guid Rule, int Version, OperationalMetric Metric, bool Enabled,
    int WindowSeconds, int MinimumSamples, decimal Threshold, bool AtOrAbove, int Severity, int EscalateSeconds,
    OperationalBaseline? Baseline = null)
{
    public bool Valid(DateTimeOffset now)
    {
        if (Rule == Guid.Empty || Version is < 1 or > 1024 || !Enum.IsDefined(Metric) ||
            WindowSeconds is < 1 or > 8035200 || MinimumSamples is < 1 or > 4096 ||
            Severity is < 1 or > 4 || EscalateSeconds is < 1 or > 2592000 || Threshold < 0) return false;
        if (Baseline is not { } b) return Metric is not (OperationalMetric.MeanCostUsd or OperationalMetric.MeanOutputTokens
            or OperationalMetric.MeanLatencyMs or OperationalMetric.OutputTokensPerSecond or OperationalMetric.RoutingShare
            or OperationalMetric.ContextBudgetBytes or OperationalMetric.ProviderFailureRate);
        return MinimumSamples >= 5 && b.Version == Version && b.Definition == Metric + "/1" && b.Task != Guid.Empty &&
            b.InputDigest is { Length: 64 } && b.InputDigest.All(char.IsAsciiHexDigit) &&
            Identifier(b.Provider) && Identifier(b.Model) && Identifier(b.ModelRevision) && b.QualifiedRuntimeVersion is { Length: 64 } && b.QualifiedRuntimeVersion.All(char.IsAsciiHexDigit) &&
            b.ReferenceStart.Offset == TimeSpan.Zero && b.ReferenceEnd.Offset == TimeSpan.Zero && b.ValidUntil.Offset == TimeSpan.Zero &&
            b.ReferenceStart < b.ReferenceEnd && b.ReferenceEnd <= now && b.ValidUntil > b.ReferenceEnd &&
            b.ReferenceEnd - b.ReferenceStart <= TimeSpan.FromDays(93) && b.ReferenceSamples >= MinimumSamples &&
            b.ReferenceSamples <= 4096 && b.OutputLimit > 0 &&
            Enum.TryParse<ExecutionFunding>(b.Funding, false, out var funding) && Enum.IsDefined(funding) &&
            funding != ExecutionFunding.Unknown && funding.ToString() == b.Funding && b.Expected >= 0 && b.Variation >= 0 && b.Threshold > b.Variation &&
            Metric is OperationalMetric.VerificationPassRate or OperationalMetric.FirstPassRate or OperationalMetric.MeanCostUsd
                or OperationalMetric.MeanOutputTokens or OperationalMetric.MeanLatencyMs or OperationalMetric.OutputTokensPerSecond
                or OperationalMetric.RoutingShare or OperationalMetric.ContextBudgetBytes or OperationalMetric.ProviderFailureRate;
    }

    [JsonIgnore]
    public bool RequiresInstanceGrant => IsInstallationMetric(Metric);

    public static bool IsInstallationMetric(OperationalMetric metric) => metric is OperationalMetric.WorkingSetBytes or OperationalMetric.StorageFreeBytes
        or OperationalMetric.ProcessCpuCores or OperationalMetric.ServiceUnavailable or OperationalMetric.WorkerUnavailable
        or OperationalMetric.DatabaseUnavailable or OperationalMetric.UnavailableProviders or OperationalMetric.TelemetryLoss
        or OperationalMetric.ExportFailures or OperationalMetric.SampleFailures;

    private static bool Identifier(string? value) => value is { Length: > 0 and <= 128 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/' or ':');
}

public sealed record OperationalSample(decimal? Value, int Samples, DateTimeOffset ObservedAt, string CohortState = "Comparable");
public sealed record OperationalIncident(Guid Rule, long Revision, int PolicyVersion, DateTimeOffset EvaluatedAt,
    DateTimeOffset? OpenedAt, string State, int Severity, decimal? ObservedValue, int Samples, string DriftState);
public sealed record IncidentDecision(OperationalIncident Next, string? Transition);
public sealed record IncidentDelivery(Guid Workspace, Guid Rule, long Revision, string Transition, int Severity);
public interface IIncidentNotificationSink
{
    // A successful return acknowledges delivery. Destinations must deduplicate the same workspace/rule/revision.
    Task DeliverAsync(IncidentDelivery notification, CancellationToken token);
}

public static class OperationalIncidentEvaluation
{
    public static IncidentDecision Evaluate(OperationalRule rule, OperationalSample measurement, DateTimeOffset now,
        OperationalIncident? previous)
    {
        if (!rule.Valid(now) || !rule.Enabled || previous is not null && previous.Rule != rule.Rule)
            throw new ArgumentException("Invalid operational rule.");
        if (previous is not null && (now <= previous.EvaluatedAt || rule.Version < previous.PolicyVersion))
            return new(previous, null);
        var active = previous?.State is "Open" or "Escalated" or "Acknowledged";
        var value = measurement.Value;
        var stale = measurement.ObservedAt > now || previous is not null && measurement.ObservedAt < previous.EvaluatedAt || now - measurement.ObservedAt >= TimeSpan.FromSeconds(rule.WindowSeconds);
        var drift = rule.Baseline is { } baseline && now >= baseline.ValidUntil ? "StaleBaseline" :
            measurement.CohortState is "ChangedModelIdentity" or "IncomparableCohort" ? measurement.CohortState :
            measurement.CohortState != "Comparable" || value is null || value < 0 || measurement.Samples < rule.MinimumSamples || stale
                ? "InsufficientEvidence" : "NormalVariation";
        bool? breach = null;
        if (drift == "NormalVariation")
        {
            var direction = rule.AtOrAbove ? 1 : -1;
            if (rule.Baseline is { } b)
            {
                var delta = (value!.Value - b.Expected) * direction;
                drift = delta >= b.Threshold ? "ConfirmedDrift" : delta > b.Variation ? "PossibleDrift" : "NormalVariation";
                breach = drift == "ConfirmedDrift";
            }
            else breach = rule.AtOrAbove ? value >= rule.Threshold : value <= rule.Threshold;
        }

        var nextState = previous?.State ?? "Healthy";
        string? transition = null;
        var opened = previous?.OpenedAt;
        var severity = previous?.Severity ?? rule.Severity;
        if (breach == true)
        {
            if (!active) { nextState = "Open"; transition = "Opened"; opened = now; severity = rule.Severity; }
            else if (nextState == "Open" && now - opened >= TimeSpan.FromSeconds(rule.EscalateSeconds))
            { nextState = "Escalated"; transition = "Escalated"; severity = Math.Min(4, rule.Severity + 1); }
            else if (nextState != "Acknowledged" && severity != (nextState == "Escalated" ? Math.Min(4, rule.Severity + 1) : rule.Severity))
            { severity = nextState == "Escalated" ? Math.Min(4, rule.Severity + 1) : rule.Severity; transition = "SeverityChanged"; }
        }
        else if (active && breach == false)
        { nextState = "Recovered"; transition = "Recovered"; opened = null; severity = rule.Severity; }
        // Configuration changes alone cannot clear an active incident. Require an eligible observation under the new version.
        return new(new(rule.Rule, (previous?.Revision ?? 0) + (transition is null && previous is not null ? 0 : 1),
            rule.Version, now, opened, nextState, severity, value, measurement.Samples, drift), transition);
    }

    public static IncidentDecision? Acknowledge(OperationalIncident current, long expected, DateTimeOffset now)
    {
        if (current.Revision != expected || current.State is not ("Open" or "Escalated") || now < current.EvaluatedAt) return null;
        return new(current with { Revision = current.Revision + 1, State = "Acknowledged", EvaluatedAt = now }, "Acknowledged");
    }
}
