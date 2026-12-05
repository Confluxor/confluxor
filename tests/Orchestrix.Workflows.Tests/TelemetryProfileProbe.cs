using System.Diagnostics;
using System.Text.Json;
using Orchestrix.Worker.Management;

internal static class TelemetryProfileProbe
{
    internal static async Task RunAsync(string mode, string catalog, string authority, string endpoint)
    {
        var dir = Directory.CreateTempSubdirectory("orchestrix-probe-");
        try
        {
            var profile = new RuntimeTelemetryConfiguration(1, 1, 10, 512, 1, 64, Guid.NewGuid(), null);
            using var telemetry = mode == "on" ? new RuntimeTelemetry(profile, dir.FullName, 1, null, null, () => []) : null;
            if (telemetry is not null) await telemetry.StartAsync(default);
            using var process = Process.GetCurrentProcess();
            var idle = Stopwatch.StartNew();
            var cpu = process.TotalProcessorTime;
            await Task.Delay(1500);
            var startupCpu = (process.TotalProcessorTime - cpu).TotalSeconds / idle.Elapsed.TotalSeconds;
            // Keep the initial sampling/JIT interval separately from a subsequent quiet interval.
            idle.Restart();
            cpu = process.TotalProcessorTime;
            await Task.Delay(5000);
            var idleCpu = (process.TotalProcessorTime - cpu).TotalSeconds / idle.Elapsed.TotalSeconds;
            process.Refresh();
            var idleRss = process.WorkingSet64;
            var start = Stopwatch.StartNew();
            cpu = process.TotalProcessorTime;
            var workload = QualifiedTlsJourney.RunAsync(catalog, authority, endpoint);
            long peak = idleRss;
            while (!workload.IsCompleted)
            {
                process.Refresh();
                peak = Math.Max(peak, process.WorkingSet64);
                await Task.WhenAny(workload, Task.Delay(100));
            }
            await workload;
            var elapsed = start.Elapsed;
            var loadCpu = (process.TotalProcessorTime - cpu).TotalSeconds / elapsed.TotalSeconds;
            process.Refresh();
            var history = telemetry?.History();
            if (telemetry is not null)
            {
                var spans = history!.Spans;
                if (!spans.Any(s => s.Operation == "WorkerExecution" && s.Links?.Length == 1) ||
                    spans.Count(s => s.Operation == "Inference" && s.Dispatch.HasValue) != 2)
                    throw new InvalidOperationException("Qualified workflow lacks linked execution and two inference spans.");
                await telemetry.StopAsync(default);
            }
            var record = new { mode, startupCpu, idleCpu, idleRss, loadCpu, peakRss = Math.Max(peak, process.WorkingSet64),
                seconds = elapsed.TotalSeconds, retainedSpans = history?.Spans.Length,
                storageBytes = dir.GetFiles().Sum(f => f.Length) };
            // The harness consumes this one numeric report independently of the verified stage JSON on stdout.
            Console.Error.WriteLine(JsonSerializer.Serialize(record));
        }
        finally { dir.Delete(true); }
    }
}
