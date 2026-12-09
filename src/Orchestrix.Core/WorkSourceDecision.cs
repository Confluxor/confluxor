using System.Security.Cryptography;
using System.Text;
using Orchestrix.Core.Observability;

namespace Orchestrix.Core.Scheduling;

public sealed record WorkSourceDecision(WorkSourceKey Key, Guid Actor, long Version, Guid Request, string Binding,
    bool Reconcile, DateTimeOffset RequestedAt, DateTimeOffset? Since)
{
    public static TimeSpan InvocationWindow { get; } = TimeSpan.FromSeconds(2);

    public SchedulingStatus Admit(SchedulingTransaction tx, bool authorized)
    {
        if (!authorized || tx.ReadWorkSource(Key, Actor) is not { } current) return SchedulingStatus.Denied;
        return current.Version == Version ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
    }

    public SchedulingStatus Import(SchedulingTransaction tx, bool authorized, WorkSourcePage page)
    {
        var admission = Admit(tx, authorized);
        if (admission != SchedulingStatus.Applied) return admission;
        var status = tx.ApplyWorkSourcePage(Key, Actor, Version, page, RequestedAt, Since);
        // An invalid observation must invalidate the apparently actionable local projection.
        return status == SchedulingStatus.Denied
            ? tx.ApplyWorkSourcePage(Key, Actor, Version, new([], Availability: IssueAvailability.Inaccessible), RequestedAt, Since)
            : status;
    }

    public OperationalEvent Evidence(GovernanceOutcome outcome, SchedulingStatus? status, DateTimeOffset now)
    {
        var target = FormattableString.Invariant($"source-read/v1/{Key.Workspace:N}/{Key.Connection:N}/{Version}/{Reconcile}/{Since?.UtcTicks}/{Key.Container}");
        return new OperationalEvent(0, 1, "source-authority", Key.Workspace, null, null, null, null, null,
            Key.Connection, Version, null, (int?)status, now, default, null, null)
        {
            Governance = new(GovernanceRule.SourceAuthority, outcome, Request, Actor, Seal(target), Seal(Binding))
            { Workspace = Key.Workspace }
        };
    }

    private static string Seal(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

public interface IWorkSourceDecisionStore : IScopedGovernanceJournal
{
    Task<WorkSourceCheckpoint?> ReadWorkSourceCheckpointAsync(WorkSourceKey key, Guid actor, string binding, CancellationToken token);
    Task<SchedulingStatus> DecideWorkSourceAsync(WorkSourceDecision decision, WorkSourcePage? page,
        Func<bool> authorized, CancellationToken token);
}

/// <summary>Launches one source transport request against current source and administrator authority.
/// The callback returns the in-flight operation. The storage fence does not wait for remote I/O.</summary>
public interface IWorkSourceInvocationStorage
{
    Task<Task<T>?> BeginWorkSourceInvocationAsync<T>(WorkSourceDecision decision, WorkSourceCheckpoint expected,
        Func<bool> current, Func<CancellationToken, Task<T>> launch, CancellationToken token);

    /// <summary>Runs one synchronous, nonblocking physical write while the scheduler fence is held.</summary>
    Task<bool> WriteWorkSourceInvocationAsync(WorkSourceDecision decision, WorkSourceCheckpoint expected,
        Func<bool> current, Action<CancellationToken> write, CancellationToken token);
}
