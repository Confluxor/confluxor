using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Observability;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

internal static partial class RuntimeObservationApi
{
    private sealed record Operations(int Version, string Source, Guid Deployment, string Freshness,
        int? ActiveAlerts, bool Ready, RuntimeObservation? Latest, RuntimeObservation[] History, OperationTiming[] Timings);

    internal static void Map(WebApplication app, ManagementApi api, RuntimeTelemetry telemetry, QueueState queue,
        bool rehearsal, Func<Guid, CancellationToken, Task<int>>? readActiveAlerts)
    {
        app.MapGet("/api/v1/observability/metrics", (HttpRequest request) =>
            Read(request.HttpContext, metrics: true));
        app.MapGet("/api/v1/observability/operations", (HttpRequest request) =>
            Read(request.HttpContext, metrics: false));

        async Task<IResult> Read(HttpContext context, bool metrics)
        {
            var status = api.ReaderStatus(context);
            if (status != 200) return Results.StatusCode(status);
            if (context.Request.Query.Count != 0) return Results.BadRequest();
            if (!telemetry.ObservationPolicyCurrent()) return Results.StatusCode(503);
            if (metrics)
                return await api.DeliverBytes(context, () => Encoding.UTF8.GetBytes(telemetry.Prometheus()),
                    contentType: "text/plain; version=0.0.4; charset=utf-8", sourceCurrent: telemetry.ObservationPolicyCurrent);

            int? alerts = null;
            if (telemetry.OperationsWorkspace is { } workspace && readActiveAlerts is not null)
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                deadline.CancelAfter(TimeSpan.FromSeconds(2));
                try { alerts = await readActiveAlerts(workspace, deadline.Token); }
                catch (Exception error) when (error is PostgreSqlPersistenceException or OperationCanceledException)
                { /* Preserve unknown alert count when the configured source is unavailable. */ }
            }
            var history = telemetry.History();
            var latest = telemetry.Read();
            var clock = TimeProvider.System;
            var started = clock.GetTimestamp();
            var now = clock.GetUtcNow();
            var window = new OperationalDisclosureWindow(latest?.ObservedAt.Add(telemetry.ObservationFreshness), now, started, clock);
            var freshness = latest is null ? "Unknown" : window.Open ? "Current" : "Stale";
            var response = new Operations(1, rehearsal ? "Synthetic provider rehearsal" : "Deployment", history.Deployment,
                freshness, alerts, queue.Ready, latest, history.Samples.TakeLast(60).ToArray(),
                history.Spans.GroupBy(span => span.Operation).OrderBy(group => group.Key)
                    .Select(group => OperationTiming.From(group.Key, group.Select(span => span.Milliseconds))).ToArray());
            return await api.DeliverBytes(context, () => JsonSerializer.SerializeToUtf8Bytes(response, MachineOperationsWire.Default.Operations),
                sourceCurrent: () => telemetry.ObservationPolicyCurrent() && (freshness != "Current" || window.Open));
        }
    }

    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
    [JsonSerializable(typeof(Operations))]
    private sealed partial class MachineOperationsWire : JsonSerializerContext;
}
