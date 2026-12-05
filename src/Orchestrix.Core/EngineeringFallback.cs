namespace Orchestrix.Core.Scheduling;

public sealed partial class SchedulingTransaction
{
    // Bind one replacement run to a conclusively abandoned, effect-free predecessor in the same transaction as enqueue.
    internal bool MayScheduleFallback(Guid previousId, ScheduledWork next, ScheduledStepInputs inputs)
    {
        if (previousId == next.Id || !jobs.TryGetValue(previousId, out var previous) ||
            previous.State is not (ScheduledState.Cancelled or ScheduledState.Rejected) ||
            previous.DispatchId is not null || !previous.Governed || previous.Work.TaskId != next.TaskId ||
            previous.Work.WorkVersion != next.WorkVersion || previous.Work.ProviderId == next.ProviderId ||
            previous.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal)) return false;
        var previousInputs = clarifications.LastOrDefault(e => e.JobId == previousId)?.Inputs;
        if (previousInputs?.EngineeringPolicyDigest is null || previousInputs.FallbackFrom is not null ||
            previousInputs.Authority.Scope != inputs.Authority.Scope ||
                previousInputs.Authority.Requester != inputs.Authority.Requester || previousInputs.Authority.Owner != inputs.Authority.Owner ||
            previousInputs.Definition?.Mode != inputs.Definition?.Mode ||
            clarifications.Any(e => e.JobId != next.Id && e.Inputs.FallbackFrom == previousId)) return false;
        var prefix = $"v02-stage:{previousId:N}:";
        return !jobs.Values.Any(j => j.Work.WorkReference.StartsWith(prefix, StringComparison.Ordinal)) &&
            !reservations.Values.Any(r => r.JobId == previousId && r.Held != 0) &&
            !settlements.Values.Any(s => s.Evidence.JobId == previousId);
    }
}
