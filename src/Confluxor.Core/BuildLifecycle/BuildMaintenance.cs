using Confluxor.Core.Scheduling;

namespace Confluxor.Core.Workflows;

public sealed record BuildMaintenanceState(bool Enabled, long Epoch, int ActiveLeases, int UnresolvedDispatches);

public sealed record BuildMaintenanceResult(SchedulingStatus Status, BuildMaintenanceState? State,
    BuildReasonCode? Reason = null);

public interface IBuildMaintenanceStore
{
    Task<BuildMaintenanceState?> ReadBuildMaintenanceAsync(CancellationToken token);

    Task<BuildMaintenanceResult> ChangeBuildMaintenanceAsync(Guid deployment, Guid actor, Guid operation,
        long expectedEpoch, bool enabled, Func<bool> currentAuthority, CancellationToken token);
}
