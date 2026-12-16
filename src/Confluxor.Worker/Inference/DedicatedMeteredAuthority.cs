using System.Net;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Management;
using Microsoft.AspNetCore.Http;
using Microsoft.Win32.SafeHandles;

namespace Confluxor.Worker.Inference;

/// <summary>Fences every upstream metered stage against the original funding authority.</summary>
[UnsupportedOSPlatform("windows")]
internal sealed class DedicatedMeteredAuthority(string directory, QualifiedGateway gateway, DedicatedMeteredAuthority.BeginDispatch beginDispatch)
{
    internal delegate Task<Task<HttpResponseMessage>?> BeginDispatch(ProviderDispatchBinding binding, string task, string promptSha256,
        decimal maximumUsd, string priceVersion, DateTimeOffset deadline, Func<CancellationToken, Task<HttpResponseMessage>> begin,
        CancellationToken token);

    internal Func<Uri, string, HttpMessageHandler>? FixtureTransport { get; init; }

    internal async Task<IResult> HandleAsync(HttpContext context)
    {
        var request = context.Request;
        try
        {
            if (!request.IsHttps || request.ContentLength > DedicatedSubscriptionHandoff.MaximumPermitBytes ||
                !MediaTypeHeaderValue.TryParse(request.ContentType, out var content) || content.MediaType != "application/json" ||
                request.Headers.ContentEncoding.Count != 0 ||
                !AuthenticationHeaderValue.TryParse(request.Headers.Authorization.ToString(), out var authorization) ||
                authorization.Scheme != "Bearer" || !GatewayInferenceProvider.ValidToken(authorization.Parameter))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            using var root = PosixPrivateStorage.OpenDirectory(directory);
            PosixPrivateStorage.RequireExclusiveAcl(root);
            var expected = DedicatedProviderSender.Read(root, "handoff-token.sha256", 32);
            if (!CryptographicOperations.FixedTimeEquals(expected, SHA256.HashData(Encoding.ASCII.GetBytes(authorization.Parameter!))))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            var receipt = await ExecuteAsync(root, request.Body, context.RequestAborted);
            return receipt is null ? Results.StatusCode(StatusCodes.Status403Forbidden) : Results.Json(receipt, QualifiedGateway.Json);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            JsonException or CryptographicException or InvalidOperationException or Confluxor.Persistence.PostgreSql.PostgreSqlPersistenceException)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    private async Task<DedicatedMeteredHandoff.Receipt?> ExecuteAsync(SafeFileHandle root, Stream input, CancellationToken token)
    {
        if (gateway.Evidence.DedicatedMetered is not { } qualification || gateway.Evidence.Native is not { } route ||
            !gateway.ModelQualificationCurrent)
            return null;
        byte[] body = new byte[DedicatedSubscriptionHandoff.MaximumPermitBytes + 1];
        int count = await input.ReadAtLeastAsync(body, body.Length, throwOnEndOfStream: false, token);
        if (count == body.Length)
            return null;
        var exactBody = body.AsSpan(0, count).ToArray();
        var permit = JsonSerializer.Deserialize<DedicatedProviderSender.Permit>(exactBody, QualifiedGateway.Json);
        if (permit is not { Version: 1, Operation: "exclusive-provider-send-v1", Scope: { } scope, DispatchBinding: { } binding,
                WorkspaceSubscriptionInputLimits: null } || scope.Workspace == Guid.Empty || scope.Dispatch == Guid.Empty ||
            scope.Member == Guid.Empty || scope.WorkId == Guid.Empty || string.IsNullOrWhiteSpace(scope.Task) ||
            !DedicatedMeteredHandoff.MatchesBinding(binding, scope, gateway) || !Qualified(permit) ||
            string.IsNullOrWhiteSpace(permit.Prompt) || permit.Prompt.Length > route.InputBytes ||
            Encoding.UTF8.GetByteCount(permit.Prompt) > route.InputBytes)
            return null;

        using var content = BedrockConverseProvider.CreateContent(permit.Prompt, permit.OutputTokens);
        if (DedicatedProviderSender.Digest(await content.ReadAsByteArrayAsync(token)) != permit.RequestSha256)
            return null;

        var settings = DedicatedProviderSender.Read(root, "configuration.json", 16384);
        if (DedicatedProviderSender.Digest(settings) != qualification.ConfigurationSha256 ||
            JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(settings, QualifiedGateway.Json) is not
                { RequireCommittedHandoff: true } configuration ||
            configuration.Route != route || configuration.AuthorizationKeySha256 != qualification.AuthorityKeySha256 ||
            configuration.InputTokens != gateway.InputTokens || configuration.PriceVersion != gateway.PriceVersion ||
            configuration.TransportPolicy != gateway.Evidence.TransportPolicy || configuration.Tariff != gateway.Evidence.BedrockPricing ||
            configuration.SenderUid != PosixPrivateStorage.User || configuration.SenderUid == 0 ||
            configuration.WorkerUid == 0 || configuration.SenderUid == configuration.WorkerUid)
            return null;

        var promptSha256 = DedicatedProviderSender.PromptDigest(permit.Prompt);
        var signature = Sign(root, exactBody, qualification.AuthorityKeySha256);
        if (signature is null)
            return null;
        using var frame = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(
            new QualifiedGateway.Envelope(1, "ES256", exactBody, signature), QualifiedGateway.Json));
        var sender = new DedicatedProviderSender(directory, gateway.Clock,
            FixtureTransport ?? ((uri, _) => NativeInferenceRoute.Transport(uri, SslProtocols.Tls13)));
        Guid? requestId = null;
        var result = await sender.ExecuteAsync(frame, token, Launch, id => requestId = id);
        var usage = DedicatedSubscriptionHandoff.ValidUsage(result.Usage) ? result.Usage : null;
        var validOutput = result.Status == ExecutionStatus.Succeeded && requestId is not null && usage is not null &&
            usage.InputTokens <= (permit.LocalInputUpperBound ?? gateway.InputTokens) && usage.OutputTokens <= gateway.OutputTokens &&
            !string.IsNullOrWhiteSpace(result.FinalResponse) && Encoding.UTF8.GetByteCount(result.FinalResponse) <= gateway.OutputBytes;
        var status = result.Status == ExecutionStatus.Succeeded && !validOutput ? ExecutionStatus.InvalidOutput : result.Status;
        return new(scope.Dispatch, DedicatedProviderSender.Digest(exactBody), status,
            validOutput ? result.FinalResponse : null, usage, requestId);

        async Task<HttpResponseMessage> Launch(Func<CancellationToken, Task<HttpResponseMessage>> start, CancellationToken ct)
        {
            var pending = await beginDispatch(binding, scope.Task, promptSha256, permit.ReservedUsd, permit.PriceVersion, permit.Deadline, Begin, ct);
            return pending is null ? new HttpResponseMessage(HttpStatusCode.Forbidden) : await pending;

            Task<HttpResponseMessage> Begin(CancellationToken launchToken)
            {
                var operation = CancellationTokenSource.CreateLinkedTokenSource(ct);
                try
                {
                    using var cutoff = launchToken.UnsafeRegister(static item => _ = ((CancellationTokenSource)item!).CancelAsync(), operation);
                    launchToken.ThrowIfCancellationRequested();
                    operation.Token.ThrowIfCancellationRequested();
                    var started = Qualified(permit) ? start(operation.Token)
                        : Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
                    return AwaitOperationAsync(started, operation);
                }
                catch { operation.Dispose(); throw; }
            }
        }
    }

