using Confluxor.Core.Observability;
using System.Security.Cryptography;
using System.Text;

namespace Confluxor.Core.Scheduling;

/// <summary>An atomic authorization decision and mandatory journal acknowledgement for an exact continuation.</summary>
public interface IEngineeringContinuationAuthority : IGovernanceDecisionJournal
{
    Task<bool> AcknowledgeContinuationAsync(Guid workspace, Guid task, Guid actor, Guid run,
        Guid checkpoint, string policy, Guid request, Func<bool> identityCurrent, CancellationToken token);

    public static string ResourceDigest(Guid task, Guid run, Guid checkpoint) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"orchestrix-continuation-v1\n{task:D}\n{run:D}\n{checkpoint:D}")));
}

public sealed partial class SchedulingTransaction
{
    public bool MayContinueEngineering(Guid workspace, Guid task, Guid actor, Guid run, Guid checkpoint, string policy) =>
        jobs.TryGetValue(run, out var job) && job.Governed &&
        !job.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal) &&
        clarifications.LastOrDefault(item => item.JobId == run) is { } current &&
        current.Id == checkpoint && current.Inputs.EngineeringPolicyDigest == policy &&
        current.Inputs.Authority.Requester == actor &&
        (IsIndependentBuildVerification(job, current.Inputs) &&
            current.Inputs.EngineeringIntent?.Intent is { Imported: true, Policy.BuildPolicy: not null } admitted
            ? admitted.Workspace == workspace && admitted.Task == task && admitted.Run == run &&
                admitted.Principal == actor && MembershipAllows(current.Inputs, admittedSource: true)
            : MatchesEngineeringTask(workspace, task, actor, run, current.Inputs) && MembershipAllows(current.Inputs));

    private bool MatchesEngineeringTask(Guid workspace, Guid task, Guid actor, Guid run, ScheduledStepInputs inputs) =>
        inputs.EngineeringIntent?.Intent is { Imported: false } direct
            ? direct.Workspace == workspace && direct.Task == task && direct.Principal == actor && direct.Run == run &&
                direct.DirectAuthority().Scope == inputs.Authority.Scope
            : ResolveBacklogAuthority(workspace, task, actor, inputs.EngineeringIntent?.Intent)?.Scope == inputs.Authority.Scope;
}
