using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.Core;
using Confluxor.Worker.Inference;

internal static class QualifiedGatewayFixture
{
    internal static (string Evidence, string PublicKey, string Credential) Write(string directory, DateTimeOffset now,
        string funding = "metered", string provider = "fixture-gateway", string model = "fixture-model-v1",
        Action<JsonObject>? change = null, ECDsa? signer = null)
    {
        Directory.CreateDirectory(directory);
        const string endpoint = "https://fixture.invalid/v1/dispatch";
        string pin = new('A', 64);
        var local = funding == "local";
        var payload = new JsonObject
        {
            ["version"] = 1, ["contract"] = "orchestrix-inference-v1", ["provider"] = provider, ["model"] = model,
            ["funding"] = funding, ["endpoint"] = endpoint, ["certificateSha256"] = pin, ["recipient"] = "fixture/model",
            ["location"] = local ? "inside" : "outside", ["enforcement"] = local ? "contained-offline-v1" : "bounded-charge-v1",
            ["assessmentSha256"] = new string('B', 64), ["localMemoryMiB"] = local ? 2048 : null, ["maximumConcurrent"] = 1,
            ["healthy"] = true, ["modelReady"] = true, ["priceVersion"] = "fixture-price-v1", ["currency"] = "USD", ["maximumUsd"] = local ? 0m : 1m,
            ["prepaidBalanceUsd"] = funding == "prepaid" ? 10m : null,
            ["inputBytes"] = 16384, ["inputTokens"] = 8192, ["outputBytes"] = 8192, ["outputTokens"] = 4096,
            ["verifiedAt"] = now, ["statusExpiresAt"] = now.AddMinutes(5), ["expiresAt"] = now.AddHours(1), ["observations"] = new JsonArray(
                Observation("range-boundary"), Observation("source-review"))
        };
        if (funding == "subscription")
        {
            payload["version"] = 2;
            payload["contract"] = "orchestrix-entitlement-v2";
            payload["enforcement"] = "entitlement-only-v2";
            payload["maximumUsd"] = 0;
            payload["statusExpiresAt"] = now.AddMinutes(1);
            payload["entitlement"] = new JsonObject { ["id"] = "fixture-window", ["durationMinutes"] = 60,
                ["resetsAt"] = now.AddMinutes(50), ["usedPercent"] = 20, ["ordinaryUsageAllowed"] = true,
                ["spendControlReached"] = false };
        }
        change?.Invoke(payload);
        var bytes = Encoding.UTF8.GetBytes(payload.ToJsonString());
        using var temporarySigner = signer is null ? ECDsa.Create(ECCurve.NamedCurves.nistP256) : null;
        var key = signer ?? temporarySigner!;
        var signature = key.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        string evidence = Path.Combine(directory, "qualification.json"), anchor = Path.Combine(directory, "anchor.der");
        File.WriteAllBytes(anchor, key.ExportSubjectPublicKeyInfo());
        File.WriteAllBytes(evidence, JsonSerializer.SerializeToUtf8Bytes(new { version = 1, algorithm = "ES256", payload = bytes, signature }));
        return (evidence, anchor, JsonSerializer.Serialize(new { endpoint, certificateSha256 = pin, provider, token = "fixture" }));

        JsonObject Observation(string fixture) => new()
        {
            ["fixture"] = fixture, ["reviewVersion"] = "fixture-review-v1", ["reviewedAt"] = now.AddSeconds(-2),
            ["latencyMs"] = 12, ["totalTokens"] = 22, ["passed"] = true
        };
    }
}

