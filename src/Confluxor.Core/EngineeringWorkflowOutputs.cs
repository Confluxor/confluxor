using System.Collections.Immutable;
using System.Data.Common;
using Confluxor.Core.Scheduling;

namespace Confluxor.Core.Workflows;

/// <summary>Engine-private data. Access requires a separately verified completed dispatch receipt.</summary>
public interface IEngineeringOutputStore
{
    Task StageAsync(Guid dispatch, string response, CancellationToken token);
    Task<string?> ReadAsync(Guid dispatch, CancellationToken token);
}

public sealed record AuthorizedEngineeringOutput(Guid Dispatch, WorkflowMode Mode, EngineeringModeOutput Output);

public sealed partial class EngineeringWorkflowService
{
    public IWorkspaceResponseDelivery? ResponseDelivery => storage as IWorkspaceResponseDelivery;

    public async Task<EngineeringModeOutput?> ReadOutputAsync(Guid workspace, Guid task, Guid principal,
        Guid run, CancellationToken token) => (await ReadOutputDisclosureAsync(workspace,task,principal,run,token))?.Output;

    public async Task<AuthorizedEngineeringOutput?> ReadOutputDisclosureAsync(Guid workspace, Guid task, Guid principal,
        Guid run, CancellationToken token)
    {
        if (outputs is null) return null;
        var accepted = await ResolveAsync();
        if (accepted is null) return null;
        var response = await ReadPersistedOutputAsync(accepted.Dispatch, accepted.RetainsEngineeringOutput,
            accepted.ProviderDispatch, token);
        var output = EngineeringModeOutput.Parse(accepted.Mode, response);
        return output is not null && await ResolveAsync() == accepted
            ? new(accepted.Dispatch, accepted.Mode, output) : null;

        Task<EngineeringOutputAuthority?> ResolveAsync() =>
            scheduler.ReadAuthorizedOutputEvidenceAsync(workspace, task, principal, run, token);
    }

    private Task<string?> ReadPersistedOutputAsync(EngineeringRunEvidence evidence, Guid dispatch, CancellationToken token)
    {
        if (evidence.Job?.DispatchId != dispatch)
            return Task.FromResult<string?>(null);
        return ReadPersistedOutputAsync(dispatch, evidence.Current?.RetainsEngineeringOutput == true,
            evidence.Current?.ProviderDispatch, token);
    }

    private async Task<string?> ReadPersistedOutputAsync(Guid dispatch, bool retainsEngineeringOutput,
        ProviderDispatchBinding? committed, CancellationToken token)
    {
        if (!retainsEngineeringOutput)
            return outputs is null ? null : await outputs.ReadAsync(dispatch, token);
        if (committed is { PersonalProviderManagedSubscription: true } && committed.Dispatch == dispatch &&
            outputs is not null && await outputs.ReadAsync(dispatch, token) is { } privateOutput)
            return privateOutput;
        return committed is not null && committed.Dispatch == dispatch &&
            registry.FindRegistration(committed.Provider)?.OutcomeAuthority is IProviderRetainedEngineeringOutputAuthority authority &&
            authority.Qualification == committed.Qualification
            ? await authority.ReadRetainedEngineeringOutputAsync(committed, token) : null;
    }

    public async Task<bool> ReconcileExecutionAsync(CancellationToken token)
    {
        if (backend is IEngineeringExecutionRecovery recoverable && !await recoverable.ReconcileExecutionAsync(token) ||
            publisher is IEngineeringExecutionRecovery publication && !await publication.ReconcileExecutionAsync(token) ||
            executableCheck is not null && !await executableCheck.ReadyAsync(token)) return false;
        await scheduler.RecoverAsync(token);
        return true;
    }

    private readonly object pumpSelection = new();
    private Guid lastPumpSelection;
    private readonly HashSet<Guid> inspecting = [];

    public async Task RunNextEngineeringAsync(CancellationToken token)
    {
        if (!Controls.DispatchEnabled) return;
        ImmutableArray<EligibleSchedulingCandidate> candidates;
        try
        {
            if (!await scheduler.PrepareEngineeringPollAsync(token)) return;
            candidates = await scheduler.ReadEligibleCandidatesAsync(true, null, token);
        }
        catch (DbException error) when (error.IsTransient && !token.IsCancellationRequested)
        {
            // No engineering work is dispatched until a later storage probe succeeds.
            return;
        }
        var eligible = candidates
            .Where(c => Controls.MayDispatch(c.Job.Work.ProviderId))
            .Select(c => (c.Job.Work.Id, Inputs: c.Checkpoint!.Inputs, Provider: c.Job.Work.ProviderId)).ToArray();
        if (eligible.Length == 0) return;
        (Guid Id, ScheduledStepInputs Inputs, string Provider) next;
        lock (pumpSelection)
        {
            // A missing dependency or unresolved child can leave a parent eligible for
            // inspection. Give subsequent eligible jobs a turn while it awaits recovery.
            eligible = eligible.Where(item => !inspecting.Contains(item.Id)).ToArray();
            if (eligible.Length == 0) return;
            var previous = Array.FindIndex(eligible, item => item.Id == lastPumpSelection);
            next = eligible[(previous + 1) % eligible.Length];
            lastPumpSelection = next.Id;
            inspecting.Add(next.Id);
        }
        try
        {
            var authority = next.Inputs.Authority;
            if (Guid.TryParse(authority.Scope.Workspace, out var workspace) && Guid.TryParse(authority.Scope.Task, out var task))
                await ContinueAsync(workspace, task, authority.Requester, next.Id, token);
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is (IOException or InvalidDataException or TimeoutException) &&
            next.Inputs.EngineeringIntent?.Intent is { Policy.BuildPolicy: not null } intent &&
            storage is IBuildRunFaultStore faults)
        {
            var reason = error switch
            {
                InvalidDataException => BuildReasonCode.ArtifactIntegrityError,
                TimeoutException => BuildReasonCode.CoordinationDeadlineExceeded,
                _ => BuildReasonCode.AwaitingOperator
            };
            if (!await faults.RecordBuildRunFaultAsync(intent, reason, token)) throw;
        }
        finally { lock (pumpSelection) inspecting.Remove(next.Id); }
    }
}
