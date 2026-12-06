using Orchestrix.Core.Scheduling;

namespace Orchestrix.Core.Workflows;

/// <summary>Engine-private data. Access requires a separately verified completed dispatch receipt.</summary>
public interface IEngineeringOutputStore
{
    Task StageAsync(Guid dispatch, string response, CancellationToken token);
    Task<string?> ReadAsync(Guid dispatch, CancellationToken token);
}

public sealed partial class EngineeringWorkflowService
{
    public async Task<EngineeringModeOutput?> ReadOutputAsync(Guid workspace, Guid task, Guid principal,
        Guid run, CancellationToken token)
    {
        if (outputs is null) return null;
        var accepted = await ResolveAsync();
        if (accepted is null) return null;
        var response = await outputs.ReadAsync(accepted.Value.Dispatch, token);
        var output = EngineeringModeOutput.Parse(accepted.Value.Mode, response);
        return output is not null && await ResolveAsync() == accepted ? output : null;

        Task<(Guid Dispatch, WorkflowMode Mode)?> ResolveAsync() =>
            storage.TransactAsync<(Guid, WorkflowMode)?>(tx =>
            {
                var snapshot = tx.Snapshot;
                var authority = tx.ResolveBacklogAuthority(workspace, task, principal);
                var inputs = snapshot.Clarifications.LastOrDefault(e => e.JobId == run)?.Inputs;
                if (authority is null || inputs?.Authority.Scope != authority.Scope ||
                    inputs.Authority.Requester != principal || inputs.EngineeringPolicyDigest is null ||
                    inputs.Definition?.Mode is not (WorkflowMode.Analyze or WorkflowMode.Assist) ||
                    !snapshot.Jobs.Any(j => j.Work.Id == run && j.State == ScheduledState.Completed &&
                        !j.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal)))
                    return null;
                var reference = snapshot.Settlements.LastOrDefault(s => s.Evidence.JobId == run &&
                    s.Evidence.TerminalConfirmed)?.Evidence.EvidenceReference;
                return reference is not null && reference.StartsWith("execution:", StringComparison.Ordinal) &&
                    Guid.TryParseExact(reference.AsSpan(10), "N", out var dispatch)
                    ? (dispatch, inputs.Definition.Mode) : null;
            }, token);
    }

    private readonly object pumpSelection = new();
    private Guid lastPumpSelection;
    private readonly HashSet<Guid> inspecting = [];

    public async Task RunNextEngineeringAsync(CancellationToken token)
    {
        if (!Controls.DispatchEnabled) return;
        await scheduler.RecoverAsync(token);
        if (!await scheduler.MayHaveWorkAsync(SchedulingProbe.Engineering, token)) return;
        var eligible = await storage.TransactAsync(tx =>
        {
            var snapshot = tx.Snapshot;
            return tx.EligibleEngineering().Select(job =>
                (job.Work.Id, Inputs: snapshot.Clarifications.Last(c => c.JobId == job.Work.Id).Inputs,
                    Provider: job.Work.ProviderId)).Where(item => Controls.MayDispatch(item.Provider)).ToArray();
        }, token);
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
        finally { lock (pumpSelection) inspecting.Remove(next.Id); }
    }
}
