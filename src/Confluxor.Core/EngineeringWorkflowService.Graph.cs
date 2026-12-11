using System.Collections.Immutable;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Context;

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
}

public sealed record EngineeringRunGraph(int Version, Guid Run, string Revision, string State, ImmutableArray<EngineeringStageStatus> Stages);

public sealed partial class EngineeringWorkflowService
{
    public async Task<EngineeringRunGraph?> ReadGraphAsync(Guid workspace, Guid task, Guid principal, Guid run, CancellationToken token)
    {
        if (storage is not IEngineeringPresentationReader reader)
            return await storage.TransactAsync(tx => DescribeGraph(tx,workspace,task,principal,run),token);
        var rows = await reader.ReadPresentationRowsAsync(workspace,task,principal,run,EngineeringPresentationKind.Graph,token);
        return rows == null ? null : DescribeGraph(rows);
    }

    private Task<EngineeringPresentationRows?> ReadPresentationRowsAsync(Guid workspace, Guid task, Guid principal, Guid run,
        EngineeringPresentationKind kind, CancellationToken token) => storage is IEngineeringPresentationReader reader
        ? reader.ReadPresentationRowsAsync(workspace,task,principal,run,kind,token) : Task.FromResult<EngineeringPresentationRows?>(null);

    public async Task<PresentedEngineering<EngineeringRunGraph>?> ReadGraphPresentationAsync(Guid workspace, Guid task, Guid actor, Guid run, CancellationToken token)
    {
        var rows = await ReadPresentationRowsAsync(workspace,task,actor,run,EngineeringPresentationKind.Graph,token);
        return rows != null && DescribeGraph(rows) is { } graph ? new(rows.Binding,graph) : null;
    }

    private EngineeringRunGraph? DescribeGraph(EngineeringPresentationRows rows) =>
        DescribeGraph(rows.Snapshot,rows.Authority,rows.Binding.Actor,rows.Binding.Run);

    public EngineeringRunGraph? DescribeGraph(SchedulingTransaction tx, Guid workspace, Guid task, Guid principal, Guid run)
        => DescribeGraph(tx.Snapshot,tx.ResolveBacklogAuthority(workspace,task,principal),principal,run);

    private EngineeringRunGraph? DescribeGraph(SchedulingSnapshot snapshot, StepInputAuthority? current, Guid principal, Guid run)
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
        var parallel = graph?.ParallelAuthors ?? false;
        var stages = ImmutableArray.CreateBuilder<EngineeringStageStatus>();
        var roles = EngineeringStageGraph.Roles(parallel);
        var children = new Dictionary<string, ScheduledJob>(StringComparer.Ordinal);
        foreach (var child in snapshot.Jobs.Where(j => j.Work.WorkReference.StartsWith($"v02-stage:{run:N}:", StringComparison.Ordinal)))
        {
            var parts = child.Work.WorkReference.Split(':');
            if (!child.Governed || parts.Length != 5 || !Guid.TryParseExact(parts[2], "N", out _) ||
                !roles.Contains(parts[3], StringComparer.Ordinal) || parts[4].Length != 64 || !parts[4].All(char.IsAsciiHexDigit) ||
                !children.TryAdd(parts[3], child)) return null;
        }
        foreach (var role in roles)
        {
            var stage = children.GetValueOrDefault(role);
            var checkpoint = stage is null ? null : snapshot.Clarifications.LastOrDefault(c => c.JobId == stage.Work.Id)?.Inputs;
            var waiting = parent.State is ScheduledState.Completed or ScheduledState.Rejected or ScheduledState.Cancelled
                ? "NotRun" : role.EndsWith("-revision", StringComparison.Ordinal) ? "Conditional" : "Pending";
            stages.Add(Describe(role, EngineeringStageGraph.Prerequisites(role, parallel), stage, graph?.Find(role),
                checkpoint, stage?.State.ToString() ?? waiting, stage?.Work.WorkReference.Split(':')[4]));
        }
        var reviewRole = children.ContainsKey("review-revision") ? "review-revision" : "review";
        stages.Add(Describe("verify", [reviewRole], parent, null, bound, state, bound.EngineeringPolicyDigest) with { Provider = "engine" });
        return new EngineeringRunGraph(1, run, parent.Work.WorkVersion, state, stages.ToImmutable());

        EngineeringStageStatus Describe(string role, string[] dependencies, ScheduledJob? job, EngineeringStageGrant? grant,
            ScheduledStepInputs? checkpoint, string stageState, string? digest)
        {
            var resources = job is null ? [] : snapshot.Reservations.Where(r => r.JobId == job.Work.Id)
                .OrderBy(r => r.Epoch).ThenBy(r => r.AccountId)
                .Join(snapshot.Accounts, r => r.AccountId, a => a.Definition.Id, (r, a) =>
                    new EngineeringStageResource(r.Epoch, a.Definition.WorkspaceFundingOwner.HasValue ? "Workspace" : a.Definition.Scope.ToString(), a.Definition.Resource.Kind.ToString(),
                        a.Definition.Resource.Currency, a.Definition.Resource.QuotaWindow, r.Reserved, r.Held, r.Actual)).ToImmutableArray();
            var settlement = job is null ? null : snapshot.Settlements.LastOrDefault(s => s.Evidence.JobId == job.Work.Id);
            return new(role, dependencies, job?.Work.ProviderId ?? grant?.Provider ?? parent.Work.ProviderId,
                grant?.Model ?? checkpoint?.ContextReceipt?.Model, stageState, job?.Work.Id, job?.DispatchId,
                job?.Reason.ToString(), digest, (job?.Work.Funding ?? ExecutionFunding.Unknown).ToString(),
                grant?.MaximumUsd ?? checkpoint?.UsageQuote?.MaximumUsd, resources, checkpoint?.ContextReceipt)
            {
                PlannedFunding = grant?.Funding.ToString(),
                RoutingEvidence = checkpoint?.RoutingEvidence, FallbackFrom = checkpoint?.FallbackFrom,
                Claims = job?.Claims ?? 0, TerminalConfirmed = job?.TerminalConfirmed ?? false,
                Settlement = settlement?.Evidence.Id, SettledAt = settlement?.RecordedAt
            };
        }
    }
}
