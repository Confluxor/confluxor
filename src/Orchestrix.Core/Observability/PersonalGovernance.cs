namespace Orchestrix.Core.Observability;

public sealed record PersonalGovernanceDecision(Guid Request, GovernanceRule Rule, GovernanceOutcome Outcome, DateTimeOffset ObservedAtUtc);
public sealed record PersonalGovernancePage(OperationalRunTarget Target, IReadOnlyList<PersonalGovernanceDecision> Rows, DateTimeOffset Watermark, Guid? NextAfter);

public interface IPersonalGovernanceReader : IGovernanceDecisionJournal
{
    Task<PersonalGovernancePage?> ReadPersonalGovernanceAsync(Guid workspace, Guid actor, Guid task, Guid run,
        Guid after, int limit, CancellationToken token);
    Task<bool> DeliverWithCurrentAuthorityAsync(OperationalDisclosure disclosure, ReadOnlyMemory<byte> payload,
        Func<bool> currentIdentity, Func<Func<bool>, CancellationToken,Task> write, CancellationToken token) =>
        DeliverOperationalResponseAsync(disclosure, payload, currentIdentity, ct => write(currentIdentity, ct), token);

    Task<bool> DeliverOperationalResponseAsync(OperationalDisclosure disclosure, ReadOnlyMemory<byte> payload,
        Func<bool> currentIdentity, Func<CancellationToken,Task> write, CancellationToken token);
}
