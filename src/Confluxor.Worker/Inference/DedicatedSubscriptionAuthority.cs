using System.Net;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Management;
using Confluxor.Worker.Transport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;

namespace Confluxor.Worker.Inference;

/// <summary>Receives an authenticated request and launches the dedicated sender under the authoritative scheduler fence.</summary>
[UnsupportedOSPlatform("windows")]
internal sealed class DedicatedSubscriptionAuthority(
    string directory, QualifiedGateway gateway, Guid deployment,
    ISchedulingReads checkpointStore, ISubscriptionInputDispatchHandoffStorage handoff)
{
    internal Func<Uri, string, HttpMessageHandler>? FixtureTransport { get; init; }

    internal void Map(IEndpointRouteBuilder routes) =>
        routes.MapPost(DedicatedSubscriptionHandoff.Path, (Func<HttpContext, Task<IResult>>)HandleAsync);

    internal async Task<IResult> HandleAsync(HttpContext context)
    {
        try
        {
            if (!context.Request.IsHttps || context.Request.ContentLength > DedicatedSubscriptionHandoff.MaximumPermitBytes ||
                !MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var content) || content.MediaType != "application/json" ||
                context.Request.Headers.ContentEncoding.Count != 0 ||
                !AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization.ToString(), out var authorization) ||
                authorization.Scheme != "Bearer" || !GatewayInferenceProvider.ValidToken(authorization.Parameter))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            using var root = PosixPrivateStorage.OpenDirectory(directory);
            PosixPrivateStorage.RequireExclusiveAcl(root);
            var expected = DedicatedProviderSender.Read(root, "handoff-token.sha256", 32);
            if (!CryptographicOperations.FixedTimeEquals(expected, SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(authorization.Parameter!))))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
                size.MaxRequestBodySize = DedicatedSubscriptionHandoff.MaximumPermitBytes;
            var receipt = await ExecuteAsync(context.Request.Body, context.RequestAborted);
            return receipt is null ? Results.StatusCode(StatusCodes.Status403Forbidden) : Results.Json(receipt, QualifiedGateway.Json);
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
            CryptographicException or InvalidOperationException or Confluxor.Persistence.PostgreSql.PostgreSqlPersistenceException)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    internal async Task<DedicatedSubscriptionHandoff.Receipt?> ExecuteAsync(Stream input, CancellationToken token)
    {
        if (gateway.Evidence.DedicatedSubscription is not { } qualification || deployment == Guid.Empty ||
            gateway.Evidence.SubscriptionInputLimits is not { } baseline || !gateway.ModelQualificationCurrent)
            return null;
        byte[] body = new byte[DedicatedSubscriptionHandoff.MaximumPermitBytes + 1];
        int count = await input.ReadAtLeastAsync(body, body.Length, throwOnEndOfStream: false, token);
        if (count == body.Length)
            return null;
        var exactBody = body.AsSpan(0, count).ToArray();
        var intent = JsonSerializer.Deserialize<DedicatedProviderSender.Permit>(exactBody, QualifiedGateway.Json);
        if (intent is not { Version: 1, Operation: "exclusive-provider-send-v1", Scope: { } scope, DispatchBinding: { } binding } ||
            scope.Workspace == Guid.Empty || scope.Dispatch == Guid.Empty || scope.Member == Guid.Empty || scope.WorkId == Guid.Empty ||
            !DedicatedSubscriptionHandoff.MatchesBinding(binding, scope, gateway) ||
            !Qualified(scope, intent) || intent.WorkspaceSubscriptionInputLimits is not { Valid: true } proposed)
            return null;

        var payload = ProviderPreventiveLimits.LocalSubscriptionPayload(gateway.Route.Model, intent.Prompt,
            baseline.Tighten(proposed), out var words);
        if (payload is null || DedicatedProviderSender.Digest(payload) != intent.RequestSha256)
            return null;

        var checkpoint = await checkpointStore.ReadCheckpointAsync(binding.Job, binding.LeaseEpoch, token);
        if (checkpoint.Current?.ProviderDispatch != binding || checkpoint.Job is not
            { State: ScheduledState.Dispatching, DispatchId: { } dispatch, Lease: { } lease } ||
            dispatch != binding.Dispatch || lease.JobId != binding.Job || lease.Epoch != binding.LeaseEpoch ||
            checkpoint.Job.Work.TaskId != scope.Task || checkpoint.Job.Work.WorkVersion != scope.Revision)
            return null;
        var check = new SubscriptionInputDispatchCheck(gateway.Route.ProviderId, baseline, words, payload.Length, deployment)
        { CommittedDispatch = binding };

        using var root = PosixPrivateStorage.OpenDirectory(directory);
        PosixPrivateStorage.RequireExclusiveAcl(root);
        var configurationBytes = DedicatedProviderSender.Read(root, "configuration.json", 16384);
        if (DedicatedProviderSender.Digest(configurationBytes) != qualification.ConfigurationSha256)
            return null;
        var configuration = JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(configurationBytes, QualifiedGateway.Json);
        if (configuration is not { RequireCommittedHandoff: true } || configuration.Route != gateway.DedicatedSubscriptionRoute ||
            configuration.AuthorizationKeySha256 != qualification.AuthorityKeySha256 || configuration.InputTokens != gateway.InputTokens ||
            configuration.PriceVersion != gateway.PriceVersion || configuration.TransportPolicy != gateway.Evidence.TransportPolicy ||
            configuration.SenderUid != PosixPrivateStorage.User || configuration.SenderUid == 0 ||
            configuration.WorkerUid == 0 || configuration.SenderUid == configuration.WorkerUid)
            return null;

        var key = DedicatedProviderSender.Read(root, "permit-authority.pkcs8", 4096);
        byte[] signature;
        try
        {
            using var signer = ECDsa.Create();
            signer.ImportPkcs8PrivateKey(key, out var consumed);
            if (consumed != key.Length || signer.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7" ||
                DedicatedProviderSender.Digest(signer.ExportSubjectPublicKeyInfo()) != qualification.AuthorityKeySha256)
                return null;
            signature = signer.SignData(exactBody, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        finally { CryptographicOperations.ZeroMemory(key); }

        using var frame = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(
            new QualifiedGateway.Envelope(1, "ES256", exactBody, signature), QualifiedGateway.Json));
        var sender = new DedicatedProviderSender(directory, gateway.Clock, FixtureTransport ?? CreateTransport);
        var result = await sender.ExecuteAsync(frame, token, Launch);
        var usage = DedicatedSubscriptionHandoff.ValidUsage(result.Usage) ? result.Usage : null;
        var valid = result.Status == ExecutionStatus.Succeeded && usage?.OutputTokens <= gateway.OutputTokens &&
            !string.IsNullOrWhiteSpace(result.FinalResponse) && System.Text.Encoding.UTF8.GetByteCount(result.FinalResponse) <= gateway.OutputBytes;
        var status = result.Status == ExecutionStatus.Succeeded && !valid ? ExecutionStatus.InvalidOutput : result.Status;
        return new(scope.Dispatch, DedicatedProviderSender.Digest(exactBody), status,
            valid ? result.FinalResponse : null, usage);

        async Task<HttpResponseMessage> Launch(Func<CancellationToken, Task<HttpResponseMessage>> start, CancellationToken ct)
        {
            var pending = await handoff.BeginSubscriptionInputHandoffAsync(lease, binding.Dispatch, check, Begin, ct);
            return pending is null ? new HttpResponseMessage(HttpStatusCode.Forbidden) : await pending;

            Task<HttpResponseMessage> Begin(CancellationToken launchToken)
            {
                var operation = CancellationTokenSource.CreateLinkedTokenSource(ct);
                try
                {
                    using var cutoff = launchToken.UnsafeRegister(
                        static state => _ = ((CancellationTokenSource)state!).CancelAsync(), operation);
                    launchToken.ThrowIfCancellationRequested();
                    operation.Token.ThrowIfCancellationRequested();
                    var started = Qualified(scope, intent) ? start(operation.Token)
                        : Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
                    return AwaitOperationAsync(started, operation);
                }
                catch
                {
                    operation.Dispose();
                    throw;
                }
            }

            static async Task<HttpResponseMessage> AwaitOperationAsync(Task<HttpResponseMessage> pending, CancellationTokenSource operation)
            {
                using (operation)
                    return await pending;
            }
        }
    }

    private bool Qualified(ScheduledProviderScope scope, DedicatedProviderSender.Permit intent)
    {
        var now = gateway.Clock.GetUtcNow();
        return gateway.ModelQualificationCurrent && gateway.Quota is { Snapshot: { OrdinaryUsageAllowed: true,
                RateLimits: { SpendControlReached: false, Primary.UsedPercent: <= 95 } } }
            && intent.ConfigurationSha256 == gateway.Evidence.DedicatedSubscription!.ConfigurationSha256
            && intent.Endpoint == gateway.DedicatedSubscriptionRoute.Endpoint.AbsoluteUri && intent.Model == gateway.Route.Model
            && intent.InputTokens == gateway.InputTokens && intent.OutputTokens == gateway.OutputTokens
            && intent.PriceVersion == gateway.PriceVersion && intent.ReservedUsd == 0
            && !string.IsNullOrWhiteSpace(scope.Task) && !string.IsNullOrWhiteSpace(scope.Revision)
            && intent.Issued <= now && intent.Deadline > now && intent.Deadline <= gateway.StatusExpiresAt
            && intent.Deadline - intent.Issued <= TimeSpan.FromSeconds(30);
    }

    private static HttpMessageHandler CreateTransport(Uri endpoint, string policy) => policy switch
    {
        "tls13" => NativeInferenceRoute.Transport(endpoint, SslProtocols.Tls13),
        "hybrid-required" => HybridCurlTransport.RequireConfigured().Handler(uri => uri == endpoint),
        _ => throw new InvalidOperationException("Unsupported dedicated transport policy.")
    };
}
