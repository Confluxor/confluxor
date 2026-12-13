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
    public ImmutableArray<CapacityDefinition> MeteredCapacity { get; init; } = [];
    public CapacityDefinition? WorkspaceMeteredCapacity { get; init; }

    public bool Valid => Operation != Guid.Empty && Workspace != Guid.Empty && Owner != Guid.Empty &&
        SchedulingTransaction.IsAllowanceUsd(MemberUsd) &&
        ExecutionComputeProvisioning.Valid(Providers, Capacity) &&
        (MemberUsd == 0 || Providers.Any(provider => provider.Funding != ExecutionFunding.Local)) &&
        Capacity.All(account => account.Id != Operation) && ValidMeteredCapacity() && ValidWorkspaceMeteredCapacity();

    private bool ValidMeteredCapacity()
    {
        if (MeteredCapacity.IsDefault) return false;
        if (MeteredCapacity.IsEmpty) return true;
        var metered = Providers.Where(provider => provider.Funding == ExecutionFunding.MeteredMonetary)
            .Select(provider => provider.Id).ToHashSet(StringComparer.Ordinal);
        return MemberUsd > 0 && metered.Count > 0 && MeteredCapacity.Length == metered.Count + 1 &&
            MeteredCapacity.Select(account => account?.ScopeId).Distinct(StringComparer.Ordinal).Count() == MeteredCapacity.Length &&
            MeteredCapacity.Select(account => account?.Id).Distinct().Count() == MeteredCapacity.Length &&
            MeteredCapacity.Count(account => account?.Scope == CapacityScope.Global) == 1 &&
            MeteredCapacity.All(account => account is { Id: var id, Limit: > 0, InitialConsumed: 0, StartsAt: null, EndsAt: null,
                TaskProjectId: null, Resource: { Kind: ResourceKind.MonetarySpend, Currency: "USD", QuotaWindow: null } } &&
                account.Limit <= MemberUsd && SchedulingTransaction.IsAllowanceUsd(account.Limit) &&
                id != Guid.Empty && id != Operation && Capacity.All(compute => compute.Id != id) &&
                (account.Scope == CapacityScope.Global && account.ScopeId is null ||
                 account.Scope == CapacityScope.Provider && account.ScopeId is { } provider && metered.Contains(provider)));
    }

    private bool ValidWorkspaceMeteredCapacity() => WorkspaceMeteredCapacity is not { } workspace ||
        !MeteredCapacity.IsDefaultOrEmpty &&
        workspace == CapacityDefinition.WorkspaceFunding(workspace.Id, Workspace, new(ResourceKind.MonetarySpend, "USD"), workspace.Limit) &&
        workspace.Id != Guid.Empty && workspace.Id != Operation && workspace.Limit > 0 && workspace.Limit <= MemberUsd &&
        SchedulingTransaction.IsAllowanceUsd(workspace.Limit) &&
        MeteredCapacity.Any(account => account.Scope == CapacityScope.Global && account.Limit >= workspace.Limit) &&
        !MeteredCapacity.Any(account => account.Id == workspace.Id) && !Capacity.Any(account => account.Id == workspace.Id);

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
            if (!MeteredCapacity.IsEmpty)
            {
                writer.Write("metered-usd/v1");
                writer.Write(MeteredCapacity.Length);
                foreach (var account in MeteredCapacity.OrderBy(account => account.Id))
                {
                    writer.Write(account.Id.ToByteArray());
                    writer.Write((int)account.Scope);
                    writer.Write(account.ScopeId ?? "");
                    writer.Write(account.Limit.ToString("G29", CultureInfo.InvariantCulture));
                }
            }
            if (WorkspaceMeteredCapacity is { } workspace)
            {
                writer.Write("workspace-metered-usd/v1");
                writer.Write(workspace.Id.ToByteArray());
                writer.Write(workspace.Limit.ToString("G29", CultureInfo.InvariantCulture));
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
        var funding = WorkspaceMeteredCapacity is { } workspace ? MeteredCapacity.Add(workspace) : MeteredCapacity;
        var accounts = Capacity.AddRange(funding);
        if (ExecutionComputeProvisioning.Conflicts(snapshot, accounts) ||
            funding.Any(desired => !snapshot.Accounts.Any(account => account.Definition == desired)) &&
            snapshot.Jobs.Any(job => job.State is ScheduledState.Leased or ScheduledState.Dispatching or ScheduledState.ReconciliationRequired))
            return SchedulingStatus.Conflict;
        // Check the enrolment identity before applying any part of the plan.
        if (enrolment is null && snapshot.Accounts.Any(account => account.Definition.Id == Operation))
            return SchedulingStatus.Conflict;
        var credit = transaction.ChangeMemberCredit(Workspace, Owner, Owner, command);
        if (credit is not (SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied)) return credit;
        var provisioned = ExecutionComputeProvisioning.Apply(transaction, accounts);
        return provisioned == SchedulingStatus.AlreadyApplied ? credit : provisioned;
    }
}
