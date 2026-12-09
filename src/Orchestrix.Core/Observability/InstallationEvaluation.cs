namespace Orchestrix.Core.Observability;

public sealed record InstallationEvaluationRule(Guid Rule, int Version, string PolicySha256, bool Drift);

public sealed record InstallationEvaluationPoint(string Metric, string Coverage, DateTimeOffset? EvaluatedAtUtc,
    decimal? Value, int? Samples, string? Classification);

public sealed record InstallationEvaluationPage(DateTimeOffset AsOfUtc, InstallationEvaluationPoint[] Series,
    string SourceSeal, DateTimeOffset? FreshUntilUtc);

public interface IInstallationEvaluationReader
{
    Task<InstallationEvaluationPage?> ReadInstallationEvaluationAsync(Guid workspace, Guid actor,
        InstallationEvaluationRule[] rules, CancellationToken token);
    Task<bool> DeliverInstallationEvaluationAsync(Guid workspace, Guid actor, InstallationEvaluationRule[] rules,
        InstallationEvaluationPage expected, Func<Func<bool>, CancellationToken, Task> deliver, CancellationToken token);
}
