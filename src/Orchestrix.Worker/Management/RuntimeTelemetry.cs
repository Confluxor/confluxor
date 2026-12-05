using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net.NetworkInformation;
using System.Text.Json;
using Orchestrix.Core.Observability;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

public sealed record ProviderObservation(string Provider, string Qualification, DateTimeOffset? VerifiedAt,
    DateTimeOffset? StatusExpiresAt)
{
    public int? RouteCapacity { get; init; }
    public long? ActiveLeases { get; init; }
    public double? CapacityUtilization => RouteCapacity > 0 ? ActiveLeases / (double?)RouteCapacity : null;
    public int? EntitlementUsedPercent { get; init; }
    public int? EntitlementWindowMinutes { get; init; }
    public DateTimeOffset? EntitlementResetsAt { get; init; }
    public bool? IncludedUsageAllowed { get; init; }
    public string Health { get; init; } = "unknown";
    public int RetainedAttempts { get; init; }
    public IReadOnlyDictionary<string,int>? ObservedOutcomes { get; init; }
    public int TransportFailures { get; init; }
}
internal sealed record RuntimeObservation(DateTimeOffset ObservedAt, Guid ProcessInstance, double UptimeSeconds,
    double? ProcessCpuSeconds, double? ProcessCpuCores, long? ResidentBytes, long ManagedHeapBytes,
    int Gen0Collections, int Gen1Collections, int Gen2Collections, int? Threads, long? VolumeBytes,
    long? VolumeUsedBytes, double? HostNetworkReceiveBytesPerSecond, double? HostNetworkSendBytesPerSecond,
    int WorkerCapacity, int ReadyWorkers, int BusyWorkers, string DatabaseHealth, double? DatabaseReadMilliseconds,
    SchedulerHealth? Scheduler, ProviderObservation[] Providers, long SampleFailures, long TraceEvictions,
    long ExportFailures, long ExportedEvents, long ExpiredUndelivered, DateTimeOffset? LastExportAt,
    int PendingTraceExports, long DroppedTraceExports, long ExportedSpans, string? LastExportFailure, long IncidentFailures, long AuthenticationDenials, long AuthorizationDenials,
    double? VolumeGrowthBytesPerSecond, double? DatabaseGrowthBytesPerSecond, string SchemaReadiness, PoolObservation? DatabasePool)
{
    public bool? ManagementReady { get; init; }
}

internal sealed record RuntimeSpan(string Operation, string Trace, string Span, string? Parent, Guid? Job,
    Guid? Workspace, Guid? Task, Guid? Dispatch, DateTimeOffset Start, double Milliseconds, RuntimeSpanLink[]? Links = null,
    string? Provider = null, string? ProviderStatus = null, bool TransportFailed = false, long? OutputTokens = null);
internal sealed record RuntimeSpanLink(string TraceId, string SpanId);

internal sealed record RuntimeHistory(int Version, Guid Deployment, RuntimeObservation[] Samples, RuntimeSpan[] Spans);

/// <summary>Optional telemetry service. Its listener only consumes the engine's closed attribute vocabulary.</summary>
internal sealed partial class RuntimeTelemetry : BackgroundService
{
    private readonly RuntimeTelemetryConfiguration config;
    private readonly string state;
    private readonly RuntimePoolObserver? pool;
    private readonly PostgreSqlConnectionSource? database;
    private readonly IOperationalEventDeliveryStore? delivery;
    private readonly Func<ProviderObservation[]> qualifications;
    private readonly Guid process = Guid.NewGuid();
    private readonly int workers;
    private readonly Queue<RuntimeObservation> samples = new();
    private readonly Queue<RuntimeSpan> spans = new();
    private readonly Queue<RuntimeSpan> pendingExport = new();
    private long droppedExports, exportedSpans;
    private int spanRetries;
    private string? exportFailure;
    private readonly object gate = new();
    private readonly ActivityListener listener;
    private readonly Meter meter = new("Orchestrix.Operations", "1");
    private readonly HttpClient? exporter;
    private readonly long start = Stopwatch.GetTimestamp();
    private long previousTick, authenticationDenials, authorizationDenials;
    private double? previousCpu;
    private (long Received, long Sent, string Interfaces)? previousNetwork;
    private long? previousVolumeUsed, previousDatabaseSize;
    private int readyWorkers, busyWorkers;
    private long sampleFailures, evictions, exportFailures, exportedEvents, expired;
    private long lastExportTicks;
    private RuntimeObservation? latest;

