namespace Orchestrix.Core.Scheduling;

public sealed record FundingCeilingCommand(Guid Operation, Guid Account, long ExpectedVersion, decimal Ceiling);
public sealed record FundingCeilingReceipt(Guid Operation, Guid Account, Guid Actor, Guid Deployment, long Version, decimal Ceiling);
public sealed record FundingCeilingChange(int Status, FundingCeilingReceipt? Receipt = null);

public interface IGlobalFundingCeilings
{
    Task<FundingCeilingChange> SetCeilingAsync(Guid deployment, Guid actor, string grantRevision,
        FundingCeilingCommand command, Func<bool> current, CancellationToken token);
}

public static class GlobalFundingCeilings
{
    public static bool Supported(CapacityDefinition account) => account.Scope == CapacityScope.Global &&
        account.ScopeId == null && account.TaskProjectId == null && account.Resource.Currency == "USD" && account.Resource.QuotaWindow == null &&
        account.Resource.Kind is ResourceKind.MonetarySpend or ResourceKind.PrepaidDebit;

    public static FundingCeilingChange Decide(Guid deployment, Guid actor, FundingCeilingCommand command, GlobalFundingAccount? account,
        FundingCeilingReceipt? previous, FundingCeilingReceipt? replay)
    {
        if (deployment == Guid.Empty || actor == Guid.Empty || command.Operation == Guid.Empty || command.Account == Guid.Empty ||
            command.ExpectedVersion < 0 || command.ExpectedVersion == long.MaxValue ||
            command.Ceiling < 0 || decimal.Round(command.Ceiling, 6) != command.Ceiling) return new(400);
        if (account == null || account.Id != command.Account || account.Currency != "USD" || account.QuotaWindow != null ||
            account.Resource is not (ResourceKind.MonetarySpend or ResourceKind.PrepaidDebit)) return new(404);
        if (replay != null)
            return replay.Operation == command.Operation && replay.Deployment == deployment && replay.Actor == actor && replay.Account == command.Account &&
                replay.Version == command.ExpectedVersion + 1 && replay.Ceiling == command.Ceiling ? new(200, replay) : new(409);
        if (previous != null && previous.Deployment != deployment || (previous?.Version ?? 0) != command.ExpectedVersion)
            return new(409);
        if (command.Ceiling > account.DeclaredCeiling || account.Consumed > command.Ceiling ||
            account.Reserved > command.Ceiling - account.Consumed) return new(422);
        return new(201, new(command.Operation, command.Account, actor, deployment, command.ExpectedVersion + 1, command.Ceiling));
    }
}
