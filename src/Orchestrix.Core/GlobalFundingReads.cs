namespace Orchestrix.Core.Scheduling;

/// <summary>Installation-level accounting rows only. No member, project, task or provider activity.</summary>
public sealed record GlobalFundingAccount(Guid Id, ResourceKind Resource, string? Currency, string? QuotaWindow,
    decimal Ceiling, decimal Consumed, decimal Reserved, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt)
{
    public decimal DeclaredCeiling { get; init; } = Ceiling;
    public long Version { get; init; }
    public Guid? ManagingDeployment { get; init; }
}

public interface IGlobalFundingReader
{
    Task<IReadOnlyList<GlobalFundingAccount>> ReadGlobalFundingAsync(Guid after, int limit, CancellationToken token);
}
