namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string RuntimeRead = "installation.runtime.read";
    internal sealed record RuntimePoint(DateTimeOffset ObservedAtUtc, double? CpuCores, long? ResidentBytes,
        long? Queued, long? Running, long? Reconciliation);
    internal sealed record RuntimePage(string State, int? SampleIntervalSeconds, RuntimePoint[] Samples);

    internal static RuntimePage ProjectRuntime(RuntimeTelemetry? telemetry)
    {
        if (telemetry == null) return new("unavailable", null, []);
        var samples = telemetry.RecentRuntimeSamples().Select(row => new RuntimePoint(row.ObservedAt.ToUniversalTime(),
            row.ProcessCpuCores, row.ResidentBytes, row.Scheduler?.Queued, row.Scheduler?.Running, row.Scheduler?.Reconciliation)).ToArray();
        return new(samples.Length == 0 ? "awaiting-sample" : "retained", telemetry.SampleIntervalSeconds, samples);
    }
}

internal sealed partial class RuntimeTelemetry
{
    internal int SampleIntervalSeconds => config.SampleSeconds;

    internal RuntimeObservation[] RecentRuntimeSamples()
    {
        // The existing queue contains at most 1024 observations. Keep private spans outside this read.
        lock (gate) return samples.OrderBy(sample => sample.ObservedAt).TakeLast(60).ToArray();
    }
}
