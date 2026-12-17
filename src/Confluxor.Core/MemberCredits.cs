
namespace Confluxor.Core.Scheduling;

public enum MemberCreditChange { EnrolPilot, TopUp, Revoke, SetCeiling }

// USD allowance is an internal limit. The provider account and actual provider cost are independent.
public sealed record MemberCreditCommand(Guid Operation, MemberCreditChange Change, decimal? Usd, string Reason);
public sealed record MemberCreditEvent(Guid Workspace, Guid Member, Guid Actor, MemberCreditCommand Command,
    DateTimeOffset RecordedAt);

// Trusted server composition binds this quote to an exact scheduled work version.
// For paid work MaximumUsd must be the provider-enforced bound; for subscription
// work it is the configured flat allowance debit per confirmed invocation.
public sealed record MemberUsageQuote(string PriceVersion, DateTimeOffset ValidFrom, DateTimeOffset ExpiresAt,
    decimal MaximumUsd, bool Enforceable);

public sealed record MemberCreditBalance(decimal AvailableUsd, decimal ReservedUsd, decimal SettledUsd,
    decimal RevokedUsd, decimal UnresolvedUsd, decimal? HardCeilingUsd);

public sealed partial class SchedulingTransaction
{
    internal static ResourceKey MemberAllowanceUsd { get; } = new(ResourceKind.MemberAllowanceUsd);
    private readonly List<MemberCreditEvent> memberCreditEvents;

    public SchedulingStatus ChangeMemberCredit(Guid workspace, Guid actor, Guid member, MemberCreditCommand command)
    {
        if (!IsWorkspaceAdministrator(workspace, actor) || !IsActiveMember(workspace, member))
            return SchedulingStatus.Denied;
        if (command.Operation == Guid.Empty || !Enum.IsDefined(command.Change) ||
            string.IsNullOrWhiteSpace(command.Reason) || command.Reason.Length > 240 ||
            command.Reason.Any(char.IsControl) || !ValidCreditAmount(command.Change, command.Usd))
            return SchedulingStatus.Denied;

        var amount = command.Usd ?? 50m;
        if (command.Change == MemberCreditChange.EnrolPilot)
            command = command with { Usd = amount };

        var history = CreditHistory(workspace, member);
        if (history.FirstOrDefault(e => e.Command.Operation == command.Operation) is { } prior)
            return prior.Actor == actor && prior.Command == command ? SchedulingStatus.AlreadyApplied : SchedulingStatus.Conflict;
        var grant = history.FirstOrDefault(e => e.Command.Change == MemberCreditChange.EnrolPilot);
        if (command.Change == MemberCreditChange.EnrolPilot)
        {
            if (grant is not null) return SchedulingStatus.AlreadyApplied;
            if (accounts.ContainsKey(command.Operation)) return SchedulingStatus.Conflict;
            var definition = new CapacityDefinition(command.Operation, CapacityScope.Project,
                MemberScope(workspace, member), MemberAllowanceUsd, amount);
            accounts.Add(definition.Id, new(definition, 0, 0));
        }
        else
        {
            if (grant is null) return SchedulingStatus.NotFound;
            var balance = CreditBalance(accounts[grant.Command.Operation], history);
            if (command.Change == MemberCreditChange.Revoke && amount > balance.AvailableUsd ||
                command.Change == MemberCreditChange.TopUp && amount > 1_000_000_000_000m -
                    CreditLimit(accounts[grant.Command.Operation], history))
                return SchedulingStatus.Denied;
        }

        memberCreditEvents.Add(new(workspace, member, actor, command, now));
        WakeCapacityWaiters();
        return SchedulingStatus.Applied;
    }

    public MemberCreditBalance? ReadMemberCredit(Guid workspace, Guid actor, Guid member) =>
        CanReadMemberActivity(workspace, actor, member) ? GetMemberCredit(workspace, member) : null;

    internal bool CanReadMemberActivity(Guid workspace, Guid actor, Guid member) =>
        actor == member && IsActiveMember(workspace, actor) || IsWorkspaceAdministrator(workspace, actor);

    internal bool IsWorkspaceAdministrator(Guid workspace, Guid actor) =>
        FindMembership(workspace, actor) is { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator };

    internal MemberCreditBalance? GetMemberCredit(Guid workspace, Guid member)
    {
        var history = CreditHistory(workspace, member);
        var grant = history.FirstOrDefault(e => e.Command.Change == MemberCreditChange.EnrolPilot);
        return grant is null ? null : CreditBalance(accounts[grant.Command.Operation], history);
    }

    private MemberCreditEvent[] CreditHistory(Guid workspace, Guid member) =>
        memberCreditEvents.Where(e => e.Workspace == workspace && e.Member == member).ToArray();

    private MemberCreditBalance CreditBalance(CapacityAccount account, MemberCreditEvent[] history)
    {
        // The remaining parent commitment excludes child holds and actuals already booked here.
        var reserved = account.Reserved + ImportedRunCommitments(account.Definition);
        return new(Math.Max(0, CreditLimit(account, history) - account.Consumed - reserved),
            reserved, account.Consumed,
            history.Where(e => e.Command.Change == MemberCreditChange.Revoke).Sum(e => e.Command.Usd!.Value),
            reservations.Values.Where(r => r.AccountId == account.Definition.Id &&
                jobs[r.JobId].State == ScheduledState.ReconciliationRequired).Sum(r => r.Held),
            history.LastOrDefault(e => e.Command.Change == MemberCreditChange.SetCeiling)?.Command.Usd);
    }

