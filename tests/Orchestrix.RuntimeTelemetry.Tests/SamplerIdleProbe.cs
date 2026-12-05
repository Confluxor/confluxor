using System.Diagnostics;
using System.Text.Json;
using Orchestrix.Worker.Management;

// One fresh process per arm. This isolates the sampler from the installed database and worker load.
internal static class SamplerIdleProbe
{
    internal static async Task RunAsync(string state, bool enabled)
    {
        var profile = new RuntimeTelemetryConfiguration(1, 1, 120, 512, 14, 64, Guid.NewGuid(), null);
        using var runtime = enabled ? new RuntimeTelemetry(profile, state, 2, null, null, () => []) : null;
        using var process = Process.GetCurrentProcess();
        if (runtime is not null) await runtime.StartAsync(default);

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1.5));
            var collections = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
            var allocated = GC.GetTotalAllocatedBytes();
            var start = Stopwatch.GetTimestamp();
            var initialCpu = process.TotalProcessorTime;
            await Task.Delay(TimeSpan.FromSeconds(10));
            var cpu = process.TotalProcessorTime - initialCpu;
            var elapsed = Stopwatch.GetElapsedTime(start);
            var allocatedBytes = GC.GetTotalAllocatedBytes() - allocated;
            var samples = runtime?.History().Samples;
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                enabled,
                elapsedSeconds = elapsed.TotalSeconds,
                cpuCores = cpu.TotalSeconds / elapsed.TotalSeconds,
                allocatedBytes,
                gcCollections = collections.Select((before, generation) => GC.CollectionCount(generation) - before),
                samples = samples?.Length,
                networkRates = samples?.Count(s => s.HostNetworkReceiveBytesPerSecond.HasValue),
                sampleFailures = runtime?.Read()?.SampleFailures
            }));
        }
        finally
        {
            if (runtime is not null) await runtime.StopAsync(default);
        }
    }
}
