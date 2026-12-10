using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Confluxor.Core.Observability;
using Confluxor.Persistence.PostgreSql;

namespace Confluxor.Worker.Management;

internal static partial class GuardrailHistoryApi
{
    private sealed record Page(Guid Workspace, Guid Grant, IReadOnlyList<GuardrailHistoryRow> Rows,
        string Source, string? NextAfter);

    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
    [JsonSerializable(typeof(Page))]
    private sealed partial class GuardrailHistoryWire : JsonSerializerContext;

    internal static void Map(WebApplication app, ManagementIdentity identity, PostgreSqlOrchestrationPersistence store,
        Func<HttpContext, CryptoEvidence> transport, Func<IDisposable>? holdEpoch)
    {
        var slots = new SemaphoreSlim(4);
        app.MapGet("/api/v1/workspaces/{workspace:guid}/governance/exception-history/{grant:guid}",
            async (HttpContext context, Guid workspace, Guid grant) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            ApiActor? Owner() => identity.ReauthenticatedOwner(context.Request.Headers.Authorization, transport(context));
            if (Owner() is not { } actor) return Results.Unauthorized();
            GuardrailHistoryCursor? after = null;
            var query = context.Request.Query;
            if (workspace == Guid.Empty || grant == Guid.Empty ||
                context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true ||
                query.Count != 0 && (query.Count != 1 || !query.TryGetValue("after", out var raw) ||
                    raw.Count != 1 || (after = Decode(raw[0])) is null))
                return Results.BadRequest();
            if (!slots.Wait(0)) return Results.StatusCode(429);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            bool Current() => Owner() == actor;
            try
            {
                var page = await store.ReadGuardrailHistoryAsync(workspace, actor.PrincipalId, grant, after, deadline.Token);
                if (page is null) return Results.NotFound();
                var response = new Page(workspace, grant, page.Rows, "retained-exception-decisions",
                    page.NextAfter is { } next ? Encode(next) : null);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(response, GuardrailHistoryWire.Default.Page);
                var scope = new OperationalDisclosure(workspace, actor.PrincipalId, "exception-history",
                    after is null ? "" : Encode(after), []) { ExceptionGrant = grant };
                using var epoch = holdEpoch?.Invoke();
                var sent = await store.DeliverWithCurrentAuthorityAsync(scope, bytes, Current,
                    (current, token) => BoundedResponseHandoff.WriteAsync(context, bytes, current, token), deadline.Token);
                ManagementGovernanceHttp.AlreadyRecorded(context);
                return sent ? Results.Empty : Results.NotFound();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                InvalidOperationException or OperationCanceledException or PostgreSqlPersistenceException)
            {
                if (!context.Response.HasStarted) return Results.StatusCode(503);
                context.Abort();
                return Results.Empty;
            }
            finally { slots.Release(); }
        });
    }

    private static string Encode(GuardrailHistoryCursor cursor) =>
        FormattableString.Invariant($"{cursor.At.UtcTicks}.{cursor.Source}.{cursor.Request:N}.{cursor.Ordinal}");

    private static GuardrailHistoryCursor? Decode(string? raw)
    {
        if (raw is not { Length: > 0 and <= 80 } || raw.Split('.') is not [var ticks, var stream, var id, var order] ||
            !long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out var at) ||
            at < DateTimeOffset.UnixEpoch.UtcTicks || at > DateTimeOffset.MaxValue.UtcTicks ||
            stream is not ("0" or "1") || !Guid.TryParseExact(id, "N", out var request) || request == Guid.Empty ||
            !long.TryParse(order, NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal) || ordinal <= 0)
            return null;
        return new(new DateTimeOffset(at, TimeSpan.Zero), stream[0] - '0', request, ordinal);
    }
}
