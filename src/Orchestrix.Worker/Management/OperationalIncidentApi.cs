using System.Collections.Immutable;
using System.Text.Json.Serialization.Metadata;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

internal static class OperationalIncidentApi
{
    internal static void Map(WebApplication app, PostgreSqlOrchestrationPersistence store,
        Func<HttpContext, Guid?> currentAdmin, RuntimeTelemetry runtime, IIncidentNotificationSink? notificationSink = null)
    {
        const string prefix = "/api/v1/workspaces/{workspace:guid}/observability";
        var slots = new SemaphoreSlim(4);
        var routes = app.MapGroup(prefix).AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            context.Response.Headers.CacheControl = "no-store";
            if (!slots.Wait(0)) return Results.StatusCode(429);
            var initial = context.RequestAborted;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(initial);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            context.RequestAborted = deadline.Token;
            try
            {
                if (!Guid.TryParse(context.Request.RouteValues["workspace"]?.ToString(), out var workspace) ||
                    currentAdmin(context) is not { } actor ||
                    !await store.HasOperationalGrantAsync(workspace, actor, true, deadline.Token) ||
                    currentAdmin(context) != actor) return Results.NotFound();
                context.Items[typeof(OperationalIncidentApi)] = actor;
                var result = await next(invocation);
                if (context.Response.HasStarted) return Results.Empty;
                return currentAdmin(context) == actor &&
                    await store.HasOperationalGrantAsync(workspace, actor, true, deadline.Token) &&
                    currentAdmin(context) == actor ? result : Results.NotFound();
            }
            catch when (context.Response.HasStarted) { context.Abort(); return Results.Empty; }
            catch (OperationalQueryCapacityException) { return Results.StatusCode(429); }
            catch (Exception e) when (e is PostgreSqlPersistenceException or OperationCanceledException) { return Results.StatusCode(503); }
            finally { context.RequestAborted = initial; slots.Release(); }
        });
        routes.MapGet("/notifications", async (HttpContext context, Guid workspace) =>
            await Disclose(context, workspace, "incident-notifications", "",
                await store.ReadNotificationInboxAsync(workspace, context.RequestAborted), OperationalPolicyWire.Default.ImmutableArrayIncidentDelivery));
        routes.MapGet("/policies", async (HttpContext context, Guid workspace) =>
            await Disclose(context, workspace, "incident-policies", "",
                (await store.IncidentPoliciesAsync(workspace, context.RequestAborted)).Select(p => p.Policy).ToImmutableArray(),
                OperationalPolicyWire.Default.ImmutableArrayOperationalRule));
        routes.MapGet("/policies/{rule:guid}/versions", async (HttpContext context, Guid workspace, Guid rule, int? after) =>
            after is < 0 or > 1024 ? Results.BadRequest() : await Disclose(context, workspace, "incident-policy-versions",
                FormattableString.Invariant($"{rule:D}/{after ?? 0}"),
                await store.IncidentVersionsAsync(workspace, rule, after ?? 0, context.RequestAborted),
                OperationalPolicyWire.Default.ImmutableArrayOperationalPolicyVersion));
        routes.MapGet("/incidents", async (HttpContext context, Guid workspace) =>
            await Disclose(context, workspace, "incidents", "",
                await store.ReadIncidentsAsync(workspace, context.RequestAborted), OperationalPolicyWire.Default.ImmutableArrayOperationalIncident));
        routes.MapGet("/incidents/{rule:guid}/history", async (HttpContext context, Guid workspace, Guid rule) =>
            await Disclose(context, workspace, "incident-history", rule.ToString("D"),
                await store.IncidentHistoryAsync(workspace, rule, context.RequestAborted), OperationalPolicyWire.Default.ImmutableArrayIncidentHistory));

        async Task<IResult> Disclose<T>(HttpContext context, Guid workspace, string view, string resource, T value, JsonTypeInfo<T> serializer)
        {
            var actor = Actor(context);
            var decision = new OperationalDisclosure(workspace, actor, view, resource, []);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, serializer);
            bool Current() => currentAdmin(context) == actor;
            var sent = await store.DeliverOperationalResponseAsync(decision, bytes, Current,
                ct => BoundedResponseHandoff.WriteAsync(context, bytes, Current, ct), context.RequestAborted);
            return sent ? Results.Empty : Results.NotFound();
        }
        routes.MapPost("/incidents/{rule:guid}/ack", async (HttpContext context, Guid workspace, Guid rule, long revision) =>
        {
            if (revision <= 0 || context.Request.ContentLength is > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding"))
                return Results.BadRequest();
            var actor = Actor(context);
            return await store.AcknowledgeIncidentAsync(workspace, rule, revision, actor,
                () => currentAdmin(context) == actor, context.RequestAborted)
                ? Results.NoContent() : Results.Conflict();
        });
        routes.MapPost("/policies/{rule:guid}", async (HttpContext context, Guid workspace, Guid rule) =>
        {
            if (!context.Request.HasJsonContentType() || context.Request.ContentLength is not (> 0 and <= 8192) ||
                context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false } size)
                return Results.BadRequest();
            size.MaxRequestBodySize = 8192;
            OperationalRule? policy;
            try { policy = await context.Request.ReadFromJsonAsync(OperationalPolicyWire.Default.OperationalRule, context.RequestAborted); }
            catch (JsonException) { return Results.BadRequest(); }
            // Host-wide resource measurements are instance-operator data, outside a workspace administrator's grant.
            if (policy is null || policy.Rule != rule || !policy.Valid(DateTimeOffset.UtcNow) ||
                policy.RequiresInstanceGrant && runtime.OperationsWorkspace != workspace) return Results.BadRequest();
            if (policy.Baseline is { } baseline)
            {
                var snapshot = await store.ReadOperationalSnapshotAsync(runtime.QuerySnapshotRows, runtime.QuerySnapshotBytes, context.RequestAborted);
                var reference = await OperationalIntelligence.ProjectAsync(snapshot, store, workspace, baseline.ReferenceStart,
                    baseline.ReferenceEnd, baseline.Task, null, context.RequestAborted);
                var measured = OperationalMeasurements.Compare(snapshot, reference, baseline, policy.Metric, baseline.ReferenceEnd);
                if (measured.CohortState != "Comparable" || measured.Value != baseline.Expected || measured.Samples != baseline.ReferenceSamples)
                    return Results.UnprocessableEntity();
            }
            var actor = Actor(context);
            return await store.AddIncidentPolicyAsync(workspace, actor, policy,
                () => currentAdmin(context) == actor, context.RequestAborted)
                ? Results.NoContent() : Results.Conflict();
        });
        // The management host owns this loop and its cancellation; no additional daemon or listener is needed.
        Task? loop = null;
        var sink = notificationSink ?? (runtime.IncidentDestination == "local-log" ? (IIncidentNotificationSink)new LocalIncidentLog(app.Logger) : new LocalIncidentInbox());
        app.Lifetime.ApplicationStarted.Register(() => loop = RunAsync(store, runtime, sink, app.Lifetime.ApplicationStopping));
        app.Lifetime.ApplicationStopped.Register(() => { try { loop?.GetAwaiter().GetResult(); } catch (OperationCanceledException) { } });
    }

    private static Guid Actor(HttpContext context) => (Guid)context.Items[typeof(OperationalIncidentApi)]!;

    private static async Task RunAsync(PostgreSqlOrchestrationPersistence store, RuntimeTelemetry runtime, IIncidentNotificationSink sink, CancellationToken token)
    {
        Guid? workspaceCursor = null, ruleCursor = null;
        DateTimeOffset nextPrune = DateTimeOffset.MinValue;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            try
            {
                var page = await store.IncidentPolicyPageAsync(workspaceCursor, ruleCursor, token);
                if (page.Any(p => p.Policy.Enabled))
                {
                    var snapshot = await store.ReadOperationalSnapshotAsync(runtime.QuerySnapshotRows, runtime.QuerySnapshotBytes, token);
                    foreach (var entry in page.Where(p => p.Policy.Enabled))
                    {
                        try
                        {
                            var now = DateTimeOffset.UtcNow;
                            var sample = entry.Policy.RequiresInstanceGrant
                                ? entry.Workspace == runtime.OperationsWorkspace ? OperationalMeasurements.Host(runtime.History(), entry.Policy, now) : new OperationalSample(null, 0, now)
                                : await OperationalMeasurements.ReadAsync(store, snapshot, entry.Workspace, entry.Policy, now, token);
                            await store.EvaluateIncidentAsync(entry.Workspace, entry.Policy, sample, now, token);
                        }
                        catch (Exception error) when (error is PostgreSqlPersistenceException or InvalidOperationException or ArgumentException or OperationalQueryCapacityException)
                        { OperationalIncidentHealth.RecordFailure(); }
                    }
                }
                workspaceCursor = page.Length == 32 ? page[^1].Workspace : null;
                ruleCursor = page.Length == 32 ? page[^1].Policy.Rule : null;
                for (var i = 0; i < 32 && await store.DeliverIncidentAsync(sink, token); i++) { }
                if (DateTimeOffset.UtcNow >= nextPrune)
                {
                    await store.PruneDeliveredIncidentsAsync(DateTimeOffset.UtcNow - TimeSpan.FromDays(runtime.IncidentRetentionDays), token);
                    nextPrune = DateTimeOffset.UtcNow.AddMinutes(1);
                }
            }
            catch (Exception error) when (error is PostgreSqlPersistenceException or InvalidOperationException or ArgumentException or OperationalQueryCapacityException)
            { OperationalIncidentHealth.RecordFailure(); }
        } while (await timer.WaitForNextTickAsync(token));
    }

    // Delivery is the committed workspace inbox acknowledgement on the transition. No external destination is opened.
    private sealed class LocalIncidentLog(ILogger logger) : IIncidentNotificationSink
    {
        public Task DeliverAsync(IncidentDelivery notification, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            logger.LogInformation("Operational incident {Workspace} {Rule} revision {Revision} {Transition} severity {Severity}",
                notification.Workspace, notification.Rule, notification.Revision, notification.Transition, notification.Severity);
            return Task.CompletedTask;
        }
    }

    private sealed class LocalIncidentInbox : IIncidentNotificationSink
    {
        public Task DeliverAsync(IncidentDelivery notification, CancellationToken token)
        { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    }
}

internal static class OperationalIncidentHealth
{
    private static long failures;
    internal static long Failures => Interlocked.Read(ref failures);
    internal static void RecordFailure() => Interlocked.Increment(ref failures);
}

internal sealed partial class RuntimeTelemetry
{
    internal int IncidentRetentionDays => config.RetentionDays;
}

[JsonSerializable(typeof(ImmutableArray<IncidentDelivery>))]
[JsonSerializable(typeof(ImmutableArray<OperationalRule>))]
[JsonSerializable(typeof(ImmutableArray<OperationalPolicyVersion>))]
[JsonSerializable(typeof(ImmutableArray<OperationalIncident>))]
[JsonSerializable(typeof(ImmutableArray<IncidentHistory>))]
[JsonSerializable(typeof(OperationalRule))]
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true, MaxDepth = 6)]
internal partial class OperationalPolicyWire : JsonSerializerContext;
