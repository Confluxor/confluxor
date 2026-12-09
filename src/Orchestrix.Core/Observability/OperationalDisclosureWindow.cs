namespace Orchestrix.Core.Observability;

/// <summary>Use the database clock for the absolute cutoff, and the local monotonic clock for elapsed time.
/// Start the monotonic measurement before requesting the database time so query latency cannot extend a grant.</summary>
public readonly record struct OperationalDisclosureWindow(DateTimeOffset? ExpiresAt, DateTimeOffset DatabaseTime,
    long MeasurementStarted, TimeProvider Clock)
{
    public TimeSpan? Remaining()
    {
        if (ExpiresAt is not { } end) return null;
        var elapsed = Clock.GetElapsedTime(MeasurementStarted);
        return elapsed < TimeSpan.Zero ? TimeSpan.Zero : end - DatabaseTime - elapsed;
    }

    public bool Open => Remaining() is not { } remaining || remaining > TimeSpan.Zero;
}
