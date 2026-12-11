using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Confluxor.Worker.Management;

internal static partial class LocalPersonalIdentityApi
{
    private const string Route = "/api/v1/local-identity";
    private sealed record Profile(bool Available);
    private sealed record Request([property: JsonRequired] string Purpose);

    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(Profile))]
    [JsonSerializable(typeof(Request))]
    [JsonSerializable(typeof(LocalPersonalIdentity.Grant))]
    private sealed partial class NativePersonalIdentityJson : JsonSerializerContext;

    internal static void Map(WebApplication app, LocalPersonalIdentity identity, IOwnerBootstrapFenceStore fence,
        IGovernanceDecisionJournal journal, int port)
    {
        // One native authentication panel at a time. Limit failed or dismissed prompt retries.
        var prompt = new SemaphoreSlim(1, 1);
        var last = 0L;
        var origin = FormattableString.Invariant($"https://127.0.0.1:{port}");
        app.MapGet(Route, (HttpContext context) =>
            Allowed(context) ? Results.Json(new Profile(true), NativePersonalIdentityJson.Default.Profile) : Results.NotFound());
        app.MapPost(Route, async (HttpContext context) =>
        {
            if (!Allowed(context) || !identity.Current()) return Results.NotFound();
            if (!context.Request.HasJsonContentType() || context.Request.ContentLength is not (> 0 and <= 128) ||
                context.Request.Headers.ContainsKey("Transfer-Encoding"))
                return Results.BadRequest();
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } maximum)
                maximum.MaxRequestBodySize = 128;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, app.Lifetime.ApplicationStopping);
            deadline.CancelAfter(TimeSpan.FromSeconds(110));
            Request? input;
            try { input = await JsonSerializer.DeserializeAsync(context.Request.Body, NativePersonalIdentityJson.Default.Request, deadline.Token); }
            catch (JsonException) { return Results.BadRequest(); }
            if (!LocalPersonalIdentity.IsPurpose(input?.Purpose)) return Results.BadRequest();
            if (!prompt.Wait(0)) return Results.StatusCode(429);
            try
            {
                if (last != 0 && TimeProvider.System.GetElapsedTime(last) < TimeSpan.FromSeconds(2))
                    return Results.StatusCode(429);
                last = TimeProvider.System.GetTimestamp();
                var grant = await identity.AuthorizeAsync(input!.Purpose, fence, journal, deadline.Token);
                ManagementGovernanceHttp.AlreadyRecorded(context);
                if (grant is null) return Results.Unauthorized();
                if (input.Purpose == "withdraw") return Results.NoContent();
                if (!identity.Current() || deadline.IsCancellationRequested)
                {
                    identity.EndSession(grant.AccessToken);
                    return Results.StatusCode(503);
                }
                return Results.Json(grant, NativePersonalIdentityJson.Default.Grant);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException or
                InvalidOperationException or InvalidDataException or PostgreSqlPersistenceException or System.ComponentModel.Win32Exception)
            { return Results.StatusCode(503); }
            finally { prompt.Release(); }
        });
        app.MapDelete(Route, async (HttpContext context) =>
        {
            if (!Allowed(context) || !identity.Current()) return Results.NotFound();
            var authorization = context.Request.Headers.Authorization;
            if (authorization.Count != 1 || authorization[0] is not { Length: 50 } header ||
                !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || !identity.EndSession(header[7..]))
                return Results.Unauthorized();
            await journal.RecordGovernanceDecisionAsync(new(GovernanceRule.WorkspaceAuthorization, GovernanceOutcome.Changed,
                Guid.NewGuid(), identity.Principal, Deployment: identity.Principal), SecurityDecision.AuthorityAllowed,
                app.Lifetime.ApplicationStopping);
            return Results.NoContent();
        });

        bool Allowed(HttpContext context)
        {
            context.Response.Headers.CacheControl = "no-store";
            var origins = context.Request.Headers.Origin;
            return context.Request.IsHttps && context.Request.Host.Host == "127.0.0.1" && context.Request.Host.Port == port &&
                context.Connection.LocalPort == port && IPAddress.Loopback.Equals(context.Connection.RemoteIpAddress) &&
                ManagementHost.Transport(context) == CryptoEvidence.VerifiedClassical &&
                context.Request.Query.Count == 0 &&
                (origins.Count == 0 || origins.Count == 1 && origins[0] == origin);
        }
    }
}
