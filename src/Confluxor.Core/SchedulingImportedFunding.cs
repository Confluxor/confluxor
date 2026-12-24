using Confluxor.Core.Workflows;

namespace Confluxor.Core.Scheduling;

public sealed partial class SchedulingTransaction
{
    private static readonly ResourceKey MeteredUsd = new(ResourceKind.MonetarySpend, "USD");
    private static readonly ResourceKey ImportedOutputTokens = new(ResourceKind.OutputTokens);

    // The registered parent graph is the durable whole-run commitment. The parent
    // itself runs only local checks. Child lease holds and actuals replace portions
    // of the commitment in the same accounting transaction, including on recovery.
    internal SchedulingResult? CheckImportedRunFunding(ScheduledWork work, ScheduledStepInputs inputs)
    {
        if (inputs.StageGraph is not { QualifiedIntentGrant: not null } graph ||
            inputs.EngineeringIntent is not { } binding || jobs.ContainsKey(work.Id))
            return null;

        // The approved USD allowance covers exactly one revision round, so further rounds never exceed it.
        if (binding.MaximumAllowanceUsd > 0 && RevisionRounds(binding) > 1)
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        if (graph.HasProviderManagedSubscriptionCompute())
            return CheckImportedOutputCapacity(work, graph, binding, binding.Intent.Principal);
        if (binding.MaximumAllowanceUsd <= 0) return null;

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
        return graph.HasQualifiedPair() ? CheckImportedOutputCapacity(work, graph, binding) : null;
    }

    private SchedulingResult? CheckImportedOutputCapacity(ScheduledWork work, EngineeringStageGraph graph,
        EngineeringIntentExecution binding, Guid? personalOwner = null)
    {
        var workspace = binding.Intent.Workspace;
        var providers = graph.Grants.Select(stage => stage.Provider).Append(work.ProviderId).Distinct(StringComparer.Ordinal);
        var output = accounts.Values.Where(account => account.Definition.Resource == ImportedOutputTokens &&
            providers.Any(provider => MatchesScope(account.Definition, work with { ProviderId = provider }, workspace))).ToArray();
        if (MissingPeriod(output) || !output.Any(account => Active(account.Definition) &&
                account.Definition.Scope == CapacityScope.Global) ||
            providers.Any(provider => !output.Any(account => Active(account.Definition) &&
                account.Definition.Scope == CapacityScope.Provider && account.Definition.ScopeId == provider)))
            return new(SchedulingStatus.Denied, SchedulingReason.MissingCapacity) { RefusedResource = ImportedOutputTokens };

        foreach (var account in output.Where(account => Active(account.Definition)))
        {
            if (account.Definition.EndsAt is { } ends && ends < graph.QualifiedGrantExpiresAt)
                return new(SchedulingStatus.Denied, SchedulingReason.MissingCapacity)
                    { RefusedResource = ImportedOutputTokens, RefusalScope = account.Definition.Scope };
            if (ImportedOutputDemand(account.Definition, work, graph, binding) > ImportedFundingAvailable(account, work) +
                PersonalOutputIncrement(account, work, workspace, personalOwner, personalOwner.HasValue,
                    graph.Grants.Max(stage => stage.MaximumOutputTokens)))
                return new(SchedulingStatus.Denied, SchedulingReason.CapacityExhausted)
                    { RefusedResource = ImportedOutputTokens, RefusalScope = account.Definition.Scope };
        }
        return null;
    }

    private static decimal ImportedOutputDemand(CapacityDefinition account, ScheduledWork parent,
        EngineeringStageGraph graph, EngineeringIntentExecution binding) =>
        (MatchesScope(account, parent, binding.Intent.Workspace) ? OutputDemand(parent) : 0) +
        graph.Grants.Where(stage => MatchesScope(account, parent with { ProviderId = stage.Provider }, binding.Intent.Workspace))
            .Sum(stage => (decimal)stage.MaximumOutputTokens *
                (stage.Role is "author-revision" or "review-revision" ? Math.Max(1, RevisionRounds(binding)) : 1));

    private static int RevisionRounds(EngineeringIntentExecution binding) =>
        binding.Intent.Policy.BuildPolicy?.MaximumRevisionRounds ?? 1;

    private static decimal OutputDemand(ScheduledWork work) =>
        work.Resources.FirstOrDefault(resource => resource.Resource == ImportedOutputTokens)?.Amount ?? 0;

    private decimal ImportedFundingAvailable(CapacityAccount account, ScheduledWork claimant) =>
        account.EffectiveLimit - account.EffectiveCommitted - account.Reserved - ImportedRunCommitments(account.Definition, claimant);

    private decimal ImportedMemberFundingAvailable(CapacityAccount account, MemberCreditEvent[] history, ScheduledWork claimant)
    {
        var ceiling = history.LastOrDefault(entry => entry.Command.Change == MemberCreditChange.SetCeiling)?.Command.Usd;
        var limit = CreditLimit(account, history);
        return Math.Min(limit, ceiling ?? limit) - account.EffectiveCommitted - account.Reserved -
            ImportedRunCommitments(account.Definition, claimant);
    }

    private decimal ImportedRunCommitments(CapacityDefinition account, ScheduledWork? claimant = null)
    {
        var output = account.Resource == ImportedOutputTokens;
        if (!output && account.Resource != MeteredUsd && account.Resource != MemberAllowanceUsd) return 0;
        TryGeneratedStage(claimant?.WorkReference ?? "", out var claimantParent, out _, out var claimantRole);
        decimal committed = 0;
        foreach (var registration in clarifications.Where(IsBuildAuthorityCheckpoint)
                     .GroupBy(entry => entry.JobId).Select(group => group.Last()))
        {
            if (registration.Inputs.StageGraph is not { QualifiedIntentGrant: not null } graph ||
                graph.QualifiedGrantExpiresAt <= now ||
                registration.Inputs.EngineeringIntent is not { } binding ||
                jobs[registration.JobId] is { State: ScheduledState.Completed or ScheduledState.Cancelled or ScheduledState.Rejected })
                continue;

            var intent = binding.Intent;
            var parent = jobs[registration.JobId].Work;
            if (output)
            {
                if (!graph.HasProviderManagedSubscriptionCompute() &&
                    (binding.MaximumAllowanceUsd <= 0 || !graph.HasQualifiedPair())) continue;
                // The parent runs local verification. Its own reservation and each child's
                // reservation or actual replace corresponding portions of the commitment.
                var remainingOutput = ImportedOutputDemand(account, parent, graph, binding) -
                    reservations.Values.Where(row => row.AccountId == account.Id && (row.JobId == parent.Id ||
                        jobs.TryGetValue(row.JobId, out var stageJob) &&
                        TryGeneratedStage(stageJob.Work.WorkReference, out var stageParent, out _, out _) && stageParent == parent.Id && row.JobId != binding.AuthorRecovery?.Job))
                    .Sum(row => row.Held + (row.Actual ?? 0) + row.AssumedCeilingExposure);
                if (claimant?.Id == parent.Id)
                    remainingOutput -= OutputDemand(parent);
                else if (parent.Id == claimantParent && graph.Find(claimantRole) is { } outputStage)
                    remainingOutput -= outputStage.MaximumOutputTokens;
                committed += Math.Max(0, remainingOutput);
                continue;
            }
            if (binding.MaximumAllowanceUsd <= 0) continue;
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
