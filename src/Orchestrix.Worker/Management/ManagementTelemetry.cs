using System.ComponentModel;
using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Observability;

namespace Orchestrix.Worker.Management;

// G currently grants access to one management instance. This adapter has no B/F reader or export sink.
internal sealed class ManagementTelemetry(QueueState queue, ManagementAccess access, TelemetryJournal journal,
    TimeProvider clock)
{
    private readonly Guid scope = Guid.NewGuid();
    private readonly object gate = new();

    internal IResult Read(string? authorization, Guid id)
    {
        var status = access.Authorize(authorization, submit: false);
        if (status != 200) return Results.StatusCode(status);
        lock (gate)
        {
            if (queue.Find(id) is not { } task) return Results.NotFound();
            var key = new TelemetryTask(scope, id);
            return Results.Json(new
            {
                task,
                telemetry = journal.Read(key, key)
            });
        }
    }

    internal IResult Operations(string? authorization)
    {
        var status = access.Authorize(authorization, submit: false);
        if (status != 200) return Results.StatusCode(status);
        long? cpuTicks = null;
        long? workingSetBytes = null;
        try
        {
            using var process = Process.GetCurrentProcess();
            cpuTicks = process.TotalProcessorTime.Ticks;
            workingSetBytes = process.WorkingSet64;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            // Keep supported values. Do not send operating-system diagnostics to the client.
        }
        return Results.Json(new
        {
            observedAt = clock.GetUtcNow(),
            ready = queue.Ready,
            cpuTicks,
            workingSetBytes,
            rejectedAtCapacity = journal.RejectedAtCapacity
        });
    }

    // Called only after an authenticated management operation. QueueState remains the source of truth.
    internal void Observe(Guid id)
    {
        lock (gate)
        {
            if (queue.Find(id) is not { } task) return;
            var key = new TelemetryTask(scope, id);
            var signal = task.State == "completed" ? Signal.QueueObservedCompleted : Signal.QueueObservedQueued;
            var retained = journal.Read(key, key)!;
            if (retained.Events.Any(e => e.Signal == signal)) return;
            journal.Record(new(new(key), signal, id, 0, 1, clock.GetUtcNow(), null));
        }
    }

    internal void Expire() => journal.Expire();
}
