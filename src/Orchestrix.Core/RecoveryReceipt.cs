namespace Orchestrix.Core.Scheduling;

public sealed record RecoveryReceiptKey(Guid Workspace, Guid Job, Guid Receipt, long ExpectedVersion)
{
    public bool Valid => Workspace != Guid.Empty && Job != Guid.Empty && Receipt != Guid.Empty && ExpectedVersion > 0;
}

/// <summary>Confirmed terminal settlement for one known dispatch and its exact pre-settlement version.</summary>
public sealed record RecoveryReceipt(RecoveryReceiptKey Key, ScheduledState State, DateTimeOffset RecordedAtUtc);

public interface IRecoveryReceiptReader : IWorkspaceResponseDelivery
{
    Task<RecoveryReceipt?> ReadRecoveryReceiptAsync(Guid actor, RecoveryReceiptKey key, CancellationToken token);
}
