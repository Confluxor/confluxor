namespace Orchestrix.Core.Observability;

/// <summary>A confirmed, directly attributed verifier failure on the recipient's exact engineering run.</summary>
public sealed record PersonalIncident(Guid Job, Guid Evidence, DateTimeOffset ObservedAtUtc);
public sealed record PersonalIncidentPage(OperationalRunTarget Target, IReadOnlyList<PersonalIncident> Rows,
    DateTimeOffset Watermark, bool Truncated);

public interface IPersonalIncidentReader : IPersonalGovernanceReader
{
    Task<PersonalIncidentPage?> ReadPersonalIncidentsAsync(Guid workspace, Guid actor, Guid task, Guid run,
        CancellationToken token);
}
