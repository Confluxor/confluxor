using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Confluxor.Core.Observability;

namespace Confluxor.Worker.Management;

internal sealed partial class RuntimeTelemetry
{
    private sealed record RejectedBatch(Guid Deployment, Guid Workspace, Guid Destination, long Through);
    private sealed class ReceiverRejection : Exception;
    private sealed class ExportAuthorityUnavailable : InvalidOperationException;
    private long? rejectedThrough;

    private void ReadQuarantine()
    {
        var path = state + ".rejected";
        if (!File.Exists(path)) return;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || new FileInfo(path).Length > 512)
            throw new InvalidDataException("Invalid export quarantine.");
        using var input = File.OpenRead(path);
        var block = JsonSerializer.Deserialize<RejectedBatch>(input, RuntimeTelemetryConfiguration.Json);
        if (block is null || block.Through <= 0) throw new InvalidDataException("Invalid export quarantine.");
        if (block.Deployment == config.Deployment && block.Workspace == config.Export?.Workspace &&
            block.Destination == config.Export.Destination) rejectedThrough = block.Through;
    }

    private void Quarantine(long through)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        rejectedThrough = through;
        var path = state + ".rejected";
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var output = new FileStream(temp, new FileStreamOptions { Mode = FileMode.CreateNew,
                Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite }))
            {
                JsonSerializer.Serialize(output, new RejectedBatch(config.Deployment, config.Export!.Workspace,
                    config.Export.Destination, through), RuntimeTelemetryConfiguration.Json);
                output.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    private X509Certificate2? exportRoot;

    private HttpClient CreateExporter(HttpMessageHandler? transport)
    {
        var secret = Environment.GetEnvironmentVariable("CONFLUXOR_OBSERVABILITY_EXPORT_TOKEN");
        if (string.IsNullOrWhiteSpace(secret) || secret.Length > 4096 || secret.Any(char.IsControl))
            throw new InvalidOperationException("A scoped export credential is required.");
        var handler = transport ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false, MaxConnectionsPerServer = 1,
            ConnectTimeout = TimeSpan.FromSeconds(2)
        };
        if (config.Export?.LoopbackTrustRootPem is {} path)
        {
            if (!config.Export.Valid || handler is not SocketsHttpHandler sockets || new FileInfo(path).Length is <= 0 or > 32768)
                throw new InvalidDataException("Invalid loopback receiver trust anchor.");
            exportRoot = X509Certificate2.CreateFromPem(File.ReadAllText(path));
            sockets.SslOptions.CertificateChainPolicy = new()
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                DisableCertificateDownloads = true,
                RevocationMode = X509RevocationMode.Offline,
                CustomTrustStore = { exportRoot },
                ApplicationPolicy = { new Oid("1.3.6.1.5.5.7.3.1") }
            };
        }
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 8192 };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        return client;
    }

    private static string Nanos(DateTimeOffset at) => checked((at.UtcTicks - DateTimeOffset.UnixEpoch.Ticks) * 100)
        .ToString(CultureInfo.InvariantCulture);
    private static object Attribute(string key, string value) => new { key, value = new { stringValue = value } };

    // OTLP/HTTP JSON. Only the configured workspace's durable projection leaves this service.
    private async Task<bool> ExportAsync(CancellationToken token)
    {
        var target = config.Export!;
        var batch = await delivery!.ReadDeliveryAsync(target.Workspace, target.Destination, config.BatchSize, token);
        Interlocked.Exchange(ref expired, batch.Expired);
        if (batch.Events.IsEmpty) return false;
        if (rejectedThrough.HasValue && batch.Events[0].Sequence <= rejectedThrough)
            throw new ReceiverRejection();
        var records = batch.Events.Select(e =>
        {
            if (e.Workspace != target.Workspace || e.SchemaVersion != 1 || e.Sequence <= batch.Cursor ||
                e.Kind is not ("job" or "clarification" or "dispatch-input" or "reservation" or "settlement" or
                    "membership" or "member-credit" or "verification" or "source-authority" or "draft-approval" or "security-decision" or
                    "draft-publication" or "capacity" or "review") ||
                (e.TraceId is null) != (e.SpanId is null) || e.TraceId is {} trace && (trace.Length != 32 ||
                    !trace.All(char.IsAsciiHexDigit)) || e.SpanId is {} span && (span.Length != 16 || !span.All(char.IsAsciiHexDigit))) throw new InvalidDataException("Export scope or version differs.");
            var attrs = new List<object>
            {
                Attribute("confluxor.event.sequence", e.Sequence.ToString(CultureInfo.InvariantCulture)),
                Attribute("confluxor.workspace", target.Workspace.ToString("D")),
                Attribute("confluxor.persisted_unix_nano", Nanos(e.PersistedAt))
            };
            if (e.Job is {} job) attrs.Add(Attribute("confluxor.job", job.ToString("D")));
            if (e.Run is {} run) attrs.Add(Attribute("confluxor.run", run.ToString("D")));
            if (e.TaskId is {} task) attrs.Add(Attribute("confluxor.task", task.ToString("D")));
            if (e.Kind != "membership" && e.SourceId is {} source) attrs.Add(Attribute("confluxor.source", source.ToString("D")));
            if (e.Dispatch is {} dispatch) attrs.Add(Attribute("confluxor.dispatch", dispatch.ToString("D")));
            if (e.LeaseEpoch is {} epoch) attrs.Add(Attribute("confluxor.lease_epoch", epoch.ToString(CultureInfo.InvariantCulture)));
            if (e.State is {} stateCode) attrs.Add(Attribute("confluxor.state", stateCode.ToString(CultureInfo.InvariantCulture)));
            if (e.Reason is {} reason) attrs.Add(Attribute("confluxor.reason", reason.ToString(CultureInfo.InvariantCulture)));
            return new { timeUnixNano = Nanos(e.ObservedAt), observedTimeUnixNano = Nanos(e.PersistedAt),
                traceId = e.TraceId, spanId = e.SpanId, body = new { stringValue = e.Kind }, attributes = attrs };
        }).ToArray();
        var payload = new { resourceLogs = new[] { new {
            resource = new { attributes = new[] { Attribute("service.name", "confluxor-management"),
                Attribute("confluxor.deployment", config.Deployment.ToString("D")) } },
            scopeLogs = new[] { new { scope = new { name = "Confluxor.BusinessEvents", version = "1" }, logRecords = records } }
        } } };
        try { await SendAsync("logs", "rejectedLogRecords", payload, token); }
        catch (ReceiverRejection)
        {
            Quarantine(batch.Events[^1].Sequence);
            throw;
        }
        if (await delivery.AcknowledgeDeliveryAsync(target.Workspace, target.Destination, batch.Cursor, batch.Events[^1].Sequence, token))
        {
            Interlocked.Add(ref exportedEvents, records.Length);
            Interlocked.Exchange(ref lastExportTicks, DateTimeOffset.UtcNow.UtcTicks);
            return records.Length == config.BatchSize;
        }
        return false;
    }

    private async Task SendAsync(string signal, string rejectionField, object payload, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonSerializerOptions.Web);
        if (delivery is not IGovernanceDecisionJournal journal)
        {
            await SendToReceiverAsync(signal, rejectionField, bytes, token);
            return;
        }
        var target = config.Export!;
        var endpoint = new Uri(target.Endpoint, "v1/" + signal);
        var content = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var policy = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"operational-delivery-v1\n{config.Deployment:D}\n{target.Workspace:D}\n{target.Destination:D}\n{endpoint.AbsoluteUri}"))));
        var request = Guid.NewGuid();
        if (currentExport?.Invoke() == false)
        {
            await Record(GovernanceOutcome.Denied, token);
            throw new InvalidOperationException("Export declaration or credential epoch was withdrawn.");
        }
        await Record(GovernanceOutcome.Allowed, token);
        await Record(GovernanceOutcome.Unconfirmed, token);
        try { await SendToReceiverAsync(signal, rejectionField, bytes, token); }
        catch (Exception error)
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await Record(error is ReceiverRejection or ExportAuthorityUnavailable ? GovernanceOutcome.Denied : GovernanceOutcome.Unconfirmed, budget.Token);
            throw;
        }
        using var acknowledgement = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await Record(GovernanceOutcome.Resolved, acknowledgement.Token);

        Task Record(GovernanceOutcome outcome, CancellationToken ct) => journal.RecordGovernanceDecisionAsync(
            new(GovernanceRule.DeliveryAuthority, outcome, request, ArtifactDigest: content, PolicyDigest: policy,
                Deployment: config.Deployment)
            { Workspace = target.Workspace, Recipient = target.Destination },
            outcome == GovernanceOutcome.Denied ? SecurityDecision.AuthorityDenied : SecurityDecision.AuthorityAllowed, ct);
    }

    private sealed class ScopedExportContent : HttpContent
    {
        private readonly ReadOnlyMemory<byte> payload;
        private readonly Func<bool>? current;
        internal ScopedExportContent(byte[] bytes, Func<bool>? current)
        {
            payload=bytes;
            this.current=current;
            Headers.ContentType=new MediaTypeHeaderValue("application/json") { CharSet="utf-8" };
        }

        protected override bool TryComputeLength(out long length) { length=payload.Length; return true; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken token)
        {
            for (var offset=0; offset<payload.Length;)
            {
                token.ThrowIfCancellationRequested();
                if (current?.Invoke()==false) throw new IOException("Export authority was withdrawn before payload transfer.");
                var count=Math.Min(64*1024,payload.Length-offset);
                await stream.WriteAsync(payload.Slice(offset,count),token);
                offset+=count;
            }
        }
    }

    private IDisposable? AcquireExportEpoch()
    {
        try { return holdExportEpoch?.Invoke(); }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        { throw new ExportAuthorityUnavailable(); }
    }

    private async Task SendToReceiverAsync(string signal, string rejectionField, byte[] payload, CancellationToken token)
    {
        // The HTTP stack can transmit authorization headers before invoking HttpContent.
        // The credential coordinator must wait for even a header-only, interrupted request.
        using var epoch = AcquireExportEpoch();
        using var body = new ScopedExportContent(payload,currentExport);
        if (currentExport?.Invoke() == false) throw new ExportAuthorityUnavailable();
        using var response = await exporter!.PostAsync(new Uri(config.Export!.Endpoint, "v1/" + signal), body, token);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge or
            HttpStatusCode.UnsupportedMediaType or HttpStatusCode.UnprocessableEntity)
            throw new ReceiverRejection();
        if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException("OTLP receiver denied batch.", null, response.StatusCode);
        var bytes = await response.Content.ReadAsByteArrayAsync(token);
        if (response.Content.Headers.ContentType?.MediaType != "application/json" || bytes.Length == 0)
            throw new InvalidDataException("Missing OTLP JSON acknowledgement.");
        using var ack = ReadAcknowledgement(bytes);
        if (ack.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid OTLP acknowledgement.");
        if (ack.RootElement.TryGetProperty("partialSuccess", out var partial))
        {
            if (partial.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid partial acknowledgement.");
            if (partial.TryGetProperty(rejectionField, out var rejected) && rejected.ToString() != "0")
                throw new ReceiverRejection();
        }
    }

    private static JsonDocument ReadAcknowledgement(byte[] bytes)
    {
        try { return JsonDocument.Parse(bytes, new() { AllowDuplicateProperties = false }); }
        catch (JsonException error)
        {
            // A malformed or ambiguous reply never proves receiver acceptance.
            throw new InvalidDataException("Invalid OTLP acknowledgement.", error);
        }
    }

    private async Task ExportTracesAsync(CancellationToken token)
    {
        RuntimeSpan[] batch;
        lock (gate) batch = pendingExport.Take(config.BatchSize).ToArray();
        if (batch.Length == 0) return;
        var payload = new { resourceSpans = new[] { new {
            resource = new { attributes = new[] { Attribute("service.name", "confluxor-management"),
                Attribute("confluxor.deployment", config.Deployment.ToString("D")),
                Attribute("service.instance.id", process.ToString("D")) } },
            scopeSpans = new[] { new { scope = new { name = EngineTrace.SourceName, version = "1" },
                spans = batch.Select(s => new { traceId = s.Trace, spanId = s.Span, parentSpanId = s.Parent,
                    links = s.Links, name = s.Operation, kind = 1, startTimeUnixNano = Nanos(s.Start),
                    endTimeUnixNano = Nanos(s.Start.AddMilliseconds(s.Milliseconds)),
                    attributes = new[] { ("confluxor.job", s.Job), ("confluxor.task", s.Task),
                        ("confluxor.workspace", s.Workspace), ("confluxor.dispatch", s.Dispatch) }
                        .Where(pair => pair.Item2.HasValue).Select(pair => Attribute(pair.Item1, pair.Item2!.Value.ToString("D"))) }) } }
        } } };
        try
        {
            await SendAsync("traces", "rejectedSpans", payload, token);
            Interlocked.Add(ref exportedSpans, batch.Length);
        }
        catch (Exception e) when (!token.IsCancellationRequested)
        {
            if (e is not ReceiverRejection && ++spanRetries < 3) throw;
            Interlocked.Add(ref droppedExports, batch.Length);
            RemoveBatch();
            throw;
        }
        RemoveBatch();

        void RemoveBatch()
        {
            lock (gate) foreach (var _ in batch) pendingExport.Dequeue();
            spanRetries = 0;
        }
    }

    internal string Prometheus() => Prometheus(Read());

    internal static string Prometheus(RuntimeObservation? sample)
    {
        var text = new StringBuilder();
        void Gauge(string name, double? value)
        {
            if (value is {} n && double.IsFinite(n))
                text.Append("confluxor_").Append(name).Append(' ').Append(n.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
        }
        if (sample is not {} r) return "";
        Gauge("http_authentication_denials_total", r.AuthenticationDenials);
        Gauge("http_authorization_denials_total", r.AuthorizationDenials);
        Gauge("process_cpu_seconds_total", r.ProcessCpuSeconds);
        Gauge("process_cpu_cores", r.ProcessCpuCores);
        Gauge("process_resident_bytes", r.ResidentBytes);
        Gauge("process_managed_heap_bytes", r.ManagedHeapBytes);
        Gauge("process_uptime_seconds", r.UptimeSeconds);
        Gauge("process_threads", r.Threads);
        Gauge("gc_gen0_collections_total", r.Gen0Collections);
        Gauge("gc_gen1_collections_total", r.Gen1Collections);
        Gauge("gc_gen2_collections_total", r.Gen2Collections);
        Gauge("host_volume_used_bytes", r.VolumeUsedBytes);
        Gauge("host_volume_bytes", r.VolumeBytes);
        Gauge("host_network_receive_bytes_per_second", r.HostNetworkReceiveBytesPerSecond);
        Gauge("host_network_send_bytes_per_second", r.HostNetworkSendBytesPerSecond);
        Gauge("scheduler_queue_depth", r.Scheduler?.Queued);
        Gauge("scheduler_oldest_eligible_seconds", r.Scheduler?.OldestEligibleSeconds);
        Gauge("scheduler_active_leases", r.Scheduler?.ActiveLeases);
        Gauge("scheduler_recovery_backlog", r.Scheduler?.Reconciliation);
        Gauge("scheduler_paused", r.Scheduler?.Paused);
        Gauge("worker_ready", r.ReadyWorkers);
        Gauge("worker_capacity", r.WorkerCapacity);
        Gauge("database_read_milliseconds", r.DatabaseReadMilliseconds);
        Gauge("host_volume_growth_bytes_per_second", r.VolumeGrowthBytesPerSecond);
        Gauge("database_growth_bytes_per_second", r.DatabaseGrowthBytesPerSecond);
        Gauge("database_connections", r.Scheduler?.DatabaseConnections);
        Gauge("database_bytes", r.Scheduler?.DatabaseBytes);
        Gauge("telemetry_sample_failures_total", r.SampleFailures);
        Gauge("trace_evictions_total", r.TraceEvictions);
        Gauge("incident_evaluation_failures_total", r.IncidentFailures);
        Gauge("export_failures_total", r.ExportFailures);
        Gauge("export_expired_unacknowledged_total", r.ExpiredUndelivered);
        return text.ToString();
    }
}
