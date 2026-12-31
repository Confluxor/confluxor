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
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Win32.SafeHandles;

namespace Confluxor.Worker.Inference;

/// <summary>Receives an authenticated request and launches the dedicated sender under the authoritative scheduler fence.</summary>
[UnsupportedOSPlatform("windows")]
internal sealed class DedicatedSubscriptionAuthority(
    string directory, QualifiedGateway gateway, Guid deployment,
    ISenderDispatchAuthority handoff)
{
    internal bool PinnedPersonalTransport { get; init; }
    internal PersonalSenderInstallation? PersonalInstallation { get; init; }
    internal Func<Uri, string, HttpMessageHandler>? FixtureTransport { get; init; }

    /// <summary>Set only for a sender under its own account that works with the guard. Then every call needs a proof.</summary>
    internal PersonalGuardedRoute? Guarded { get; init; }
    /// <summary>Where that sender keeps the latest general proof, which makes its route current.</summary>
    internal PersonalProofSource? Proofs { get; init; }

    internal async Task<IResult> HandleAsync(HttpContext context)
    {
        try
        {
            var outcomeRead = DedicatedSubscriptionHandoff.IsOutcomeRead(context.Request.ContentType);
            var requestLimit = outcomeRead ? DedicatedSubscriptionHandoff.OutcomeBindingBytes : DedicatedSubscriptionHandoff.PermitLimit(gateway);
            if (!context.Request.IsHttps || context.Request.ContentLength > requestLimit ||
                !outcomeRead && (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var content) || content.MediaType != "application/json") ||
                context.Request.Headers.ContentEncoding.Count != 0 ||
                !AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization.ToString(), out var authorization) ||
                authorization.Scheme != "Bearer" || !GatewayInferenceProvider.ValidToken(authorization.Parameter))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            using var root = PosixPrivateStorage.OpenDirectory(directory);
            PosixPrivateStorage.RequireExclusiveAcl(root);
            var expected = DedicatedProviderSender.Read(root, "handoff-token.sha256", 32);
            if (!CryptographicOperations.FixedTimeEquals(expected, SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(authorization.Parameter!))))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            SenderProof.Refusal? proof = null;
            if (Guarded is not null && !outcomeRead)
            {
                if (PersonalGuardedRoute.ReadProof(context.Request.Headers) is not { } sent)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                // Checked once, here. A refusal stops the call, with its reason, before the guard is asked.
                proof = Proofs?.Accept(sent) ?? Guarded.Accept(sent);
            }
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
                size.MaxRequestBodySize = requestLimit;
            if (outcomeRead)
            {
                context.Response.Headers.CacheControl = "no-store";
                var outcome = await ReadOutcomeAsync(root, context.Request.Body, context.RequestAborted);
                return outcome is null ? Results.NotFound() : Results.Json(outcome, QualifiedGateway.Json);
            }
            var receipt = await ExecuteAsync(context.Request.Body, context.RequestAborted, proof);
            return receipt is null ? Results.StatusCode(StatusCodes.Status403Forbidden) : Results.Json(receipt, QualifiedGateway.Json);
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
            CryptographicException or InvalidOperationException or Confluxor.Persistence.PostgreSql.PostgreSqlPersistenceException)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    private async Task<DedicatedSubscriptionHandoff.Outcome?> ReadOutcomeAsync(SafeFileHandle root,
        Stream input, CancellationToken token)
    {
        if (!gateway.UsesPersonalSubscription || PersonalInstallation is null ||
            gateway.Evidence.DedicatedSubscription is not { } qualification) return null;
        byte[] bytes = new byte[DedicatedSubscriptionHandoff.OutcomeBindingBytes + 1];
        int count = await input.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, token);
        if (count == bytes.Length ||
            JsonSerializer.Deserialize<ProviderDispatchBinding>(bytes.AsSpan(0, count), QualifiedGateway.Json) is not { } binding ||
            !DedicatedSubscriptionHandoff.MatchesOutcomeEpoch(binding, gateway) || binding.FundingAuthority is not null ||
            !QualifiedGateway.ValidDigest(binding.ReservationDigest)) return null;
        var configuration = ReadSenderConfiguration(root, qualification);
        if (configuration is null) return null;
        var limit = PersonalBuildTechnicalBounds.ReceiptBytes(gateway.OutputBytes) + DedicatedSubscriptionHandoff.OutcomeBindingBytes;
        if (ExclusiveProviderDispatch.ReadSubscriptionOutcome(configuration, binding, limit) is { } receipt)
            return new(binding, receipt);
        // Host reconciles only an uncertain dispatch. A personal Build permit that no send ever claimed
        // is fenced here, so it is provably not sent and can never be sent later.
        if (gateway.PersonalBuildBudget is null || !binding.PersonalProviderManagedSubscription) return null;
        using var turn = Guarded?.TakeTurn(binding.Job);
        if (Guarded is not null && turn is null) return null;
        var fence = ExclusiveProviderDispatch.UnclaimedFenceDigest(binding);
        if (ExclusiveProviderDispatch.FenceUnclaimedSubscription(configuration, binding, fence, fence, limit) is not { } fenced)
            return null;
        Console.Error.WriteLine(FormattableString.Invariant(
            $"Personal subscription reconciliation fenced an unclaimed permit as not sent: dispatch={binding.Dispatch}"));
        return new(binding, fenced);
    }

    /// <summary>Records a scope-only reason for a database authority refusal in the sender log.</summary>
    internal static void ReportDatabaseRefusal(Guid dispatch, string reason) => Report(dispatch, "database", reason);

    private static void Report(Guid dispatch, string stage, string reason) => Console.Error.WriteLine(FormattableString.Invariant(
        $"Personal subscription send refused before transmission: dispatch={dispatch} stage={stage} reason={reason}"));

    private DedicatedProviderSender.Configuration? ReadSenderConfiguration(SafeFileHandle root,
        QualifiedGateway.DedicatedSubscriptionQualification qualification)
    {
        var bytes = DedicatedProviderSender.Read(root, "configuration.json", 16384);
        if (DedicatedProviderSender.Digest(bytes) != qualification.ConfigurationSha256) return null;
        var configuration = JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(bytes, QualifiedGateway.Json);
        return configuration is { RequireCommittedHandoff: true } && configuration.Route == gateway.DedicatedSubscriptionRoute &&
            configuration.AuthorizationKeySha256 == qualification.AuthorityKeySha256 && configuration.InputTokens == gateway.InputTokens &&
            configuration.PriceVersion == gateway.PriceVersion && configuration.TransportPolicy == gateway.Evidence.TransportPolicy &&
            PersonalSenderInstallation.Allows(configuration, PersonalInstallation, directory, Guarded?.Service) ? configuration : null;
    }

    internal async Task<DedicatedSubscriptionHandoff.Receipt?> ExecuteAsync(Stream input, CancellationToken token, SenderProof.Refusal? proof = null)
    {
        if (gateway.Evidence.DedicatedSubscription is not { } qualification || deployment == Guid.Empty ||
            gateway.Evidence.SubscriptionInputLimits is not { } baseline || !gateway.ModelQualificationCurrent)
            return Refuse(Guid.Empty, "gateway-qualification");
        byte[] body = new byte[DedicatedSubscriptionHandoff.PermitLimit(gateway) + 1];
        int count = await input.ReadAtLeastAsync(body, body.Length, throwOnEndOfStream: false, token);
        if (count == body.Length)
            return Refuse(Guid.Empty, "permit-size");
        var exactBody = body.AsSpan(0, count).ToArray();
        var intent = JsonSerializer.Deserialize<DedicatedProviderSender.Permit>(exactBody, QualifiedGateway.Json);
        if (intent is not { Version: 1, Operation: "exclusive-provider-send-v1", Scope: { } scope, DispatchBinding: { } binding } ||
            scope.Workspace == Guid.Empty || scope.Dispatch == Guid.Empty || scope.Member == Guid.Empty || scope.WorkId == Guid.Empty)
            return Refuse(Guid.Empty, "permit-shape");
        if (!DedicatedSubscriptionHandoff.MatchesBinding(binding, scope, gateway))
            return Refuse(scope.Dispatch, "dispatch-binding");
        if (!Qualified(scope, intent))
            return Refuse(scope.Dispatch, "permit-qualification");
        if (intent.WorkspaceSubscriptionInputLimits is not { } proposed ||
            !(gateway.PersonalBuildBudget is null ? proposed.Valid : proposed.ValidPersonalWire))
            return Refuse(scope.Dispatch, "input-limits");

        var payload = ProviderPreventiveLimits.LocalSubscriptionPayload(gateway.Route.Model, intent.Prompt,
            baseline.Tighten(proposed), out var words, personalBuild: gateway.PersonalBuildBudget is not null);
        if (payload is null || DedicatedProviderSender.Digest(payload) != intent.RequestSha256)
            return Refuse(scope.Dispatch, "request-digest");

        var check = new SubscriptionInputDispatchCheck(gateway.Route.ProviderId, baseline, words, payload.Length, deployment)
        { PersonalBuild = gateway.PersonalBuildBudget is not null, CommittedDispatch = binding, PromptSha256 = DedicatedProviderSender.PromptDigest(intent.Prompt) };

        using var root = PosixPrivateStorage.OpenDirectory(directory);
        PosixPrivateStorage.RequireExclusiveAcl(root);
        var configuration = ReadSenderConfiguration(root, qualification);
        if (configuration is null) return Refuse(scope.Dispatch, "sender-configuration");

        var key = DedicatedProviderSender.Read(root, "permit-authority.pkcs8", 4096);
        byte[] signature;
        try
        {
            using var signer = ECDsa.Create();
            signer.ImportPkcs8PrivateKey(key, out var consumed);
            if (consumed != key.Length || signer.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7" ||
                DedicatedProviderSender.Digest(signer.ExportSubjectPublicKeyInfo()) != qualification.AuthorityKeySha256)
                return Refuse(scope.Dispatch, "permit-authority-key");
            signature = signer.SignData(exactBody, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        finally { CryptographicOperations.ZeroMemory(key); }

        using var frame = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(
            new QualifiedGateway.Envelope(1, "ES256", exactBody, signature), QualifiedGateway.Json));
        var sender = new DedicatedProviderSender(directory, gateway.Clock, FixtureTransport ?? CreateTransport, PinnedPersonalTransport);
        DedicatedSubscriptionHandoff.Receipt? notSent = null;
        var permitDigest = DedicatedProviderSender.Digest(exactBody);
        using var turn = Guarded?.TakeTurn(scope.WorkId);
        if (Guarded is not null && turn is null)
        {
            Report(scope.Dispatch, "launch", "already-running");
            return new(scope.Dispatch, permitDigest, ExecutionStatus.UnknownProviderOutcome, null, null);
        }
        var journalLimit = PersonalBuildTechnicalBounds.ReceiptBytes(gateway.OutputBytes) + DedicatedSubscriptionHandoff.OutcomeBindingBytes;
        ExecutionResult result;
        try
        {
            result = await sender.ExecuteAsync(frame, token, Launch, personalInstallation: PersonalInstallation,
                recordSubscriptionNotSent: binding.PersonalProviderManagedSubscription && gateway.PersonalBuildBudget is not null
                    ? RecordNotSent : null,
                guarded: Guarded, guardProof: proof, recordGuardRefusal: reason => RecordRefusal(reason, "guard"));
        }
        catch when (Guarded is not null)
        {
            RecordUnclaimed();
            if (notSent is null) throw;
            return notSent;
        }
        if (Guarded is not null && result.Status != ExecutionStatus.Succeeded) RecordUnclaimed();
        if (notSent is not null) return notSent;
        var usage = DedicatedSubscriptionHandoff.ValidUsage(result.Usage) ? result.Usage : null;
        var valid = result.Status == ExecutionStatus.Succeeded && usage?.OutputTokens <= gateway.OutputTokens &&
            !string.IsNullOrWhiteSpace(result.FinalResponse) && System.Text.Encoding.UTF8.GetByteCount(result.FinalResponse) <= gateway.OutputBytes;
        var status = result.Status == ExecutionStatus.Succeeded && !valid ? ExecutionStatus.InvalidOutput : result.Status;
        var receipt = new DedicatedSubscriptionHandoff.Receipt(scope.Dispatch, permitDigest, status,
            valid ? result.FinalResponse : null, usage) { OutputLimitExceeded = result.OutputLimitExceeded };
        if (binding.PersonalProviderManagedSubscription && usage is not null)
            ExclusiveProviderDispatch.RecordSubscriptionOutcome(configuration, binding, intent.RequestSha256, receipt, journalLimit);
        return receipt;

        void RecordNotSent()
        {
            var proof = new DedicatedSubscriptionHandoff.Receipt(scope.Dispatch, permitDigest,
                ExecutionStatus.PolicyUnavailable, null, null) { NotSent = true };
            ExclusiveProviderDispatch.RecordSubscriptionOutcome(configuration, binding, intent.RequestSha256, proof, journalLimit);
            notSent = proof;
        }

        void RecordRefusal(string reason, string stage = "launch")
        {
            Report(scope.Dispatch, stage, reason);
            try { FenceUnclaimed(); }
            catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException or
                InvalidOperationException)
            {
                // The dispatch stays uncertain. Host reconciliation retries the same fence.
                Report(scope.Dispatch, stage, "not-sent-fence-unavailable");
            }
        }

        // With the guard, a call can end in many places before the one-use claim: a withdrawal, the deadline, the database, an
        // error. One rule covers them all. Winning the claim here proves that nothing was sent and nothing can follow. When
        // the send already has the claim, this does nothing and the call stays uncertain.
        void RecordUnclaimed()
        {
            if (notSent is not null) return;
            try
            {
                FenceUnclaimed();
                if (notSent is not null) Report(scope.Dispatch, "launch", "ended-before-claim");
            }
            catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException or
                InvalidOperationException)
            {
                // Nothing is known here, so nothing is reported. Host reconciliation tries the same later.
            }
        }

        void FenceUnclaimed()
        {
            if (binding.PersonalProviderManagedSubscription && gateway.PersonalBuildBudget is not null && notSent is null)
                notSent = ExclusiveProviderDispatch.FenceUnclaimedSubscription(configuration, binding, intent.RequestSha256, permitDigest, journalLimit);
        }

        async Task<HttpResponseMessage> Launch(Func<CancellationToken, Task<HttpResponseMessage>> start, CancellationToken ct)
        {
            var pending = await handoff.BeginAsync(binding, scope.Task, check, intent.Deadline, Begin, ct);
            var response = pending is null ? new LocalSendRefusal("database-authority") : await pending;
            if (response is LocalSendRefusal refusal) RecordRefusal(refusal.Reason);
            return response;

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
                        : Task.FromResult<HttpResponseMessage>(new LocalSendRefusal("launch-qualification"));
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

    private static DedicatedSubscriptionHandoff.Receipt? Refuse(Guid dispatch, string reason)
    {
        Report(dispatch, "permit", reason);
        return null;
    }

    private bool Qualified(ScheduledProviderScope scope, DedicatedProviderSender.Permit intent)
    {
        var now = gateway.Clock.GetUtcNow();
        return gateway.ModelQualificationCurrent && (gateway.UsesPersonalSubscription ? PersonalInstallation is not null :
            gateway.Quota is { Snapshot: { OrdinaryUsageAllowed: true,
                RateLimits: { SpendControlReached: false, Primary.UsedPercent: <= 95 } } })
            && intent.ConfigurationSha256 == gateway.Evidence.DedicatedSubscription!.ConfigurationSha256
            && intent.Endpoint == gateway.DedicatedSubscriptionRoute.Endpoint.AbsoluteUri && intent.Model == gateway.Route.Model
            && intent.InputTokens == gateway.InputTokens && intent.OutputTokens == gateway.OutputTokens
            && intent.PriceVersion == gateway.PriceVersion && intent.ReservedUsd == 0
            && !string.IsNullOrWhiteSpace(scope.Task) && !string.IsNullOrWhiteSpace(scope.Revision)
            && intent.Issued <= now && intent.Deadline > now
            // With the guard, a call may last longer than its first proof. The proof must be current now, and the permit
            // must end before the owner's confirmation and the certificate do.
            && intent.Deadline <= (Guarded is null ? gateway.StatusExpiresAt : gateway.ExpiresAt)
            && intent.Deadline - intent.Issued <= gateway.ProviderDuration;
    }

    private HttpMessageHandler CreateTransport(Uri endpoint, string policy) => policy switch
    {
        "tls13" => NativeInferenceRoute.Transport(endpoint, SslProtocols.Tls13),
        "hybrid-required" => HybridCurlTransport.RequireConfigured().Handler(uri => uri == endpoint,
            maximumRequest: gateway.MaximumHybridRequestBytes),
        _ => throw new InvalidOperationException("Unsupported dedicated transport policy.")
    };
}

/// <summary>An in-process refusal before any transport starts. It never reaches the network and,
/// unlike a provider response, carries the local refusal reason.</summary>
internal sealed class LocalSendRefusal(string reason) : HttpResponseMessage(HttpStatusCode.Forbidden)
{
    internal string Reason { get; } = reason;
}
