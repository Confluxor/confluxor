namespace Confluxor.Core.Scheduling;

public sealed partial class SchedulingTransaction
{
    private static readonly ResourceKey MeteredUsd = new(ResourceKind.MonetarySpend, "USD");

    // The registered parent graph is the durable whole-run commitment. The parent
    // itself runs only local checks. Child lease holds and actuals replace portions
    // of the commitment in the same accounting transaction, including on recovery.
    internal SchedulingResult? CheckImportedRunFunding(ScheduledWork work, ScheduledStepInputs inputs)
    {
        if (inputs.StageGraph?.QualifiedIntentGrant is null ||
            inputs.EngineeringIntent is not { MaximumAllowanceUsd: > 0 } binding || jobs.ContainsKey(work.Id))
            return null;

        var metered = ApplicableAccounts(work with { Funding = ExecutionFunding.MeteredMonetary }, binding.Intent.Workspace)
            .Where(account => account.Definition.Resource.Kind == ResourceKind.MonetarySpend).ToArray();
        if (metered.Any(account => account.Definition.Resource != MeteredUsd ||
                account.Definition.StartsAt is not null || account.Definition.EndsAt is not null) ||
            !metered.Any(account => account.Definition.Scope == CapacityScope.Global) ||
            !metered.Any(account => account.Definition.Scope == CapacityScope.Provider) ||
            !metered.Any(account => account.Definition.WorkspaceFundingOwner == binding.Intent.Workspace))
            return new(SchedulingStatus.Denied, SchedulingReason.MissingCapacity) { RefusedResource = MeteredUsd };
        foreach (var account in metered)
            if (binding.MaximumAllowanceUsd > ImportedFundingAvailable(account, work))
                return new(SchedulingStatus.Denied, SchedulingReason.CapacityExhausted)
                    { RefusedResource = MeteredUsd, RefusalScope = account.Definition.Scope };

        var history = CreditHistory(binding.Intent.Workspace, binding.Intent.Principal);
        if (history.FirstOrDefault(entry => entry.Command.Change == MemberCreditChange.EnrolPilot) is not { } grant ||
            !accounts.TryGetValue(grant.Command.Operation, out var member))
            return new(SchedulingStatus.Denied, SchedulingReason.MissingCapacity) { RefusedResource = MemberAllowanceUsd };
        if (binding.MaximumAllowanceUsd > ImportedMemberFundingAvailable(member, history, work))
            return new(SchedulingStatus.Denied, SchedulingReason.CapacityExhausted) { RefusedResource = MemberAllowanceUsd };
        return null;
    }

    private decimal ImportedFundingAvailable(CapacityAccount account, ScheduledWork claimant) =>
        account.EffectiveLimit - account.Consumed - account.Reserved - ImportedRunCommitments(account.Definition, claimant);

    private decimal ImportedMemberFundingAvailable(CapacityAccount account, MemberCreditEvent[] history, ScheduledWork claimant)
    {
        var ceiling = history.LastOrDefault(entry => entry.Command.Change == MemberCreditChange.SetCeiling)?.Command.Usd;
        var limit = CreditLimit(account, history);
        return Math.Min(limit, ceiling ?? limit) - account.Consumed - account.Reserved -
            ImportedRunCommitments(account.Definition, claimant);
    }

    private decimal ImportedRunCommitments(CapacityDefinition account, ScheduledWork? claimant = null)
    {
        if (account.Resource != MeteredUsd && account.Resource != MemberAllowanceUsd) return 0;
        TryGeneratedStage(claimant?.WorkReference ?? "", out var claimantParent, out _, out var claimantRole);
        decimal committed = 0;
        foreach (var registration in clarifications.Where(entry => entry.Kind == ClarificationEventKind.Registered))
        {
            if (registration.Inputs.StageGraph is not { QualifiedIntentGrant: not null } graph ||
                graph.QualifiedGrantExpiresAt <= now ||
                registration.Inputs.EngineeringIntent is not { MaximumAllowanceUsd: > 0 } binding ||
                jobs[registration.JobId] is { State: ScheduledState.Completed or ScheduledState.Cancelled or ScheduledState.Rejected })
                continue;

            var intent = binding.Intent;
            var parent = jobs[registration.JobId].Work;
            var applies = account.Resource == MemberAllowanceUsd
                ? account.ScopeId == MemberScope(intent.Workspace, intent.Principal)
                : MatchesScope(account, parent, intent.Workspace);
            if (!applies) continue;

            decimal remaining = binding.MaximumAllowanceUsd;
            foreach (var child in jobs.Values.Where(job =>
                TryGeneratedStage(job.Work.WorkReference, out var id, out _, out _) && id == parent.Id))
            {
                remaining -= reservations.Values.Where(row => row.JobId == child.Work.Id && row.AccountId == account.Id)
                    .Sum(row => row.Held + (row.Actual ?? 0));
            }
            if (parent.Id == claimantParent && graph.Find(claimantRole) is { } stage)
                remaining -= stage.MaximumUsd;
            committed += Math.Max(0, remaining);
        }
        return committed;
    }
}
