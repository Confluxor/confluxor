using System.Collections.Immutable;

namespace Orchestrix.Core.Scheduling;

public enum FundingAllocationAction { Create = 1, Transfer, Reverse }

public sealed record FundingAllocationPool(Guid Account, ResourceKind Resource, ImmutableArray<Guid> Workspaces)
{
    public bool Valid => Account != Guid.Empty && Resource is ResourceKind.MonetarySpend or ResourceKind.PrepaidDebit &&
        !Workspaces.IsDefaultOrEmpty && Workspaces.Length <= 64 && Workspaces.All(id => id != Guid.Empty) &&
        Workspaces.Distinct().Count() == Workspaces.Length;

    internal static bool Supports(CapacityDefinition definition) => definition.WorkspaceFundingOwner.HasValue &&
        definition.Resource is { Kind: ResourceKind.MonetarySpend or ResourceKind.PrepaidDebit, Currency: "USD", QuotaWindow: null };
}

public sealed record FundingAllocationCommand(Guid Operation, long ExpectedVersion, FundingAllocationAction Action,
    Guid? From, Guid? To, decimal Amount, long? SourceVersion = null)
{
    public bool Valid => Operation != Guid.Empty && ExpectedVersion is >= 0 and < long.MaxValue && Action switch
    {
        FundingAllocationAction.Create => From is null && To is { } to && to != Guid.Empty && ValidAmount && SourceVersion is null,
        FundingAllocationAction.Transfer => From is { } from && from != Guid.Empty && To is { } to &&
            to != Guid.Empty && from != to && ValidAmount && SourceVersion is null,
        FundingAllocationAction.Reverse => From is null && To is null && Amount == 0 && SourceVersion is > 0,
        _ => false
    };

    private bool ValidAmount => Amount is > 0 and <= 1_000_000_000_000_000_000_000_000m && decimal.Round(Amount, 6) == Amount;
}

public sealed record FundingAllocationBalance(Guid Workspace, Guid Account, decimal Limit, decimal Consumed, decimal Held);
public sealed record FundingAllocationEffect(Guid Workspace, Guid Account, decimal Before, decimal After);
public sealed record FundingAllocationReceipt(Guid Pool, Guid Deployment, Guid Actor, long Version,
    FundingAllocationCommand Command, FundingAllocationEffect[] Effects);
public sealed record FundingAllocationPage(Guid Pool, ResourceKind Resource, decimal Ceiling, long Version, DateTimeOffset AsOfUtc,
    FundingAllocationBalance[] Allocations, Guid[] EligibleWorkspaces, FundingAllocationReceipt? Latest);
public sealed record FundingAllocationResult(int Status, FundingAllocationReceipt? Receipt = null);

public interface IFundingAllocations
{
    Task<FundingAllocationPage?> ReadFundingAllocationsAsync(Guid deployment, Guid actor, FundingAllocationPool pool,
        Func<bool> current, CancellationToken token);
    Task<FundingAllocationResult> ChangeFundingAllocationsAsync(Guid deployment, Guid actor, string grantRevision,
        FundingAllocationPool pool, FundingAllocationCommand command, Func<bool> current, CancellationToken token);
}

public static class FundingAllocationPolicy
{
    public static FundingAllocationResult Decide(Guid deployment, Guid actor, FundingAllocationPool pool,
        FundingAllocationCommand command, decimal ceiling, IReadOnlyList<FundingAllocationBalance> balances,
        FundingAllocationReceipt? latest, FundingAllocationReceipt? replay, IReadOnlySet<Guid> authorized)
    {
        if (!pool.Valid || deployment == Guid.Empty || actor == Guid.Empty || !command.Valid) return new(400);
        bool Permitted(Guid workspace) => pool.Workspaces.Contains(workspace) && authorized.Contains(workspace);
        if (replay != null)
            return replay.Pool == pool.Account && replay.Deployment == deployment && replay.Actor == actor &&
                replay.Command == command && replay.Effects.All(effect => Permitted(effect.Workspace)) ? new(200, replay) : new(409);
        if ((latest?.Version ?? 0) != command.ExpectedVersion || latest != null && latest.Deployment != deployment) return new(409);

        FundingAllocationBalance? Find(Guid workspace) => balances.SingleOrDefault(row => row.Workspace == workspace);
        FundingAllocationEffect[] effects;
        switch (command.Action)
        {
            case FundingAllocationAction.Create:
                if (!Permitted(command.To!.Value)) return new(404);
                if (Find(command.To.Value) != null || balances.Count >= 64) return new(409);
                effects = [new(command.To.Value, command.Operation, 0, command.Amount)];
                break;
            case FundingAllocationAction.Transfer:
                if (!Permitted(command.From!.Value) || !Permitted(command.To!.Value)) return new(404);
                var from = Find(command.From.Value);
                var to = Find(command.To.Value);
                if (from == null || to == null) return new(409);
                effects = [new(from.Workspace, from.Account, from.Limit, from.Limit - command.Amount),
                    new(to.Workspace, to.Account, to.Limit, to.Limit + command.Amount)];
                break;
            case FundingAllocationAction.Reverse:
                if (latest == null || latest.Version != command.SourceVersion || latest.Command.Action == FundingAllocationAction.Reverse)
                    return new(409);
                if (!latest.Effects.All(effect => Permitted(effect.Workspace))) return new(404);
                effects = latest.Effects.Select(effect => effect with { Before = effect.After, After = effect.Before }).ToArray();
                break;
            default:
                return new(400);
        }
        if (effects.Any(effect => effect.After < 0 || Find(effect.Workspace) is { } balance &&
                (effect.Before != balance.Limit || effect.After < balance.Consumed || effect.After - balance.Consumed < balance.Held)) ||
            balances.Sum(row => row.Limit) + effects.Sum(effect => effect.After - effect.Before) > ceiling)
            return new(422);
        return new(201, new(pool.Account, deployment, actor, command.ExpectedVersion + 1, command, effects));
    }
}
