using Orchestrix.Core.Observability;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string IncidentsRead = "installation.incidents.read";
    internal const string IncidentsScope = "platform:incidents:read";
    internal const string IncidentsPath = "/api/v1/platform/observability/incidents";

    internal sealed record IncidentSeries(string Name, int? Value);
    internal sealed record IncidentPage(int Version, string Scope, IncidentSeries[] Series, string Unit,
        DateTimeOffset FromUtc, DateTimeOffset UntilUtc, DateTimeOffset AsOfUtc, string Coverage, string Suppression,
        string[] EvidenceLinks);

    internal static IncidentPage ProjectIncidents(InstallationIncidentAggregate aggregate)
    {
        var coverage = aggregate.Coverage switch
        {
            InstallationIncidentCoverage.Current => "current",
            InstallationIncidentCoverage.AwaitingEvaluation => "awaiting-evaluation",
            InstallationIncidentCoverage.Stale => "stale",
            InstallationIncidentCoverage.InsufficientEvidence => "insufficient-evidence",
            InstallationIncidentCoverage.CapacityExceeded => "capacity-exceeded",
            _ => "unavailable"
        };
        return new(1, "installation", [new("active-incidents", aggregate.Active)], "incidents",
            aggregate.AsOfUtc - InstallationIncidentAggregate.EvaluationWindow, aggregate.AsOfUtc, aggregate.AsOfUtc,
            coverage, aggregate.Active == null ? "withheld" : "none", []);
    }
}
