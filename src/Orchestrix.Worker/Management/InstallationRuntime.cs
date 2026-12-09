using Orchestrix.Core.Observability;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string RuntimeRead = "installation.runtime.read";
    internal sealed record RuntimePoint(DateTimeOffset ObservedAtUtc, double? CpuCores, long? ResidentBytes,
        long? Queued, long? Running, long? Reconciliation);
    internal sealed record RuntimePage(string State, int? SampleIntervalSeconds, RuntimePoint[] Samples, OperationTiming[] Timings);

    internal static RuntimePage ProjectRuntime(RuntimeTelemetry? telemetry)
    {
        if (telemetry == null) return new("unavailable", null, [], []);
        var (samples, durations) = telemetry.RuntimeMeasurements();
        return new(samples.Length == 0 ? "awaiting-sample" : "retained", telemetry.SampleIntervalSeconds, samples,
            durations.GroupBy(row => row.Operation).OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => OperationTiming.From(group.Key, group.Select(row => row.Duration))).ToArray());
    }
}

internal sealed partial class RuntimeTelemetry
{
    internal int SampleIntervalSeconds => config.SampleSeconds;

    internal (InstallationManagementApi.RuntimePoint[] Observations, (string Operation, double Duration)[] Durations) RuntimeMeasurements()
    {
        // Copy only public inputs from the two bounded queues under the same observation lock.
        lock (gate)
        {
            var observed = samples.OrderBy(sample => sample.ObservedAt).TakeLast(60)
                .Select(row => new InstallationManagementApi.RuntimePoint(row.ObservedAt.ToUniversalTime(),
                    row.ProcessCpuCores, row.ResidentBytes, row.Scheduler?.Queued, row.Scheduler?.Running, row.Scheduler?.Reconciliation)).ToArray();
            var times = spans.Where(span => Enum.TryParse<EngineOperation>(span.Operation, out var op) &&
                    Enum.IsDefined(op) && op.ToString() == span.Operation)
                .Select(span => (span.Operation, span.Milliseconds)).ToArray();
            return (observed, times);
        }
    }
}

internal sealed record OperationTiming(string Operation, int Samples, double MinMs, double MaxMs, double SumMs,
    double P50Ms, double P95Ms, double P99Ms, string Coverage, bool SmallSample)
{
    internal static OperationTiming From(string operation, IEnumerable<double> milliseconds)
    {
        var sorted = milliseconds.Order().ToArray();
        var sum = sorted.Sum();
        if (sorted.Length == 0 || sorted.Any(value => !double.IsFinite(value) || value < 0) || !double.IsFinite(sum))
            throw new InvalidDataException("Invalid retained operation durations.");
        double Rank(double fraction) => sorted[(int)Math.Ceiling(sorted.Length * fraction) - 1];
        return new(operation, sorted.Length, sorted[0], sorted[^1], sum, Rank(.50), Rank(.95), Rank(.99),
            "Retained completed spans", sorted.Length < 20);
    }
}