internal static class QualifiedGatewayChecks
{
    internal static async Task RunAsync()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory, "diagnostics", "v02", "gateway-" + Guid.NewGuid().ToString("N")));
        try
        {
            var now = DateTimeOffset.UtcNow;
            var clock = new FixtureClock(now);
            var fixture = QualifiedGatewayFixture.Write(dir.FullName, now);
            var other = QualifiedGatewayFixture.Write(Path.Combine(dir.FullName, "other"), now);
            ExpectInvalid(() => QualifiedGateway.Load(fixture.Evidence, other.PublicKey, clock));
            var expiredClock = new FixtureClock(now.AddHours(2));
            ExpectInvalid(() => QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey, expiredClock));
            ExpectInvalid(() => QualifiedGateway.Load(fixture.Evidence, other.PublicKey, expiredClock,
                null, retainExpiredMetadata: true));
            var archived = QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey, expiredClock, null,
                retainExpiredMetadata: true);
            await using (var dormant = new ProviderRegistry())
            {
                archived.Register(dormant);
                if (dormant.ListRegistered() is not [{ Enabled: false, OutcomeAuthority: null }] ||
                    archived.Current || archived.ModelQualificationCurrent)
                    throw new Exception("Expired provider evidence cannot authorize an invocation or a sender lookup.");
                try
                {
                    await dormant.AcquireAsync(archived.Route.ProviderId);
                    throw new Exception("Historical provider evidence unexpectedly created an inference adapter.");
                }
                catch (InvalidOperationException) { }
            }
            foreach (var mutate in new Action<JsonObject>[] {
                e => e["expiresAt"] = now.AddSeconds(-1), e => e["endpoint"] = "http://fixture.invalid/v1/dispatch",
                e => e["endpoint"] = "https://fixture.invalid/v1/dispatch?redirect=1",
                e => e["extra"] = "ignored", e => e["enforcement"] = "self-reported",
                e => e["observations"]![0]!["passed"] = false, e => e["funding"] = "unknown" })
            {
                var bad = QualifiedGatewayFixture.Write(Path.Combine(dir.FullName, "bad"), now, change: mutate);
                ExpectInvalid(() => QualifiedGateway.Load(bad.Evidence, bad.PublicKey, clock));
            }
            using var key = ECDsa.Create();
            using var cert = new CertificateRequest("CN=untrusted.fixture", key, HashAlgorithmName.SHA256)
                .Create(new X500DistinguishedName("CN=fixture-issuer"), X509SignatureGenerator.CreateForECDsa(key),
                    now.AddMinutes(-1), now.AddMinutes(10), new byte[] { 1 });
            string pin = cert.GetCertHashString(HashAlgorithmName.SHA256);
            if (!GatewayInferenceProvider.ValidPeer(cert, SslPolicyErrors.None, pin)
                || GatewayInferenceProvider.ValidPeer(cert, SslPolicyErrors.RemoteCertificateChainErrors, pin)
                || GatewayInferenceProvider.ValidPeer(cert, SslPolicyErrors.RemoteCertificateNameMismatch, pin)
                || GatewayInferenceProvider.ValidPeer(cert, SslPolicyErrors.None, new string('0', 64)))
                throw new Exception("Gateway TLS peer check did not require both chain and exact leaf.");

            foreach (string mode in new[] { "metered", "prepaid", "local", "subscription" })
                await Verify(mode, now, clock, dir.FullName);
        }
        finally { Directory.Delete(dir.FullName, true); }
    }

    private static void ExpectInvalid(Action call)
    {
        try { call(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Unqualified gateway accepted.");
    }

    private static async Task Verify(string mode, DateTimeOffset now, FixtureClock clock, string directory)
    {
        var f = QualifiedGatewayFixture.Write(Path.Combine(directory, mode), now, mode);
        bool paid = mode is "metered" or "prepaid";
        var gateway = QualifiedGateway.Load(f.Evidence, f.PublicKey, clock);
        await using var registry = new ProviderRegistry();
        gateway.Register(registry);
        var registration = registry.ListEnabled().Single();
        if (registration.Capabilities.Funding != gateway.Funding ||
            (registration.MonetaryEvidence != null) != paid || gateway.Comparison.FixtureIds.Length != 2
            || (gateway.PrepaidBalance != null) != (mode == "prepaid")) throw new Exception("Incorrect qualified route registration.");
        var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "work", "rev");
        var request = ExecutionRequest.ForPureInference("Bounded input", gateway.Route.Model, TimeSpan.FromSeconds(3));
        var outcomes = new Queue<string>(["ok", "wrong-model", "wrong-hash", "wrong-dispatch", "wrong-price", "wrong-funding", "wrong-currency",
            "redirect", "oversize", "extra-field", "lost", "overrun", "cancelled"]);
        string? current = null;
        string secret = f.Credential;
        int calls = 0;
        using var cancellation = new CancellationTokenSource();
        var provider = new GatewayInferenceProvider(gateway, registration.Capabilities,
            () => new SyntheticHandler(async (message, ct) =>
            {
                calls++;
                current = outcomes.Dequeue();
                if (message.Method != HttpMethod.Post || message.RequestUri?.AbsoluteUri != "https://fixture.invalid/v1/dispatch"
                    || message.Headers.Authorization?.Parameter != "fixture" || message.Version != HttpVersion.Version11)
                    throw new Exception("Gateway request transport not scoped.");
                var bytes = await message.Content!.ReadAsByteArrayAsync(ct);
                using var doc = JsonDocument.Parse(bytes);
                var input = doc.RootElement;
                if (input.GetProperty("scope").GetProperty("workId").GetGuid() != scope.WorkId ||
                    input.GetProperty("maximumUsd").GetDecimal() != (paid ? 0.5m : 0m) ||
                    input.TryGetProperty("tools", out _) || input.GetProperty("maximumOutputTokens").GetInt32() != gateway.OutputTokens)
                    throw new Exception("Gateway sent incorrect authority.");
                if (current == "lost") throw new HttpRequestException("Synthetic lost acknowledgment");
                if (current == "cancelled")
                {
                    cancellation.Cancel();
                    ct.ThrowIfCancellationRequested();
                    throw new Exception("Transport cancellation was not propagated.");
                }
                if (current == "oversize")
                    return new(HttpStatusCode.OK) { Content = new StringContent(new string('x', 65536), Encoding.UTF8, "application/json") };
                if (current == "redirect") return new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
                var receipt = new JsonObject { ["version"] = gateway.Evidence.Version, ["dispatch"] = current == "wrong-dispatch" ? Guid.NewGuid() : scope.Dispatch,
                    ["requestSha256"] = current == "wrong-hash" ? "wrong" : Convert.ToHexString(SHA256.HashData(bytes)),
                    ["model"] = current == "wrong-model" ? "other" : gateway.Route.Model, ["funding"] = current == "wrong-funding" ? "other" : mode,
                    ["priceVersion"] = current == "wrong-price" ? "other" : gateway.PriceVersion, ["currency"] = current == "wrong-currency" ? "EUR" : "USD",
                    ["actualUsd"] = current == "overrun" ? 2m : paid ? 0.25m : 0m, ["text"] = "result",
                    ["inputTokens"] = 5, ["cachedInputTokens"] = 1, ["cacheWriteInputTokens"] = null,
                    ["outputTokens"] = 7, ["reasoningOutputTokens"] = 2 };
                if (mode == "subscription") receipt["additionalUsageCredits"] = 0;
                if (current == "extra-field") receipt["tool"] = "unauthorised";
                return new(HttpStatusCode.OK) { Content = new StringContent(receipt.ToJsonString(), Encoding.UTF8, "application/json") };
            }), () => secret);
        using (var transport = provider.CreateTransport())
            if (transport.UseProxy || transport.AllowAutoRedirect || transport.UseCookies || transport.Credentials != null
                || transport.ActivityHeadersPropagator != null || transport.ConnectCallback == null
                || transport.SslOptions.RemoteCertificateValidationCallback == null)
                throw new Exception("Production gateway transport permitted an additional destination or ambient credential.");
        var grant = new MonetaryRouteAuthorisation(scope.Workspace, scope.Member, scope.WorkId, scope.Task, scope.Revision,
            gateway.Route, gateway.Funding, gateway.PriceVersion, new(0.5m, "USD"), now, now.AddMinutes(1));
        var limit = new MonetaryInvocationLimit(scope.Dispatch, grant, gateway.EvidenceDigest);
        Task<ExecutionResult> Execute() => !paid ? provider.ExecuteAsync(request, cancellation.Token)
            : provider.ExecuteWithMonetaryLimitAsync(request, new(ExecutionMode.PureInference), null, limit, cancellation.Token);
        if ((await Execute()).Status != ExecutionStatus.PolicyUnavailable || calls != 0) throw new Exception("Missing scheduler scope passed.");
        // Adapter contract fixture only. The end-to-end scheduler owns this internal init accessor.
        typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request, scope);
        request = request with { AuthorityExpiresAt = now.AddSeconds(2) };
        if ((await Execute()).Status != ExecutionStatus.PolicyUnavailable || calls != 0) throw new Exception("Grant cannot cover dispatch.");
        request = request with { AuthorityExpiresAt = now.AddMinutes(1) };
        secret = secret.Replace("fixture.invalid", "different.invalid", StringComparison.Ordinal);
        if ((await Execute()).Status != ExecutionStatus.AuthenticationUnavailable || calls != 0) throw new Exception("Credential target mismatch.");
        secret = f.Credential;
        if (paid)
        {
            if ((await provider.ExecuteAsync(request)).Status != ExecutionStatus.PolicyUnavailable) throw new Exception("Unbounded paid effect.");
            var stale = limit with { Authorisation = grant with { Revision = "other" } };
            if ((await provider.ExecuteWithMonetaryLimitAsync(request, new(ExecutionMode.PureInference), null, stale, default)).Status
                != ExecutionStatus.PolicyUnavailable || calls != 0) throw new Exception("Mismatched monetary scope.");
        }
        while (outcomes.Count > 0)
        {
            int before = calls;
            var result = await Execute();
            if (calls != before + 1) throw new Exception("Automatic retry or missing request.");
            if (current == "ok")
            {
                if (result.Status != ExecutionStatus.Succeeded || result.Usage?.OutputTokens != 7
                    || paid && result.ChargeReceipt?.Actual.Amount != 0.25m)
                    throw new Exception("Invalid scoped receipt.");
            }
            else if (current == "cancelled" && result.Status != ExecutionStatus.Cancelled)
                throw new Exception("Cancellation did not preserve uncertain outcome.");
            else if (result.Status == ExecutionStatus.Succeeded || result.FinalResponse != null ||
                (current != "overrun" && result.ChargeReceipt != null) ||
                (current == "overrun" && paid && result.ChargeReceipt?.Actual.Amount != 2m))
                throw new Exception("Invalid gateway receipt trusted or overrun evidence lost.");
        }
    }

    private sealed class SyntheticHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct);
    }
}