    private static decimal CreditLimit(CapacityAccount account, MemberCreditEvent[] history) =>
        account.Definition.Limit + history.Sum(e => e.Command.Change switch
        {
            MemberCreditChange.TopUp => e.Command.Usd!.Value,
            MemberCreditChange.Revoke => -e.Command.Usd!.Value,
            _ => 0
        });

    private static string MemberScope(Guid workspace, Guid member) => $"{workspace:N}:{member:N}";

    private static bool ValidCreditAmount(MemberCreditChange change, decimal? usd) =>
        usd is { } value ? IsAllowanceUsd(value) && (value > 0 || change is MemberCreditChange.SetCeiling or MemberCreditChange.EnrolPilot)
            : change is MemberCreditChange.EnrolPilot or MemberCreditChange.SetCeiling;

    internal static bool IsAllowanceUsd(decimal value) =>
        value is >= 0 and <= 1_000_000_000_000m && decimal.Round(value, 6) == value;

    private (bool Required, CapacityAccount? Account, MemberUsageQuote? Quote, MemberCreditEvent[] History) CreditFor(ScheduledJob job)
    {
        var input = clarifications.FirstOrDefault(e => e.JobId == job.Work.Id &&
            e.Kind == ClarificationEventKind.Registered)?.Inputs;
        if (input is null || !TryWorkspace(input.Authority.Scope.Workspace, out var workspace) ||
            !memberCreditEvents.Any(e => e.Workspace == workspace))
            return (false, null, null, []);
        var history = CreditHistory(workspace, input.Authority.Requester);
        var grant = history.FirstOrDefault(e => e.Command.Change == MemberCreditChange.EnrolPilot);
        return (true, grant is null ? null : accounts[grant.Command.Operation], input.UsageQuote, history);
    }

    private bool CurrentQuote(ScheduledJob job, MemberUsageQuote? quote) => CurrentQuote(job, quote, now);

    private static bool CurrentQuote(ScheduledJob job, MemberUsageQuote? quote, DateTimeOffset now)
    {
        if (quote is not { Enforceable: true } || quote.ValidFrom.Offset != TimeSpan.Zero ||
            quote.ExpiresAt.Offset != TimeSpan.Zero || quote.ValidFrom > now || quote.ExpiresAt <= now ||
            !IsAllowanceUsd(quote.MaximumUsd))
            return false;
        var kind = ProviderCostKind(job.Work.Funding);
        if (kind is null) return true;
        var costs = job.Work.Resources.Where(q => q.Resource.Kind == kind).ToArray();
        return costs.Length == 1 && costs[0].Resource.Currency == "USD" && costs[0].Amount == quote.MaximumUsd;
    }

    internal static ResourceKind? ProviderCostKind(ExecutionFunding funding) => funding switch
    {
        ExecutionFunding.MeteredMonetary => ResourceKind.MonetarySpend,
        ExecutionFunding.PrepaidMonetaryCredit => ResourceKind.PrepaidDebit,
        _ => null
    };

    private bool CreditAllowsDispatch(ScheduledJob job)
    {
        var credit = CreditFor(job);
        return !credit.Required || credit.Account is { } account && CurrentQuote(job, credit.Quote) &&
            reservations.ContainsKey((job.Work.Id, job.Lease!.Epoch, account.Definition.Id));
    }

    private static bool MatchesEnrollment(CapacityDefinition definition, MemberCreditEvent enrollment) =>
        definition.Resource == MemberAllowanceUsd && definition.Scope == CapacityScope.Project &&
        definition.ScopeId == MemberScope(enrollment.Workspace, enrollment.Member) &&
        definition.InitialConsumed == 0 && definition.Limit == enrollment.Command.Usd;

    private void ValidateMemberCredits()
    {
        var grants = memberCreditEvents.Where(e => e.Command.Change == MemberCreditChange.EnrolPilot).ToArray();
        if (grants.GroupBy(e => (e.Workspace, e.Member)).Any(g => g.Count() != 1) ||
            memberCreditEvents.GroupBy(e => (e.Workspace, e.Member, e.Command.Operation)).Any(g => g.Count() != 1) ||
            memberCreditEvents.Any(e => FindMembership(e.Workspace, e.Member) is null ||
                FindMembership(e.Workspace, e.Actor) is null || !Enum.IsDefined(e.Command.Change) ||
                !ValidCreditAmount(e.Command.Change, e.Command.Usd) ||
                !grants.Any(g => g.Workspace == e.Workspace && g.Member == e.Member)) ||
            grants.Any(e => !accounts.TryGetValue(e.Command.Operation, out var a) ||
                !MatchesEnrollment(a.Definition, e)) ||
            accounts.Values.Count(a => a.Definition.Resource == MemberAllowanceUsd) != grants.Length)
            throw new InvalidOperationException("Invalid member allowance history.");
        foreach (var row in reservations.Values.Where(r => accounts[r.AccountId].Definition.Resource == MemberAllowanceUsd))
        {
            var credit = CreditFor(jobs[row.JobId]);
            if (credit.Account?.Definition.Id != row.AccountId || credit.Quote?.MaximumUsd != row.Reserved ||
                row.Actual is { } actual && !IsAllowanceUsd(actual))
                throw new InvalidOperationException("Invalid member reservation attribution.");
        }
    }
}
