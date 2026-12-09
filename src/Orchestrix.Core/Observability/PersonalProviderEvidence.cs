namespace Orchestrix.Core.Observability;

public sealed record PersonalProviderEvidence(Guid Job, Guid Dispatch, string? Provider, string? Model,
    string? ModelRevision, ExecutionStatus? ProviderOutcome, DateTimeOffset ObservedAtUtc);

public sealed record PersonalProviderEvidencePage(OperationalRunTarget Target, IReadOnlyList<PersonalProviderEvidence> Rows,
    DateTimeOffset Watermark);

public interface IPersonalProviderEvidenceReader : IPersonalGovernanceReader
{
    Task<PersonalProviderEvidencePage?> ReadPersonalProviderEvidenceAsync(Guid workspace, Guid actor, Guid task, Guid run,
        CancellationToken token);
}
