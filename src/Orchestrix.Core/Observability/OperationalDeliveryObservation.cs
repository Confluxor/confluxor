namespace Orchestrix.Core.Observability;

/// <summary>Read-only point-in-time view of the configured consumer, independent of offer and acknowledgement.</summary>
public sealed record OperationalDeliveryObservation(DateTimeOffset ObservedAtUtc, long ExpiredUndelivered, bool RetainedPending);

public interface IOperationalDeliveryObservationReader
{
    Task<OperationalDeliveryObservation?> ReadDeliveryObservationAsync(Guid workspace, Guid destination, CancellationToken token);
}