    internal RuntimeTelemetry(RuntimeTelemetryConfiguration config, string state, int workers,
        PostgreSqlConnectionSource? database, IOperationalEventDeliveryStore? delivery, Func<ProviderObservation[]> qualifications,
        HttpMessageHandler? exportTransport = null)
    {
        this.config = config;
        this.state = Path.Combine(state, "operations-v1.json");
        this.database = database;
        pool = database is null ? null : new(database);
        this.delivery = delivery;
        this.workers = workers;
        this.qualifications = qualifications;
        if (config.Export is not null)
        {
            if (delivery is null) throw new InvalidDataException("Workspace export requires durable evidence storage.");
            try { ReadQuarantine(); }
            catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
            { rejectedThrough = long.MaxValue; }
            exporter = CreateExporter(exportTransport);
        }
        Restore();
        listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == EngineTrace.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> o) => Include(o.TraceId) ?
                ActivitySamplingResult.AllDataAndRecorded : ActivitySamplingResult.None,
            ActivityStarted = a => a.SetCustomProperty("orchestrix.monotonic", Stopwatch.GetTimestamp()),
            ActivityStopped = ObserveSpan
        };
        ActivitySource.AddActivityListener(listener);
        meter.CreateObservableGauge<double>("orchestrix.process.cpu.cores", () => Read()?.ProcessCpuCores is {} value
            ? new[] { new Measurement<double>(value) } : [], "{core}");
        meter.CreateObservableGauge<long>("orchestrix.process.memory.resident", () => Read()?.ResidentBytes is {} value
            ? new[] { new Measurement<long>(value) } : [], "By");
        meter.CreateObservableCounter<long>("orchestrix.export.errors", () => Interlocked.Read(ref exportFailures), "{failure}");
    }

    internal Func<bool>? ManagementReadiness { get; init; }
    internal string IncidentDestination => config.NotificationDestination;
    internal int QuerySnapshotRows => config.QuerySnapshotRows;
    internal int QuerySnapshotBytes => config.QuerySnapshotBytes;
    internal Guid ProcessInstance => process;
    internal void ObserveAccess(int status)
    {
        if (status == 401) Interlocked.Increment(ref authenticationDenials);
        if (status == 403) Interlocked.Increment(ref authorizationDenials);
    }

    internal TimeSpan ObservationFreshness => TimeSpan.FromSeconds(2 * config.SampleSeconds);
    internal Guid? OperationsWorkspace => config.OperationsWorkspace;
    internal RuntimeObservation? Read() => Volatile.Read(ref latest);
    internal RuntimeHistory History()
    {
        lock (gate) return new(1, config.Deployment, samples.ToArray(), spans.ToArray());
    }

    internal RuntimeSpan[] ForTask(Guid workspace, Guid task, IReadOnlySet<Guid> jobs)
    {
        lock (gate) return spans.Where(s => s.Workspace == workspace && s.Task == task &&
            s.Job is {} job && jobs.Contains(job)).ToArray();
    }

    internal void WorkerReady(int delta) => Interlocked.Add(ref readyWorkers, delta);
    internal void WorkerBusy(int delta) => Interlocked.Add(ref busyWorkers, delta);

    private bool Include(ActivityTraceId traceId)
    {
        if (config.TraceSamplePercent == 100) return true;
        if (config.TraceSamplePercent == 0) return false;
        Span<byte> bytes = stackalloc byte[16];
        traceId.CopyTo(bytes);
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes) % 100 < config.TraceSamplePercent;
    }

    private void ObserveSpan(Activity activity)
    {
        if (!Include(activity.TraceId) || activity.GetCustomProperty("orchestrix.monotonic") is not long tick ||
            !Enum.TryParse<EngineOperation>(activity.OperationName, out var name) || !Enum.IsDefined(name)) return;
        Guid? Id(string key)
        {
            for (var current = activity; current is not null; current = current.Parent)
                if (current.Source.Name == EngineTrace.SourceName && current.GetTagItem(key) is Guid id) return id;
            return null;
        }
        var provider = activity.GetTagItem("orchestrix.provider") as string;
        if (provider is not { Length: > 0 and <= 128 } || !provider.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            provider = null;
        var outcome = activity.GetTagItem("orchestrix.provider.status") is Orchestrix.Core.ExecutionStatus result &&
            Enum.IsDefined(result) ? result.ToString() : null;
        var item = new RuntimeSpan(name.ToString(), activity.TraceId.ToHexString(), activity.SpanId.ToHexString(),
            activity.ParentSpanId == default ? null : activity.ParentSpanId.ToHexString(), Id("orchestrix.job"),
            Id("orchestrix.workspace"), Id("orchestrix.task"), Id("orchestrix.dispatch"),
            activity.StartTimeUtc, Stopwatch.GetElapsedTime(tick).TotalMilliseconds,
            activity.Links.Take(1).Select(l => new RuntimeSpanLink(l.Context.TraceId.ToHexString(), l.Context.SpanId.ToHexString())).ToArray(),
            provider, outcome, activity.GetTagItem("orchestrix.transport.failed") is true,
            activity.GetTagItem("orchestrix.output.tokens") as long?);
        lock (gate)
        {
            if (spans.Count == config.TraceCapacity) { spans.Dequeue(); Interlocked.Increment(ref evictions); }
            spans.Enqueue(item);
            if (config.Export is {} target && item.Workspace == target.Workspace)
            {
                if (pendingExport.Count < config.TraceCapacity) pendingExport.Enqueue(item);
                else Interlocked.Increment(ref droppedExports);
            }
        }
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(SampleLoopAsync(stoppingToken), DeliveryLoopAsync(stoppingToken));

    private async Task SampleLoopAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(config.SampleSeconds));
        do
        {
            try { await SampleAsync(stoppingToken); }
            catch (Exception) when (!stoppingToken.IsCancellationRequested) { Interlocked.Increment(ref sampleFailures); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task DeliveryLoopAsync(CancellationToken stoppingToken)
    {
        if (delivery is null) return;
        var failures = 0;
        var lastPrune = Stopwatch.GetTimestamp();
        do
        {
            try
            {
                if (Stopwatch.GetElapsedTime(lastPrune) >= TimeSpan.FromMinutes(1))
                {
                    await delivery.PruneEventsAsync(DateTimeOffset.UtcNow.AddDays(-config.RetentionDays), 1024, stoppingToken);
                    lastPrune = Stopwatch.GetTimestamp();
                }
                if (exporter is not null)
                {
                    try
                    {
                        // Drain full pages without waiting a whole sample interval between them.
                        for (int page = 0; page < 8; page++)
                            if (!await ExportAsync(stoppingToken)) break;
                    }
                    finally { if (!stoppingToken.IsCancellationRequested) await ExportTracesAsync(stoppingToken); }
                }
                Volatile.Write(ref exportFailure, null);
                failures = 0;
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                Interlocked.Increment(ref exportFailures);
                Volatile.Write(ref exportFailure, error switch
                {
                    ReceiverRejection => "quarantined",
                    HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } => "rate-limited",
                    HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden } => "authorization",
                    OperationCanceledException => "timeout", InvalidDataException => "protocol",
                    HttpRequestException => "transport", _ => "storage"
                });
                failures = Math.Min(6, failures + 1);
            }
            var delay = exporter is null ? 60 : Math.Max(config.SampleSeconds, 1 << failures);
            await Task.Delay(TimeSpan.FromSeconds(delay), stoppingToken);
        } while (!stoppingToken.IsCancellationRequested);
    }

    private async Task SampleAsync(CancellationToken token)
    {
        var tick = Stopwatch.GetTimestamp();
        var elapsed = previousTick == 0 ? 0 : Stopwatch.GetElapsedTime(previousTick, tick).TotalSeconds;
        using var p = Process.GetCurrentProcess();
        var cpu = Optional(() => p.TotalProcessorTime.TotalSeconds);
        var utilization = elapsed > 0 && cpu >= previousCpu ? (cpu - previousCpu) / elapsed : null;
        previousCpu = cpu;
        var network = Optional(() =>
        {
            long received = 0, sent = 0;
            var active = NetworkInterface.GetAllNetworkInterfaces().Where(i => i.OperationalStatus == OperationalStatus.Up &&
                i.NetworkInterfaceType != NetworkInterfaceType.Loopback).ToArray();
            if (active.Length == 0) throw new NetworkInformationException();
            foreach (var item in active)
            {
                var traffic = item.GetIPStatistics();
                received += traffic.BytesReceived;
                sent += traffic.BytesSent;
            }
            return (Received: received, Sent: sent, Interfaces: string.Join("|", active.Select(i => i.Id).Order(StringComparer.Ordinal)));
        });
        double? rx = null, tx = null;
        if (elapsed > 0 && network is {} n && previousNetwork is {} prior && prior.Interfaces == n.Interfaces &&
            n.Received >= prior.Received && n.Sent >= prior.Sent)
        { rx = (n.Received - prior.Received) / elapsed; tx = (n.Sent - prior.Sent) / elapsed; }
        previousTick = tick;
        previousNetwork = network;
        var volume = Optional(() =>
        {
            var drive = DriveInfo.GetDrives().Where(d => state.StartsWith(d.Name.TrimEnd('/') + "/", StringComparison.Ordinal))
                .MaxBy(d => d.Name.Length) ?? throw new IOException();
            return (Total: drive.TotalSize, Used: drive.TotalSize - drive.TotalFreeSpace);
        });
        var declarations = qualifications();
        SchedulerHealth? scheduler = null;
        var db = "unknown";
        double? latency = null;
        if (database is not null)
        {
            var begin = Stopwatch.GetTimestamp();
            try { scheduler = await RuntimeHealthReader.ReadAsync(database, declarations.Select(d => d.Provider).ToArray(), token); db = "healthy"; }
            catch (Exception) when (!token.IsCancellationRequested) { db = "unavailable"; Interlocked.Increment(ref sampleFailures); }
            latency = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
        }
        int pending;
        lock (gate) pending = pendingExport.Count;
        RuntimeSpan[] invocations;
        lock (gate) invocations = spans.Where(s => s.Operation == nameof(EngineOperation.Inference)).ToArray();
        var providers = declarations.Select(q =>
        {
            var attempts = invocations.Where(s => s.Provider == q.Provider).ToArray();
            var recent = attempts.LastOrDefault();
            var health = q.Qualification == "stale" ? "stale" :
                recent is null ? (q.Qualification == "qualified" ? "healthy" : "unknown") :
                recent.Start < DateTimeOffset.UtcNow.Subtract(ObservationFreshness) ? "stale" :
                recent.ProviderStatus == "Succeeded" ? "healthy" :
                recent.ProviderStatus == "ProviderUnavailable" ? "unavailable" : "degraded";
            return q with { Health = health, ActiveLeases = scheduler?.ProviderLeases.GetValueOrDefault(q.Provider), RetainedAttempts = attempts.Length,
                TransportFailures = attempts.Count(s => s.TransportFailed),
                ObservedOutcomes = attempts.GroupBy(s => s.ProviderStatus ?? "unknown").ToDictionary(g => g.Key, g => g.Count()) };
        }).ToArray();
        var volumeGrowth = elapsed > 0 ? (volume?.Used - previousVolumeUsed) / elapsed : null;
        var databaseGrowth = elapsed > 0 ? (scheduler?.DatabaseBytes - previousDatabaseSize) / elapsed : null;
        previousVolumeUsed = volume?.Used;
        previousDatabaseSize = scheduler?.DatabaseBytes;
        var row = new RuntimeObservation(DateTimeOffset.UtcNow, process, Stopwatch.GetElapsedTime(start).TotalSeconds, cpu,
            utilization, Optional(() => p.WorkingSet64), GC.GetTotalMemory(false), GC.CollectionCount(0), GC.CollectionCount(1),
            GC.CollectionCount(2), Optional(() => p.Threads.Count), volume?.Total, volume?.Used, rx, tx, workers,
            Volatile.Read(ref readyWorkers), Volatile.Read(ref busyWorkers), db, latency, scheduler, providers,
            Interlocked.Read(ref sampleFailures), Interlocked.Read(ref evictions), Interlocked.Read(ref exportFailures),
            Interlocked.Read(ref exportedEvents), Interlocked.Read(ref expired), Volatile.Read(ref lastExportTicks) is > 0 and var ticks
                ? new DateTimeOffset(ticks, TimeSpan.Zero) : null, pending, Interlocked.Read(ref droppedExports),
            Interlocked.Read(ref exportedSpans), Volatile.Read(ref exportFailure), OperationalIncidentHealth.Failures,
            Interlocked.Read(ref authenticationDenials), Interlocked.Read(ref authorizationDenials), volumeGrowth, databaseGrowth,
            scheduler is null ? "unknown" : scheduler.OperationalSchemaReady ? "ready" : "incomplete", pool?.Read())
        { ManagementReady = ManagementReadiness?.Invoke() };
        lock (gate)
        {
            var cutoff = row.ObservedAt.AddDays(-config.RetentionDays);
            while (samples.TryPeek(out var sample) && (samples.Count >= config.HistorySamples || sample.ObservedAt < cutoff)) samples.Dequeue();
            while (spans.TryPeek(out var span) && span.Start < cutoff) spans.Dequeue();
            samples.Enqueue(row);
        }
        Volatile.Write(ref latest, row);
        Persist();
    }

    private static T? Optional<T>(Func<T> read) where T : struct
    {
        try { return read(); }
        catch (Exception e) when (e is PlatformNotSupportedException or NotSupportedException or IOException or
            InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return null; }
    }

    private void Restore()
    {
        if (!File.Exists(state)) return;
        try
        {
            if ((File.GetAttributes(state) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
            using var input = File.OpenRead(state);
            if (input.Length > config.LocalHistoryBytes) throw new InvalidDataException();
            var old = JsonSerializer.Deserialize<RuntimeHistory>(input, RuntimeTelemetryConfiguration.Json);
            if (old is not { Version: 1 } || old.Deployment != config.Deployment) throw new InvalidDataException();
            var cutoff = DateTimeOffset.UtcNow.AddDays(-config.RetentionDays);
            foreach (var s in old.Samples.Where(s => s.ObservedAt >= cutoff).TakeLast(config.HistorySamples)) samples.Enqueue(s);
            foreach (var s in old.Spans.Where(s => s.Start >= cutoff).TakeLast(config.TraceCapacity)) spans.Enqueue(s);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { Interlocked.Increment(ref sampleFailures); }
    }

    private void Persist()
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        // Cap the durable operational cache by serialized bytes as well as element counts.
        var history = History();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(history, RuntimeTelemetryConfiguration.Json);
        while (bytes.Length > config.LocalHistoryBytes)
        {
            lock (gate)
            {
                if (spans.Count > 0)
                {
                    var discard = Math.Max(1, spans.Count / 2);
                    for (int i = 0; i < discard; i++) spans.Dequeue();
                    Interlocked.Add(ref evictions, discard);
                }
                else if (samples.Count > 1)
                {
                    var discard = Math.Max(1, samples.Count / 2);
                    for (int i = 0; i < discard; i++) samples.Dequeue();
                }
                else throw new InvalidDataException("Operational sample exceeds the storage budget.");
            }
            bytes = JsonSerializer.SerializeToUtf8Bytes(History(), RuntimeTelemetryConfiguration.Json);
        }
        var tmp = state + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var file = new FileStream(tmp, new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite }))
                file.Write(bytes);
            File.Move(tmp, state, overwrite: true);
        }
        finally { File.Delete(tmp); }
    }

    public override void Dispose()
    {
        listener.Dispose();
        meter.Dispose();
        pool?.Dispose();
        exporter?.Dispose();
        exportRoot?.Dispose();
        base.Dispose();
    }
}

internal sealed class EvidenceRetention(IOperationalEventDeliveryStore store) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await store.PruneEventsAsync(DateTimeOffset.UtcNow.AddDays(-30), 1024, stoppingToken); }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            { Console.Error.WriteLine("Operational evidence retention delayed."); }
        }
    }
}
