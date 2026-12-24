using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Context;
using Confluxor.Core.Persistence;

namespace Confluxor.Core.Workflows;

public sealed record EngineeringStageResource(long Epoch, string Scope, string Kind, string? Currency, string? QuotaWindow,
    decimal Reserved, decimal Held, decimal? Actual);

public sealed record EngineeringStageStatus(string Role, string[] Prerequisites, string Provider, string? Model,
    string State, Guid? Job, Guid? Dispatch, string? Reason, string? InputDigest, string Funding, decimal? MaximumUsd,
    ImmutableArray<EngineeringStageResource> Resources, ExecutionContextReceipt? Context)
{
    // A role may be authorized in the plan without ever becoming a scheduled job.
    public string? PlannedFunding { get; init; }
    public RoutingDecision? RoutingEvidence { get; init; }
    public Guid? FallbackFrom { get; init; }
    public int Claims { get; init; }
    public Guid? Settlement { get; init; }
    public DateTimeOffset? SettledAt { get; init; }
    public bool TerminalConfirmed { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BillingState { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? OutcomeVerified { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? BillingFinal { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PrivatePolicy { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ProviderRequest { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ObservedInputTokens { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ObservedOutputTokens { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? NonterminalEvent { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? FinalDebit { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PriceVersion { get; init; }
}

public sealed record EngineeringRunGraph(int Version, Guid Run, string Revision, string State, ImmutableArray<EngineeringStageStatus> Stages)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public EngineeringStageStatus? RetainedAuthorAttempt { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EngineeringRunLineage? Lineage { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LegacyBuildAuthorAdoption? AdoptedAuthor { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BuildRunProgress? Lifecycle { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<BuildAttemptProgress> Attempts { get; init; }
}

public sealed partial class EngineeringWorkflowService
{
    public async Task<EngineeringRunGraph?> ReadGraphAsync(Guid workspace, Guid task, Guid principal, Guid run, CancellationToken token)
    {
        if (storage is IEngineeringPresentationReader reader)
        {
            var rows = await reader.ReadPresentationRowsAsync(workspace,task,principal,run,EngineeringPresentationKind.Graph,token);
            return rows == null ? null : await DescribeGraphAsync(rows, token);
        }
        var (snapshot, authority) = await storage.TransactAsync(tx =>
            (tx.Snapshot, tx.ResolveBacklogAuthority(workspace,task,principal)), token);
        return await DescribeGraphAsync(snapshot, authority, principal, run, token);
    }

    private Task<EngineeringPresentationRows?> ReadPresentationRowsAsync(Guid workspace, Guid task, Guid principal, Guid run,
        EngineeringPresentationKind kind, CancellationToken token) => storage is IEngineeringPresentationReader reader
        ? reader.ReadPresentationRowsAsync(workspace,task,principal,run,kind,token) : Task.FromResult<EngineeringPresentationRows?>(null);

    public async Task<PresentedEngineering<EngineeringRunGraph>?> ReadGraphPresentationAsync(Guid workspace, Guid task, Guid actor, Guid run, CancellationToken token)
    {
        var rows = await ReadPresentationRowsAsync(workspace,task,actor,run,EngineeringPresentationKind.Graph,token);
        return rows != null && await DescribeGraphAsync(rows, token) is { } graph ? new(rows.Binding,graph) : null;
    }

    private async Task<EngineeringRunGraph?> DescribeGraphAsync(EngineeringPresentationRows rows, CancellationToken token)
    {
        if (rows.Lifecycle is { } lifecycle)
        {
            // The durable view can be read after its grant expires. Preserve the
            // older read-only metered receipt enrichment for backfilled history.
            var graph = lifecycle.RunDeadline is null
                ? await DescribeGraphAsync(rows.Snapshot, rows.Authority, rows.Binding.Actor, rows.Binding.Run, token)
                : DescribeGraph(rows.Snapshot, rows.Authority, rows.Binding.Actor, rows.Binding.Run, rows.Attempts);
            return graph is null ? null : graph with { Lineage = rows.Lineage, Lifecycle = lifecycle, Attempts = rows.Attempts };
        }
        return await DescribeGraphAsync(rows.Snapshot, rows.Authority, rows.Binding.Actor, rows.Binding.Run, token) is { } legacy
            ? legacy with { Lineage = rows.Lineage } : null;
    }

    public EngineeringRunGraph? DescribeGraph(SchedulingTransaction tx, Guid workspace, Guid task, Guid principal, Guid run)
        => DescribeGraph(tx.Snapshot,tx.ResolveBacklogAuthority(workspace,task,principal),principal,run);

    public Task<EngineeringRunGraph?> DescribeGraphAsync(SchedulingTransaction tx, Guid workspace, Guid task, Guid principal,
        Guid run, CancellationToken token) =>
        DescribeGraphAsync(tx.Snapshot, tx.ResolveBacklogAuthority(workspace,task,principal), principal, run, token);

    private async Task<EngineeringRunGraph?> DescribeGraphAsync(SchedulingSnapshot snapshot, StepInputAuthority? authority,
        Guid principal, Guid run, CancellationToken token)
    {
        var graph = DescribeGraph(snapshot, authority, principal, run);
        if (graph is null) return null;
        var stages = graph.Stages.ToBuilder();
        for (var index = 0; index < stages.Count; index++)
        {
            var stage = stages[index];
            if (stage is { BillingState: "ProviderManaged", OutcomeVerified: true,
                Job: { } personalJob, Dispatch: { } request })
            {
                var work = snapshot.Jobs.Single(j => j.Work.Id == personalJob).Work;
                if (await persistence.GetExecutionAsync(request, token) is
                    { State: PersistedExecutionState.Completed, Mode: ExecutionMode.PureInference,
                      Attempt: { } attempt, Completion: { ProviderStatus: ExecutionStatus.Succeeded,
                          FinalBudget.CreditProtection: SubscriptionCreditProtection.ProviderManaged,
                          Consumption: { Attempts: 1, Tokens: { InputTokens: > 0, OutputTokens: > 0 } usage } } } execution &&
                    attempt.ExecutionId == request && execution.ExecutionId == request &&
                    execution.TaskId == work.TaskId && execution.ProjectId == work.ProjectId &&
                    execution.ProviderId == work.ProviderId && stage.ObservedOutputTokens == usage.OutputTokens)
                    stages[index] = stage with { ObservedInputTokens = usage.InputTokens };
                continue;
            }
            if (stage is not { Job: { } job, Dispatch: { } dispatch } ||
                (stage.TerminalConfirmed ? stage.State != nameof(ScheduledState.Completed) || stage.Reason != nameof(SchedulingReason.None)
                    : stage.State != nameof(ScheduledState.ReconciliationRequired)) ||
                !BuildStageRole.IsAuthor(stage.Role) || job == run)
                continue;
            var scheduled = snapshot.Jobs.Single(j => j.Work.Id == job);
            var checkpoint = snapshot.Clarifications.LastOrDefault(c => c.JobId == job);
            if (!SchedulingTransaction.TryGeneratedStage(scheduled.Work.WorkReference, out var parent, out var parentCheckpointId, out var role) ||
                parent != run || role != stage.Role ||
                snapshot.Clarifications.SingleOrDefault(c => c.JobId == run && c.Id == parentCheckpointId)?.Inputs is not
                    { EngineeringIntent: { Intent.Imported: true } intent, StageGraph: { } grants } parentInputs ||
                checkpoint is not { Kind: ClarificationEventKind.Dispatched,
                    ProviderDispatch: { Funding: ExecutionFunding.MeteredMonetary } binding } ||
                binding.Dispatch != dispatch || binding.Job != job || binding.Principal != principal ||
                scheduled.Lease?.Epoch != binding.LeaseEpoch ||
                !SchedulingTransaction.QualifiedStageDispatchMatches(scheduled, dispatch, intent, grants, binding) ||
                !SchedulingTransaction.GeneratedStageReceiptMatches(scheduled.Work, parentInputs, checkpoint.Inputs) ||
                registry.FindRegistration(binding.Provider)?.OutcomeAuthority is not IPendingMeteredComputationAuthority reader ||
                reader.Qualification != binding.Qualification)
                continue;

            var reservations = snapshot.Reservations.Where(r => r.JobId == job && r.Epoch == binding.LeaseEpoch)
                .Join(snapshot.Accounts, r => r.AccountId, a => a.Definition.Id, (r, a) => (Row: r, Account: a.Definition)).ToArray();
            var terminal = snapshot.Settlements.Where(s => s.Evidence.JobId == job && s.Evidence.TerminalConfirmed).ToArray();
            if (stage.TerminalConfirmed)
            {
                if (reader.RetainsPendingComputation && await reader.LookupAsync(binding, token) is
                        { Outcome: ProviderTerminalOutcome.Succeeded, RetainedEngineeringOutputVerified: true, PrivateDebit: { } debit } finalized &&
                    finalized.Dispatch == binding && finalized.Receipt != Guid.Empty &&
                    terminal is [var settlement] && settlement.Evidence.Id == finalized.Receipt &&
                    settlement.Evidence.EvidenceReference == $"execution:{dispatch:N}" &&
                    MatchesPrivateDebit(binding, debit, settlement.Evidence, reservations))
                    stages[index] = stage with
                    {
                        BillingState = "Settled", OutcomeVerified = true, BillingFinal = true,
                        PrivatePolicy = PendingMeteredComputation.Policy, ProviderRequest = finalized.Receipt,
                        ObservedInputTokens = debit.InputTokens, ObservedOutputTokens = debit.OutputTokens,
                        Settlement = settlement.Evidence.Id, SettledAt = settlement.RecordedAt,
                        FinalDebit = debit.AmountUsd, PriceVersion = debit.PriceVersion,
                        NonterminalEvent = snapshot.Settlements.LastOrDefault(row => row.Evidence.JobId == job &&
                            !row.Evidence.TerminalConfirmed &&
                            row.Evidence.EvidenceReference.StartsWith("held-computation:", StringComparison.Ordinal))?.Evidence.Id
                    };
                continue;
            }

            if (terminal.Length != 0) continue;
            if (await reader.ReadPendingComputationAsync(binding, token) is not { } outcome ||
                outcome.Dispatch != binding || !outcome.MatchesFullHold(reservations))
                continue;

            stages[index] = stage with
            {
                BillingState = "PendingReconciliation", OutcomeVerified = true, BillingFinal = false,
                PrivatePolicy = PendingMeteredComputation.Policy, ProviderRequest = outcome.ProviderRequest,
                ObservedInputTokens = outcome.InputTokens, ObservedOutputTokens = outcome.OutputTokens,
                NonterminalEvent = stage.Settlement, Settlement = null, SettledAt = null
            };
        }
        return graph with { Stages = stages.ToImmutable() };
    }

    private static bool MatchesPrivateDebit(ProviderDispatchBinding binding, PrivateMeteredDebit debit,
        SettlementEvidence settlement, (ResourceReservation Row, CapacityDefinition Account)[] reservations)
    {
        var usd = new ResourceKey(ResourceKind.MonetarySpend, "USD");
        var output = new ResourceKey(ResourceKind.OutputTokens);
        var money = reservations.Where(row => row.Account.Resource == usd).ToArray();
        var tokens = reservations.Where(row => row.Account.Resource == output).ToArray();
        return debit is { InputTokens: > 0 and <= 65536, OutputTokens: > 0 and <= 8192,
            ReservedUsd: > 0 and <= .50m, AmountUsd: >= 0, PriceVersion.Length: > 0 and <= 256 } &&
            debit.AmountUsd <= debit.ReservedUsd &&
            settlement.Observations.Any(row => row.Resource == usd && row.Amount == debit.AmountUsd) &&
            settlement.Observations.Any(row => row.Resource == output && row.Amount == debit.OutputTokens) &&
            SchedulingTransaction.ComputeReservationDigest(reservations.Select(row =>
                (row.Row.AccountId, row.Account.Resource, row.Row.Reserved))) == binding.ReservationDigest &&
            reservations.All(row => row.Row.Held == 0 && row.Row.Actual.HasValue) &&
            money.Any(row => row.Account.Scope == CapacityScope.Global) &&
            money.Any(row => row.Account.Scope == CapacityScope.Provider && row.Account.ScopeId == binding.Provider) &&
            money.Any(row => row.Account.WorkspaceFundingOwner == binding.Workspace) &&
            money.All(row => row.Row.Reserved == debit.ReservedUsd && row.Row.Actual == debit.AmountUsd) &&
            tokens.Length > 0 && tokens.All(row => row.Row.Actual == debit.OutputTokens);
    }

    private EngineeringRunGraph? DescribeGraph(SchedulingSnapshot snapshot, StepInputAuthority? current, Guid principal, Guid run,
        ImmutableArray<BuildAttemptProgress> attempts = default)
    {
        var parent = snapshot.Jobs.SingleOrDefault(j => j.Work.Id == run);
        var bound = snapshot.Clarifications.LastOrDefault(c => c.JobId == run)?.Inputs;
        if (current is null || bound?.Authority.Scope != current.Scope || bound.Authority.Requester != principal ||
            bound.EngineeringPolicyDigest is null || bound.Definition is null || parent is null ||
            parent.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal)) return null;
        var state = parent.State == ScheduledState.Completed && parent.Reason != SchedulingReason.None ? "Failed" : parent.State.ToString();
        if (bound.Definition.Mode is WorkflowMode.Analyze or WorkflowMode.Assist)
        {
            var direct = Describe(bound.Definition.Mode.ToString(), [], parent, null, bound, state, bound.ContextReceipt?.PromptSha256);
            return new EngineeringRunGraph(1, run, parent.Work.WorkVersion, state, [direct]);
        }
        if (bound.Definition.Mode == WorkflowMode.Build && bound.EngineeringIntent is not null && bound.StageGraph is null)
        {
            var author = Describe("author", [], parent, null, bound, state, bound.ContextReceipt?.PromptSha256);
            return new EngineeringRunGraph(1, run, parent.Work.WorkVersion, state, [author]);
        }
        if (bound.Definition.Mode != WorkflowMode.Build || plans is not IGeneratedEngineeringCatalog) return null;

        var graph = bound.StageGraph;
        var adopted = snapshot.AdoptedBuildAuthors.GetValueOrDefault(run);
        if (adopted is not null && (bound.EngineeringIntent?.Intent.Supersedes != adopted.PredecessorRun ||
            bound.EngineeringIntent.Source.Digest != adopted.SourceDigest)) return null;
        var parallel = graph?.ParallelAuthors ?? false;
        var stages = ImmutableArray.CreateBuilder<EngineeringStageStatus>();
        var roles = EngineeringStageGraph.Roles(parallel, bound.EngineeringIntent?.Intent.Policy.BuildPolicy?.MaximumRevisionRounds ?? 1);
        var children = new Dictionary<string, ScheduledJob>(StringComparer.Ordinal);
        var attemptByJob = attempts.IsDefault ? null : attempts.ToDictionary(attempt => attempt.Job);
        EngineeringStageStatus? retained = null;
        foreach (var child in snapshot.Jobs.Where(j => j.Work.WorkReference.StartsWith($"v02-stage:{run:N}:", StringComparison.Ordinal)))
        {
            var parts = child.Work.WorkReference.Split(':');
            if (!child.Governed || parts.Length != 5 || !Guid.TryParseExact(parts[2], "N", out _) ||
                !roles.Contains(parts[3], StringComparer.Ordinal) || parts[4].Length != 64 || !parts[4].All(char.IsAsciiHexDigit))
                return null;
            if (parts[3] == "author" && bound.EngineeringIntent?.AuthorRecovery is { } recovery &&
                child.Work.Id == recovery.Job && child.DispatchId == recovery.Dispatch)
            {
                var prior = snapshot.Clarifications.LastOrDefault(c => c.JobId == child.Work.Id)?.Inputs;
                retained = Describe("author", [], child, graph?.Find("author"), prior, child.State.ToString(), parts[4]);
                continue;
            }
            if (children.TryAdd(parts[3], child)) continue;
            var existing = children[parts[3]];
            if (attemptByJob is null || !attemptByJob.TryGetValue(child.Work.Id, out var newer) ||
                !attemptByJob.TryGetValue(existing.Work.Id, out var priorAttempt) || newer.Stage != priorAttempt.Stage ||
                newer.Ordinal != priorAttempt.Ordinal || newer.Attempt == priorAttempt.Attempt) return null;
            if (newer.Attempt > priorAttempt.Attempt) children[parts[3]] = child;
        }
        foreach (var role in roles)
        {
            var stage = children.GetValueOrDefault(role);
            // A later revision round appears once it is registered.
            if (stage is null && BuildStageRole.TryParse(role, out _, out var round) && round > 1) continue;
            var checkpoint = stage is null ? null : snapshot.Clarifications.LastOrDefault(c => c.JobId == stage.Work.Id)?.Inputs;
            var waiting = parent.State is ScheduledState.Completed or ScheduledState.Rejected or ScheduledState.Cancelled
                ? "NotRun" : role.EndsWith("-revision", StringComparison.Ordinal) ? "Conditional" : "Pending";
            var described = Describe(role, EngineeringStageGraph.Prerequisites(role, parallel), stage, graph?.Find(role),
                checkpoint, stage?.State.ToString() ?? waiting, stage?.Work.WorkReference.Split(':')[4]);
            if (role == "author" && adopted is not null && stage is null)
                described = described with { State = "Imported", Job = adopted.AuthorJob,
                    Dispatch = adopted.AuthorDispatch, TerminalConfirmed = true };
            stages.Add(described);
        }
        var reviewRole = roles.LastOrDefault(role => BuildStageRole.IsReview(role) && children.ContainsKey(role)) ?? "review";
        stages.Add(Describe("verify", [reviewRole], parent, null, bound, state, bound.EngineeringPolicyDigest) with { Provider = "engine" });
        return new EngineeringRunGraph(1, run, parent.Work.WorkVersion, state, stages.ToImmutable())
            { RetainedAuthorAttempt = retained, AdoptedAuthor = adopted };

        EngineeringStageStatus Describe(string role, string[] dependencies, ScheduledJob? job, EngineeringStageGrant? grant,
            ScheduledStepInputs? checkpoint, string stageState, string? digest)
        {
            var resources = job is null ? [] : snapshot.Reservations.Where(r => r.JobId == job.Work.Id)
                .OrderBy(r => r.Epoch).ThenBy(r => r.AccountId)
                .Join(snapshot.Accounts, r => r.AccountId, a => a.Definition.Id, (r, a) =>
                    new EngineeringStageResource(r.Epoch, a.Definition.WorkspaceFundingOwner.HasValue ? "Workspace" : a.Definition.Scope.ToString(), a.Definition.Resource.Kind.ToString(),
                        a.Definition.Resource.Currency, a.Definition.Resource.QuotaWindow, r.Reserved, r.Held, r.Actual)).ToImmutableArray();
            var settlement = job is null ? null : snapshot.Settlements.LastOrDefault(s => s.Evidence.JobId == job.Work.Id);
            var personal = job?.DispatchId is { } requestId &&
                snapshot.Clarifications.LastOrDefault(c => c.JobId == job.Work.Id)?.ProviderDispatch is
                    { PersonalProviderManagedSubscription: true } binding && binding.Dispatch == requestId;
            var verified = personal && job is { DispatchId: { } verifiedRequest, TerminalConfirmed: true,
                State: ScheduledState.Completed, Reason: SchedulingReason.None } &&
                settlement?.Evidence is { TerminalConfirmed: true } observed &&
                observed.EvidenceReference == $"execution:{verifiedRequest:N}";
            return new(role, dependencies, job?.Work.ProviderId ?? grant?.Provider ?? parent.Work.ProviderId,
                grant?.Model ?? checkpoint?.ContextReceipt?.Model, stageState, job?.Work.Id, job?.DispatchId,
                job?.Reason.ToString(), digest, (job?.Work.Funding ?? ExecutionFunding.Unknown).ToString(),
                grant?.MaximumUsd ?? checkpoint?.UsageQuote?.MaximumUsd, resources, checkpoint?.ContextReceipt)
            {
                PlannedFunding = grant?.Funding.ToString(),
                RoutingEvidence = checkpoint?.RoutingEvidence, FallbackFrom = checkpoint?.FallbackFrom,
                Claims = job?.Claims ?? 0, TerminalConfirmed = job?.TerminalConfirmed ?? false,
                Settlement = personal ? null : settlement?.Evidence.Id, SettledAt = personal ? null : settlement?.RecordedAt,
                BillingState = personal ? "ProviderManaged" : null, BillingFinal = personal ? false : null,
                OutcomeVerified = personal ? verified : null, PrivatePolicy = personal ? "provider-managed-personal" : null,
                ProviderRequest = personal ? job?.DispatchId : null,
                ObservedOutputTokens = verified && settlement?.Evidence.Observations.SingleOrDefault(row =>
                    row.Resource == new ResourceKey(ResourceKind.OutputTokens))?.Amount is > 0 and <= long.MaxValue and { } output
                    ? (long)output : null
            };
        }
    }
}
