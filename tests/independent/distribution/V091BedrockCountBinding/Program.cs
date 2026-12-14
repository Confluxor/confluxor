using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Workflows;
using Confluxor.Worker.Inference;

if (OperatingSystem.IsWindows()) return 77;
var baseDirectory = OperatingSystem.IsMacOS() ? "/private/tmp" : Path.GetFullPath(Path.GetTempPath());
var directory = Directory.CreateDirectory(Path.Combine(baseDirectory, $"confluxor-bedrock-count-{Guid.NewGuid():N}"),
    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
try
{
    var now = DateTimeOffset.UtcNow;
    var deadline = now.AddSeconds(20);
    var route = new NativeInferenceRoute("fixture-gateway", NativeInferenceRoute.Converse, "fixture-model-v1",
        "scoped-aws", 16_384, 1_024, 30, "us-east-1") { RequireInputTokenCount = true };
    using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var fixture = QualifiedGatewayFixture.Write(directory.FullName, now, change: data =>
    {
        data["version"] = 4;
        data["contract"] = "bounded-native-inference-v1";
        data["maximumUsd"] = 0.025m;
        data["inputTokens"] = 4_096;
        data["outputTokens"] = 1_024;
        data["native"] = JsonSerializer.SerializeToNode(route, QualifiedGateway.Json);
        data["instrumentPublicKey"] = Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo());
    });
    var gateway = QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey, new FixtureClock(now));
    await using var registry = new ProviderRegistry();
    gateway.Register(registry);
    var normal = new BedrockSignedTransport.Credential("COUNTACCESS", "count-secret", "count-session", deadline);
    var converse = new BedrockSignedTransport.Credential("CONVERSEACCESS", "converse-secret", "converse-session", deadline);
    var cases = new[]
    {
        new Scenario("bounded count uses separate credentials", 4096, "valid", "separate", true),
        new Scenario("count above route limit denies Converse", 4097, "valid", "separate", false),
        new Scenario("malformed count reply denies Converse", 12, "extra", "separate", false),
        new Scenario("shared CountTokens and Converse credential is denied", 12, "valid", "shared", false),
        new Scenario("malformed scoped CountTokens credential is denied", 12, "valid", "malformed", false),
        new Scenario("provider usage must match CountTokens", 12, "valid", "separate", false, 11)
    };

    foreach (var scenario in cases)
    {
        var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "fixture-task", "fixture-revision");
        var request = ExecutionRequest.ForPureInference("Synthetic CountTokens binding prompt.", route.Model, deadline - now)
            with { AuthorityExpiresAt = deadline };
        typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request, scope);
        var authorization = new MonetaryRouteAuthorisation(scope.Workspace, scope.Member, scope.WorkId, scope.Task,
            scope.Revision, gateway.Route, gateway.Funding, gateway.PriceVersion, new(0.025m, "USD"), now, deadline);
        var limit = new MonetaryInvocationLimit(scope.Dispatch, authorization, gateway.EvidenceDigest);
        var binding = new ProviderDispatchBinding(scope.Workspace, scope.Member, scope.WorkId, scope.Dispatch, 1,
            route.Id, route.Model, gateway.Funding, gateway.EvidenceDigest, gateway.EvidenceDigest,
            scope.Revision, new string('A', 64));
        typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.DurableProviderDispatch))!.SetValue(request, binding);
        var journal = new NativeOutcomeJournal(gateway, new FileEngineeringCandidateStore(directory.FullName, scope.Workspace));
        int mandates = 0, counts = 0, inferences = 0, lookups = 0;
        string? fingerprint = null;
        string? countedMessagesJson = null;
        var provider = new GatewayInferenceProvider(gateway, registry.ListEnabled().Single().Capabilities,
            () => new FixtureHandler(async (message, token) =>
            {
                if (message.Method == HttpMethod.Post && message.RequestUri == gateway.Endpoint)
                {
                    mandates++;
                    var bytes = await message.Content!.ReadAsByteArrayAsync(token);
                    using var intent = JsonDocument.Parse(bytes);
                    var root = intent.RootElement;
                    Check(root.GetProperty("maximum").GetDecimal() == 0.025m &&
                        root.GetProperty("maximumInputTokens").GetInt32() == 4096 &&
                        root.GetProperty("maximumOutputTokens").GetInt32() == 1024 &&
                        root.GetProperty("maximumRequests").GetInt32() == 1 &&
                        root.GetProperty("countTokensEndpoint").GetString() == route.CountTokensEndpoint.AbsoluteUri,
                        "Issuer intent omitted the strict token or count endpoint binding");
                    fingerprint = Convert.ToHexString(SHA256.HashData(bytes));
                    string countRaw = scenario.CredentialMode switch
                    {
                        "separate" => Mounted(normal, route.CountTokensEndpoint),
                        "shared" => Mounted(converse, route.CountTokensEndpoint),
                        _ => "{ malformed"
                    };
                    return Sign(new NativeInstrumentExecution.Mandate(1, "upstream-bounded-single-use", fingerprint,
                        new string('A', 64), now, deadline, Mounted(converse, route.Endpoint))
                    { CountCredential = countRaw });
                }
                Check(message.Method == HttpMethod.Get && message.Content is null &&
                    message.RequestUri == NativeInstrumentExecution.FinalChargeUri(gateway.Endpoint, scope.Dispatch),
                    "Final charge lookup escaped the exact dispatch");
                lookups++;
                return Sign(new NativeInstrumentExecution.FinalCharge(1, "final-native-charge", fingerprint!,
                    new string('A', 64), "metered", gateway.PriceVersion, "USD",
                    inferences == 1 ? 0.02m : 0m, true));
            }), () => fixture.Credential, endpoint => new FixtureHandler(async (message, token) =>
            {
                Check(message.Method == HttpMethod.Post && message.RequestUri == endpoint,
                    "Bedrock request escaped its exact destination");
                if (endpoint == route.CountTokensEndpoint)
                {
                    counts++;
                    Check(HasSigningIdentity(message, normal) && !HasSigningIdentity(message, converse),
                        "CountTokens was not signed only by the separate count credential");
                    var body = await message.Content!.ReadAsByteArrayAsync(token);
                    using var countDocument = JsonDocument.Parse(body);
                    var countRoot = countDocument.RootElement;
                    Check(countRoot.EnumerateObject().Count() == 1 &&
                        countRoot.TryGetProperty("input", out var input) && input.EnumerateObject().Count() == 1 &&
                        input.TryGetProperty("converse", out var converseInput) && converseInput.EnumerateObject().Count() == 1 &&
                        converseInput.TryGetProperty("messages", out var countedMessages),
                        "CountTokens request had a non-text or extra input field");
                    countedMessagesJson = countRoot.GetProperty("input").GetProperty("converse").GetProperty("messages").GetRawText();
                    var response = scenario.CountReply == "extra"
                        ? new JsonObject { ["inputTokens"] = scenario.InputTokens, ["outputTokens"] = 1 }
                        : new JsonObject { ["inputTokens"] = scenario.InputTokens };
                    return JsonResponse(response);
                }

                Check(endpoint == route.Endpoint, "Unexpected native endpoint");
                inferences++;
                Check(HasSigningIdentity(message, converse) && !HasSigningIdentity(message, normal),
                    "Converse was not signed only by the separate inference credential");
                var inferenceBytes = await message.Content!.ReadAsByteArrayAsync(token);
                using var inference = JsonDocument.Parse(inferenceBytes);
                var inferenceRoot = inference.RootElement;
                Check(inferenceRoot.EnumerateObject().Count() == 2 &&
                    inferenceRoot.GetProperty("inferenceConfig").GetProperty("maxTokens").GetInt32() == 1024 &&
                    inferenceRoot.GetProperty("messages").GetArrayLength() == 1 &&
                    inferenceRoot.GetProperty("messages").GetRawText() == countedMessagesJson &&
                    inferenceRoot.GetProperty("messages")[0].GetProperty("content")[0].GetProperty("text").GetString() == request.Prompt,
                    "Converse request differed from the bounded text-only prompt");
                return JsonResponse(new
                {
                    output = new { message = new { role = "assistant", content = new[] { new { text = "qualified result" } } } },
                    stopReason = "end_turn", usage = new { inputTokens = scenario.ReportedInputTokens > 0 ? scenario.ReportedInputTokens : scenario.InputTokens,
                        outputTokens = 3, totalTokens = (scenario.ReportedInputTokens > 0 ? scenario.ReportedInputTokens : scenario.InputTokens) + 3 }
                });
            })) { OutcomeJournal = journal };

        var result = await provider.ExecuteWithMonetaryLimitAsync(request, new(ExecutionMode.PureInference), null, limit, default);
        int expectedCount = scenario.CredentialMode == "separate" ? 1 : 0;
        bool expectedInference = scenario.Permitted || scenario.ReportedInputTokens > 0;
        bool expectedSuccess = scenario.Permitted && scenario.ReportedInputTokens == 0;
        Check(mandates == 1 && counts == expectedCount && inferences == (expectedInference ? 1 : 0) && lookups == 1 &&
            result.ChargeReceipt is { Funding: ExecutionFunding.MeteredMonetary, PriceVersion: "fixture-price-v1" } receipt &&
            receipt.Actual == new MonetaryAmount(inferences == 1 ? 0.02m : 0m, "USD") &&
            (expectedSuccess
                ? result is { Status: ExecutionStatus.Succeeded, FinalResponse: "qualified result" } &&
                    result.Usage?.InputTokens == scenario.InputTokens
                : result.FinalResponse is null && result.Status != ExecutionStatus.Succeeded),
            $"{scenario.Name}: mandates={mandates}, counts={counts}, Converse={inferences}, lookup={lookups}, status={result.Status}");
        var retained = await journal.LookupAsync(binding, default);
        Check(expectedInference
            ? retained is not null && retained.Outcome == (expectedSuccess ? ProviderTerminalOutcome.Succeeded : ProviderTerminalOutcome.Failed) &&
                retained.Observations.Any(x => x.Resource.Kind == ResourceKind.MonetarySpend && x.Amount == 0.02m)
            : retained is null, "Durable recovery changed the counted outcome or debit attribution");
        Console.WriteLine("PASS " + scenario.Name);
    }
    Console.WriteLine("V09.1 Bedrock CountTokens binding: 6 passed, 0 failed, 0 skipped.");

    string Mounted(BedrockSignedTransport.Credential credential, Uri endpoint) =>
        JsonSerializer.Serialize(new { provider = route.Id, endpoint = endpoint.AbsoluteUri, identity = credential }, QualifiedGateway.Json);

    bool HasSigningIdentity(HttpRequestMessage message, BedrockSignedTransport.Credential credential)
    {
        var expected = $"AWS4-HMAC-SHA256 Credential={credential.AccessKeyId}/";
        return message.Headers.TryGetValues("Authorization", out var authorization) &&
            authorization.Single().StartsWith(expected, StringComparison.Ordinal) &&
            message.Headers.TryGetValues("x-amz-security-token", out var token) && token.Single() == credential.SessionToken;
    }

    HttpResponseMessage Sign<T>(T value)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json);
        return JsonResponse(new QualifiedGateway.Envelope(1, "ES256", bytes,
            signer.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
    }
}
finally { directory.Delete(recursive: true); }
return 0;

static HttpResponseMessage JsonResponse<T>(T value) => new(HttpStatusCode.OK)
{
    Content = new StringContent(JsonSerializer.Serialize(value, QualifiedGateway.Json), Encoding.UTF8, "application/json")
};

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed record Scenario(string Name, int InputTokens, string CountReply, string CredentialMode, bool Permitted, int ReportedInputTokens = 0);

sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

sealed class FixtureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token) => send(message, token);
}
