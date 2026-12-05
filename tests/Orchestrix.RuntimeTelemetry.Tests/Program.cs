using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Orchestrix.Core.Observability;
using Orchestrix.Worker.Management;

int count = 0;
void Check(bool condition, string title)
{
    if (!condition) throw new Exception(title);
    Console.WriteLine("PASS " + title);
    count++;
}
var dir = Directory.CreateTempSubdirectory("orchestrix-telemetry-").FullName;
var workspace = Guid.NewGuid();
var job = Guid.NewGuid();
var task = Guid.NewGuid();
var cfg = new RuntimeTelemetryConfiguration(1, 1, 4, 16, 1, 4, Guid.NewGuid(),
    new(workspace, Guid.NewGuid(), new Uri("https://receiver.invalid")));
var env = "ORCHESTRIX_OBSERVABILITY_EXPORT_TOKEN";
var old = Environment.GetEnvironmentVariable(env);
try
{
    if (args is ["--sampler-idle", "on" or "off"])
    {
        await SamplerIdleProbe.RunAsync(dir, args[1] == "on");
        return;
    }
    if (args is ["--receiver", var profilePath, var expectation])
    {
        var profile = RuntimeTelemetryConfiguration.Load(profilePath);
        var destination = profile.Export ?? throw new InvalidOperationException();
        var evidence = new Delivery(destination.Workspace);
        using var runtime = new RuntimeTelemetry(profile, dir, 1, null, evidence, () => []);
        using (EngineTrace.Start(EngineOperation.Stage, job, destination.Workspace, task)) { }
        await runtime.StartAsync(default);
        if (expectation == "deliver")
            await Until(() => evidence.Cursor == 7 && runtime.Read()?.ExportedSpans > 0);
        else
        {
            await Until(() => runtime.Read()?.LastExportFailure == "transport");
            Check(evidence.Cursor == 0, "untrusted receiver cannot advance progress");
        }
        await runtime.StopAsync(default);
        Console.WriteLine("Loopback OTLP transport checked.");
        return;
    }
    Environment.SetEnvironmentVariable(env, "synthetic-test-only");
    var file = Path.Combine(dir, "profile.json");
    File.WriteAllText(file, JsonSerializer.Serialize(cfg, RuntimeTelemetryConfiguration.Json));
    Check(RuntimeTelemetryConfiguration.Load(file) == cfg, "versioned profile round-trip");
    foreach (var bad in new[] { cfg with { TraceCapacity = 1000000 }, cfg with { Version = 0 },
        cfg with { Export = cfg.Export! with { LoopbackTrustRootPem = file } },
        cfg with { Export = cfg.Export! with { Endpoint = new Uri("http://receiver.invalid") } } })
    {
        File.WriteAllText(file, JsonSerializer.Serialize(bad, RuntimeTelemetryConfiguration.Json));
        try { RuntimeTelemetryConfiguration.Load(file); throw new Exception("profile accepted"); }
        catch (InvalidDataException) { Check(true, "unsafe profile rejected"); }
    }
    HistoryNetworkChecks.Network(Check);
    var store = new Delivery(workspace);
    var receiver = new Receiver();
    using (var service = new RuntimeTelemetry(cfg, dir, 2, null, store, () => [], receiver))
    {
        using (var parent = EngineTrace.Start(EngineOperation.WorkerExecution, job, workspace, task))
        {
            parent!.SetTag("Authorization", "secret-marker");
            await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
            {
                using var stage = EngineTrace.Start(EngineOperation.Stage, job);
                await Task.Yield();
            }));
        }
        var trace = service.ForTask(workspace, task, new HashSet<Guid> { job });
        var root = trace.Single(s => s.Operation == "WorkerExecution");
        Check(trace.Count(s => s.Parent == root.Span && s.Trace == root.Trace && s.Milliseconds >= 0) == 2,
            "parallel stages inherit exact workflow identity");
        Check(service.ForTask(Guid.NewGuid(), task, new HashSet<Guid> { job }).Length == 0, "foreign workspace denied by span filter");
        using (EngineTrace.Start(EngineOperation.Stage, job, Guid.NewGuid(), task)) { }
        for (int i = 0; i < 24; i++)
            using (EngineTrace.Start(EngineOperation.Routing, job, workspace, task)) { }
        Check(service.History().Spans.Length == 16, "recent trace retention stays bounded at saturation");
        await service.StartAsync(default);
        await Until(() => receiver.Requests.Count >= 2 && service.Read() != null);
        Check(service.History().Samples.First().ProcessCpuCores == null && service.Read()!.DatabaseHealth == "unknown",
            "first interval and unconfigured database retain missing state");
        Check(store.Cursor == 0, "receiver outage retains durable cursor");
        receiver.Accept = true;
        await Until(() => store.Cursor == 7 && service.Read()!.ExportedEvents == 1);
        var current = service.Read()!;
        Check(current.ResidentBytes > 0 && current.ProcessCpuCores >= 0 && current.ProcessCpuSeconds >= 0,
            "real process sample differentiates elapsed CPU and utilization");
        Check(current.TraceEvictions > 0 && current.ExportFailures > 0 && current.DroppedTraceExports > 0,
            "trace capacity and exporter loss accounted");
        Check(receiver.Requests.All(row => !row.Contains("secret-marker") && !row.Contains("synthetic-test-only")),
            "unapproved tags and authorization absent from export");
        var logs = receiver.Requests.Where(s => s.Contains("resourceLogs")).ToArray();
        Check(logs.Length >= 2 && logs.All(s => s.Contains("orchestrix.event.sequence")), "OTLP retries contain stable business identity");
        Check(receiver.Requests.Any(s => s.Contains("resourceSpans")), "standard trace export exercised");
        Check(service.Prometheus().Contains("orchestrix_process_cpu_cores ") && !service.Prometheus().Contains(job.ToString()),
            "Prometheus values use fixed dimensions");
        await service.StopAsync(default);
        HistoryNetworkChecks.History(service.History(), Check);
    }
    using (var service = new RuntimeTelemetry(cfg with { Export = null }, dir, 2, null, null, () => []))
        Check(service.History().Samples.Length >= 2 && service.History().Spans.Length == 16,
            "bounded local history survives restart");
    var held = new Delivery(workspace);
    var partial = new Receiver { Accept = true, Ack = """{"partialSuccess":{"rejectedLogRecords":"1"}}""" };
    using (var service = new RuntimeTelemetry(cfg, dir, 1, null, held, () => [], partial))
    {
        await service.StartAsync(default);
        await Until(() => service.Read()?.LastExportFailure == "quarantined");
        Check(held.Cursor == 0 && partial.Requests.Count == 1, "partial OTLP acceptance quarantines the unacknowledged batch");
        await service.StopAsync(default);
    }
    var repaired = new Receiver { Accept = true };
    using (var service = new RuntimeTelemetry(cfg, dir, 1, null, held, () => [], repaired))
    {
        await service.StartAsync(default);
        await Until(() => service.Read()?.LastExportFailure == "quarantined");
        Check(held.Cursor == 0 && repaired.Requests.IsEmpty, "restart preserves quarantined sequence without blind replay");
        await service.StopAsync(default);
    }
    Console.WriteLine($"{count} passed, 0 failed, 0 skipped.");
}
finally
{
    Environment.SetEnvironmentVariable(env, old);
    Directory.Delete(dir, true);
}

