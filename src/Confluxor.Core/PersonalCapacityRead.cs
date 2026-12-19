namespace Confluxor.Core.Scheduling;

public sealed record PersonalCapacityRow(string Scope, string? Provider, string Resource, decimal Capacity,
    decimal Consumed, decimal Reserved, DateTimeOffset? StartsAtUtc, DateTimeOffset? EndsAtUtc);

public sealed record PersonalCapacityOverlay(string Provider, int OriginalOutputTokens, int ConfiguredOutputTokens,
    int MaximumResponseTokens);

public sealed record PersonalCapacityPage(int Version, PersonalCapacityRow[] Accounts, bool HasMore)
{
    public PersonalCapacityOverlay? ConfiguredOutputOverlay { get; init; }
}

public interface IPersonalCapacityReader
{
    Task<PersonalCapacityPage?> ReadPersonalCapacityAsync(Guid deployment, Guid actor, CancellationToken token);
}
