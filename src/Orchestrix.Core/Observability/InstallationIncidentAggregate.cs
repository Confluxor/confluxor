namespace Orchestrix.Core.Observability;

public enum InstallationIncidentCoverage
{
    Current, Unavailable, AwaitingEvaluation, Stale, InsufficientEvidence, CapacityExceeded
}

public sealed record InstallationIncidentAggregate(DateTimeOffset AsOfUtc, InstallationIncidentCoverage Coverage,
    int? Active, string SourceSeal, DateTimeOffset? FreshUntilUtc)
{
    public static TimeSpan EvaluationWindow { get; } = TimeSpan.FromMinutes(2);
}

public interface IInstallationIncidentReader
{
    Task<InstallationIncidentAggregate> ReadInstallationIncidentsAsync(Guid operationsWorkspace, CancellationToken token);

    Task<bool> DeliverInstallationIncidentsAsync(Guid operationsWorkspace, InstallationIncidentAggregate expected,
        Func<Func<bool>, CancellationToken, Task> deliver, CancellationToken token);
}
