using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Confluxor.Core.Scheduling;

public sealed record PersonalProviderFunding(string Id, ExecutionFunding Funding);

/// <summary>An explicitly approved personal deployment plan. It grants no provider or project authority.</summary>
public sealed record PersonalExecutionProvisioning(Guid Operation, Guid Workspace, Guid Owner,
    decimal MemberUsd, ImmutableArray<PersonalProviderFunding> Providers, ImmutableArray<CapacityDefinition> Capacity)
{
    public bool Valid => Operation != Guid.Empty && Workspace != Guid.Empty && Owner != Guid.Empty &&
        SchedulingTransaction.IsAllowanceUsd(MemberUsd) &&
        Providers is { IsDefault: false, Length: > 0 and <= 16 } &&
        Providers.All(provider => provider is { Id.Length: > 0 and <= 128 } &&
            Enum.IsDefined(provider.Funding) && provider.Funding != ExecutionFunding.Unknown) &&
        (MemberUsd == 0 || Providers.Any(provider => provider.Funding != ExecutionFunding.Local)) &&
        Providers.Select(provider => provider.Id).Distinct(StringComparer.Ordinal).Count() == Providers.Length &&
        Capacity is { IsDefault: false, Length: > 0 and <= 65 } &&
        Capacity.All(account => account is { Id: var id, Limit: > 0, InitialConsumed: 0, StartsAt: null, EndsAt: null,
            TaskProjectId: null } &&
            id != Guid.Empty && id != Operation && (account.Scope switch
            {
                CapacityScope.Global => account.ScopeId is null,
                CapacityScope.Provider => account.ScopeId is { Length: > 0 and <= 128 } provider &&
                    provider.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'),
                _ => false
            }) && account.Resource is { Currency: null, QuotaWindow: null } &&
            decimal.Truncate(account.Limit) == account.Limit && (account.Resource.Kind switch
            {
                ResourceKind.ConcurrentExecutions or ResourceKind.LocalComputeSlots => account.Limit <= 32,
                ResourceKind.InputTokens or ResourceKind.OutputTokens or ResourceKind.TotalTokens => account.Limit <= 100_000_000,
                _ => false
            })) && Capacity.Select(account => account.Id).Distinct().Count() == Capacity.Length &&
        Capacity.Select(account => (account.Scope, account.ScopeId, account.Resource)).Distinct().Count() == Capacity.Length &&
        HasComputePair(CapacityScope.Global, null) &&
        Capacity.Where(account => account.Scope == CapacityScope.Provider)
            .All(account => Providers.Any(provider => provider.Id == account.ScopeId)) &&
        Providers.All(provider => HasComputePair(CapacityScope.Provider, provider.Id));

    private bool HasComputePair(CapacityScope scope, string? provider) =>
        Capacity.Any(account => account.Scope == scope && account.ScopeId == provider &&
            account.Resource.Kind == ResourceKind.ConcurrentExecutions) &&
        Capacity.Any(account => account.Scope == scope && account.ScopeId == provider &&
            account.Resource.Kind == ResourceKind.OutputTokens);

    private string ApprovalDigest()
    {
        using var data = new MemoryStream();
        using (var writer = new BinaryWriter(data, Encoding.UTF8, true))
        {
            writer.Write("personal-execution-provisioning/v1");
            writer.Write(Workspace.ToByteArray());
            writer.Write(Owner.ToByteArray());
            writer.Write(MemberUsd.ToString("G29", CultureInfo.InvariantCulture));
            writer.Write(Providers.Length);
            foreach (var provider in Providers.OrderBy(provider => provider.Id, StringComparer.Ordinal))
            {
                writer.Write(provider.Id);
                writer.Write((int)provider.Funding);
            }
            writer.Write(Capacity.Length);
            foreach (var account in Capacity.OrderBy(account => account.Id))
            {
                writer.Write(account.Id.ToByteArray());
                writer.Write((int)account.Scope);
                writer.Write(account.ScopeId ?? "");
                writer.Write((int)account.Resource.Kind);
                writer.Write(account.Limit.ToString("G29", CultureInfo.InvariantCulture));
            }
        }
        return Convert.ToHexStringLower(SHA256.HashData(data.GetBuffer().AsSpan(0, (int)data.Length)));
    }

    // The production store owns transaction rollback if any precondition or existing binding differs.
    public SchedulingStatus Apply(SchedulingTransaction transaction)
    {
        if (!Valid || !transaction.IsWorkspaceAdministrator(Workspace, Owner))
            return SchedulingStatus.Denied;
        var snapshot = transaction.Snapshot;
        if (snapshot.MembershipEvents.Any(entry => entry.Membership.Workspace != Workspace))
            return SchedulingStatus.Denied;
        var enrolment = snapshot.MemberCreditEvents.FirstOrDefault(entry => entry.Workspace == Workspace &&
            entry.Member == Owner && entry.Command.Change == MemberCreditChange.EnrolPilot);
        var command = new MemberCreditCommand(Operation, MemberCreditChange.EnrolPilot, MemberUsd, "Approved personal execution provisioning " + ApprovalDigest());
        if (enrolment is not null && (enrolment.Actor != Owner || enrolment.Command != command))
            return SchedulingStatus.Conflict;
        if (MemberUsd == 0 && snapshot.MemberCreditEvents.Any(entry => entry.Workspace == Workspace && entry.Member == Owner &&
            entry.Command is { Change: MemberCreditChange.TopUp, Usd: > 0 }))
            return SchedulingStatus.Conflict;
        if (Capacity.Any(desired => snapshot.Accounts.Any(existing =>
            (existing.Definition.Id == desired.Id ||
             existing.Definition.Scope == desired.Scope && existing.Definition.ScopeId == desired.ScopeId &&
             existing.Definition.Resource == desired.Resource) && existing.Definition != desired)))
            return SchedulingStatus.Conflict;
        // Check the enrolment identity before applying any part of the plan.
        if (enrolment is null && snapshot.Accounts.Any(account => account.Definition.Id == Operation))
            return SchedulingStatus.Conflict;
        var credit = transaction.ChangeMemberCredit(Workspace, Owner, Owner, command);
        if (credit is not (SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied)) return credit;
        var changed = credit == SchedulingStatus.Applied;
        foreach (var account in Capacity)
        {
            var result = transaction.Configure(account).Status;
            if (result is not (SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied)) return result;
            changed |= result == SchedulingStatus.Applied;
        }
        return changed ? SchedulingStatus.Applied : SchedulingStatus.AlreadyApplied;
    }
}