static async Task Until(Func<bool> ready)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    while (!ready()) await Task.Delay(30, timeout.Token);
}

sealed class Delivery(Guid workspace) : IOperationalEventDeliveryStore
{
    public long Cursor;
    readonly OperationalEvent record = new(7,1,"job",workspace,Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),
        1,null,null,1,2,null,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,null,null);
    public Task<OperationalDeliveryBatch> ReadDeliveryAsync(Guid scope,Guid destination,int limit,CancellationToken token)
    {
        if (scope != workspace) throw new InvalidOperationException();
        return Task.FromResult(new OperationalDeliveryBatch(Cursor, 0, Cursor < record.Sequence ? [record] : []));
    }
    public Task<bool> AcknowledgeDeliveryAsync(Guid scope,Guid destination,long expected,long next,CancellationToken token) =>
        Task.FromResult(Interlocked.CompareExchange(ref Cursor,next,expected) == expected);
    public Task<int> PruneEventsAsync(DateTimeOffset cutoff,int limit,CancellationToken token) => Task.FromResult(0);
}

sealed class Receiver : HttpMessageHandler
{
    internal volatile bool Accept;
    internal string Ack = "{}";
    internal ConcurrentQueue<string> Requests = new();
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        Requests.Enqueue(await request.Content!.ReadAsStringAsync(token));
        return new HttpResponseMessage(Accept ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable)
            { Content = new StringContent(Ack,Encoding.UTF8,"application/json") };
    }
}
