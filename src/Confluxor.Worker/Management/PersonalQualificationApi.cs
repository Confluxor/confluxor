using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Inference;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Confluxor.Worker.Management;

[System.Runtime.Versioning.SupportedOSPlatform("macos")]
internal static partial class PersonalQualificationApi
{
    private const int MaximumBytes = 4096;
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    internal sealed record Selection([property: JsonRequired] int Version,
        [property: JsonRequired] Guid Installation, [property: JsonRequired] PersonalProviderQualification Scope);

    private sealed record Receipt(Guid Operation, string State, Guid? Dispatch, string Provider, string Model,
        string Qualification, bool TerminalConfirmed, bool Accepted, TokenUsage? Usage);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true)]
    [JsonSerializable(typeof(Selection))]
    [JsonSerializable(typeof(Receipt))]
    private sealed partial class PersonalQualificationWire : JsonSerializerContext;

    internal static Selection Load(string file, string pin, Guid owner)
    {
        using var stream = PosixPrivateStorage.OpenDeploymentFile(file);
        if (stream.Length is < 1 or > MaximumBytes) throw new InvalidDataException("Invalid qualification file length.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1 || Convert.ToHexStringLower(SHA256.HashData(bytes)) != pin)
            throw new InvalidDataException("The qualification selection differs from its pin.");
        var value = JsonSerializer.Deserialize(bytes, PersonalQualificationWire.Default.Selection);
        var scope = value?.Scope;
        if (value is not { Version: 1 } || owner == Guid.Empty || value.Installation != owner ||
            scope is null || scope.Owner != owner || scope.Workspace == Guid.Empty || scope.Operation == Guid.Empty ||
            scope.Route is null || !WorkspaceProviderPolicy.ValidProvider(scope.Route.ProviderId) ||
            string.IsNullOrWhiteSpace(scope.Route.Model) || scope.Route.Model.Length > 256 ||
            scope.Route.Model.Any(char.IsControl) || scope.Route.ReasoningEffort is not null ||
            scope.Qualification is not { Length: 64 } || !scope.Qualification.All(char.IsAsciiHexDigit) ||
            !scope.OutputBudgetValid ||
            scope.ExpiresAt - scope.IssuedAt < Lease || scope.ExpiresAt - scope.IssuedAt > TimeSpan.FromMinutes(5))
            throw new InvalidDataException("Invalid personal qualification selection.");
        return value;
    }

    internal static void Map(WebApplication app, string file, string pin, Selection selection,
        ManagementIdentity identity, Func<HttpContext, CryptoEvidence> transport, IAtomicSchedulingStorage storage,
        IOrchestrationPersistence persistence, ProviderRegistry providers, Func<QualifiedGateway?> currentRoute,
        Func<bool> installationCurrent, TimeProvider clock)
    {
        var scope = selection.Scope;
        var scheduler = new DurableScheduling(storage);
        const string path = "/api/v1/platform/personal-qualification/{operation:guid}";
        app.MapGet(path, (HttpContext context, Guid operation) => Handle(context, operation, false));
        app.MapPost(path, (HttpContext context, Guid operation) => Handle(context, operation, true));

        async Task<IResult> Handle(HttpContext context, Guid operation, bool start)
        {
            context.Response.Headers.CacheControl = "no-store";
            if (operation != scope.Operation) return Results.NotFound();
            if (context.Request.QueryString.HasValue ||
                context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
                return Results.BadRequest();
            if (Actor() is not { } actor) return Results.Unauthorized();
            var token = context.RequestAborted;
            var state = await scheduler.ReadPersonalQualificationAsync(scope, token);
            if (start && state is null)
            {
                if (!Current() || currentRoute() is not { } gateway) return Results.StatusCode(503);
                using var effect = CancellationTokenSource.CreateLinkedTokenSource(token, app.Lifetime.ApplicationStopping);
                // The lease has to fit inside the guard's proof, or the guard closes the call before it ends. This asks
                // for a new proof when the current one is nearly done, and sends nothing when it cannot get one.
                if (gateway.SenderProof is not null && !await gateway.EnsureCatalogueLaunchWindowAsync(Lease, effect.Token))
                    return Results.StatusCode(503);
                var admitted = await scheduler.EnqueuePersonalQualificationAsync(scope, Current, effect.Token);
                if (admitted.Status == SchedulingStatus.Applied)
                {
                    var runner = new ScheduledExecution(scheduler, persistence, providers, new Resolver(scope, gateway),
                        clock, hasCurrentIdentity: Current);
                    await runner.RunPersonalQualificationAsync(scope, "personal-qualification", Lease, effect.Token);
                }
                state = await scheduler.ReadPersonalQualificationAsync(scope, token);
            }

            if (Actor() != actor) return Results.Unauthorized();
            if (state?.Job is not { } job) return Results.NotFound();
            var record = job.DispatchId is { } dispatch ? await persistence.GetExecutionAsync(dispatch, token) : null;
            var completion = record?.TaskId == scope.Operation.ToString("D") && record.ProviderId == scope.Route.ProviderId &&
                record.Mode == ExecutionMode.PureInference ? record.Completion : null;
            if (Actor() != actor) return Results.Unauthorized();
            var accepted = job is { State: ScheduledState.Completed, TerminalConfirmed: true } &&
                completion is { Outcome: CoordinatedExecutionOutcome.Succeeded, ExpectedResponseMatched: true };
            return Results.Json(new Receipt(operation, job.State.ToString(), job.DispatchId, scope.Route.ProviderId, scope.Route.Model,
                scope.Qualification, job.TerminalConfirmed, accepted, completion?.Consumption.Tokens), PersonalQualificationWire.Default.Receipt);

            bool Current() => Actor() == actor && installationCurrent() &&
                MatchesRoute(scope, currentRoute(), clock.GetUtcNow());
            ApiActor? Actor()
            {
                try
                {
                    if (!EngineeringGenerations.FileMatches(file, pin, MaximumBytes)) return null;
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                {
                    return null;
                }
                var header = context.Request.Headers.Authorization;
                var crypto = transport(context);
                var candidate = identity.Authorize(header, "platform:providers:read", ApiIdentityKind.User, crypto);
                return candidate?.PrincipalId == selection.Installation &&
                    identity.Authorize(header, "workspace:admin", ApiIdentityKind.User, crypto) == candidate ? candidate : null;
            }
        }
    }

    internal static bool MatchesRoute(PersonalProviderQualification scope, QualifiedGateway? route, DateTimeOffset now) =>
        route is { InstallationCatalogueQualification: true, UsesPersonalSubscription: true, ModelQualificationCurrent: true } &&
        scope.OutputBudgetValid && scope.UseInstalledBuildBudget == (route.PersonalBuildBudget is not null) &&
        scope.Route == route.Route && scope.Qualification == route.EvidenceDigest && scope.OutputTokens == route.OutputTokens &&
        scope.IssuedAt <= now && now < scope.ExpiresAt && route.StatusExpiresAt >= scope.ExpiresAt;

    private sealed class Resolver(PersonalProviderQualification scope, QualifiedGateway gateway) : IGovernedScheduledExecutionResolver
    {
        public Task<ScheduledStepInputs> ResolveInputsAsync(ScheduledWork work, ClarificationEvent? checkpoint, CancellationToken token) =>
            Task.FromResult(checkpoint?.Inputs ?? throw new InvalidOperationException("Missing qualification checkpoint."));

        public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, CancellationToken token) =>
            Task.FromResult<CoordinatedExecutionRequest?>(null);

        public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, ScheduledStepInputs inputs, CancellationToken token)
        {
            var budget = new ExecutionContextBudget(gateway.InputBytes, gateway.InputTokens, scope.OutputTokens, 0);
            var request = ExecutionRequest.ForPureInference(PersonalProviderQualification.Prompt, scope.Route.Model, Timeout)
                with
                {
                    AuthorityExpiresAt = scope.ExpiresAt,
                    ContextBudget = budget,
                    ContextReceipt = new(1, work.WorkVersion, work.WorkVersion, scope.Route.Model, scope.Route.ProviderId,
                        PersonalProviderQualification.WorkReference, budget, [], "")
                };
            return Task.FromResult<CoordinatedExecutionRequest?>(new(scope.Route.ProviderId, work.TaskId, request,
                new(ExecutionMode.PureInference), new() { AllowedModes = [ExecutionMode.PureInference] },
                new() { MaximumOutputTokens = scope.OutputTokens, MaximumDuration = Timeout },
                new() { SubscriptionInference = true, PersonalSubscriptionQualification = scope.Qualification },
                new() { InputTokens = gateway.InputTokens, OutputTokens = scope.OutputTokens, Duration = Timeout }, Timeout)
                { Acceptance = new() { ExpectedTrimmedResponse = "READY", RequireTokenUsage = true } });
        }
    }
}