    private static byte[]? Sign(SafeFileHandle root, byte[] body, string keyDigest)
    {
        var key = DedicatedProviderSender.Read(root, "permit-authority.pkcs8", 4096);
        try
        {
            using var signer = ECDsa.Create();
            signer.ImportPkcs8PrivateKey(key, out var consumed);
            if (consumed != key.Length || signer.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7" ||
                DedicatedProviderSender.Digest(signer.ExportSubjectPublicKeyInfo()) != keyDigest)
                return null;
            return signer.SignData(body, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static async Task<HttpResponseMessage> AwaitOperationAsync(Task<HttpResponseMessage> pending, CancellationTokenSource operation)
    {
        using (operation)
            return await pending;
    }

    private bool Qualified(DedicatedProviderSender.Permit permit)
    {
        var route = gateway.Evidence.Native!;
        var now = gateway.Clock.GetUtcNow();
        var inputBound = route.LocalInputBound(gateway.Evidence.ModelRevision, permit.Prompt, gateway.InputTokens, permit.Deadline);
        return (route.LocalInputAccounting is null || inputBound is not null) && inputBound == permit.LocalInputUpperBound &&
            gateway.ModelQualificationCurrent && permit.ConfigurationSha256 == gateway.Evidence.DedicatedMetered!.ConfigurationSha256 &&
            permit.Endpoint == route.Endpoint.AbsoluteUri && permit.Model == route.Model && permit.PriceVersion == gateway.PriceVersion &&
            permit.InputTokens == gateway.InputTokens && permit.OutputTokens == gateway.OutputTokens &&
            permit.Issued <= now && permit.Deadline > now && permit.Deadline <= gateway.StatusExpiresAt &&
            permit.Deadline - permit.Issued <= TimeSpan.FromSeconds(30) && permit.ReservedUsd > 0 &&
            permit.ReservedUsd <= gateway.MaximumUsd && decimal.Round(permit.ReservedUsd, 6) == permit.ReservedUsd &&
            ProviderPreventiveLimits.BedrockExposure(gateway.Evidence.BedrockPricing, route,
                permit.PriceVersion, inputBound ?? permit.InputTokens, permit.OutputTokens, permit.ReservedUsd, permit.Deadline) is not null;
    }
}
