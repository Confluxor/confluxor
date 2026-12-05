using System.Net;
using System.Text;
using System.Text.Json;
using Orchestrix.Core;
using Orchestrix.Worker.Inference;

internal static class NativeProviderChecks
{
    private static readonly DateTimeOffset Instant = DateTimeOffset.Parse("2026-01-02T03:04:05Z");
    internal static async Task RunAsync()
    {
        await ChatGptRegistrationChecks.RunAsync();
        await Direct();
        await SigningAndIdentity();
        await QualifiedNativeChat();
        Console.WriteLine("PASS V03 native provider protocol and identity fixtures");
    }

    private static async Task Direct()
    {
        foreach (bool subscription in new[] { false, true })
        {
            var route = new NativeInferenceRoute("synthetic", subscription ? NativeInferenceRoute.ChatGpt : NativeInferenceRoute.Responses,
                "fixture-model", subscription ? "registered-oauth" : "api-key", 64, 8, 1);
            await using var registry = new ProviderRegistry();
            route.Register(registry);
            Check(registry.ListEnabled().Count == 0 && registry.ListRegistered().Count == 1);
            string audience = route.Endpoint.AbsoluteUri;
            string scenario = "success";
            int sends = 0;
            var provider = new OpenAiResponsesProvider(route, uri => new Handler(async (message, ct) =>
            {
                sends++;
                Check(uri == route.Endpoint && message.RequestUri == uri && message.Method == HttpMethod.Post &&
                    message.Headers.Authorization?.Parameter == "fixture-only");
                using var payload = JsonDocument.Parse(await message.Content!.ReadAsByteArrayAsync(ct));
                var body = payload.RootElement;
                Check(body.GetProperty("store").GetBoolean() == false && body.GetProperty("stream").GetBoolean() == subscription &&
                    body.GetProperty("input")[0].GetProperty("content").GetString() == "fixture" &&
                    !body.TryGetProperty("tools", out _) && body.TryGetProperty("max_output_tokens", out _) != subscription);
                if (scenario is "context_length_exceeded" or "model_not_found" or "insufficient_quota")
                    return new(HttpStatusCode.BadRequest) { Content = new StringContent(
                        JsonSerializer.Serialize(new { error = new { code = scenario } }), Encoding.UTF8, "application/json") };
                if (scenario == "disconnect") throw new IOException("synthetic disconnect");
                if (scenario == "rate") return new(HttpStatusCode.TooManyRequests);
                if (scenario == "redirect") return new(HttpStatusCode.TemporaryRedirect);
                if (scenario == "timeout") await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                var model = scenario == "foreign-model" ? "different" : route.Model;
                var status = scenario == "partial" ? "incomplete" : "completed";
                var detail = scenario == "tool" ? "function_call" : "message";
                var response = new { @object = "response", model, status, output = new[] {
                    new { type = detail, status = "completed", role = "assistant", content = new[] { new { type = "output_text", text = "fixture reply" } } } },
                    usage = new { input_tokens = 5, output_tokens = 3, total_tokens = scenario == "counter" ? 4 : 8,
                        input_tokens_details = new { cached_tokens = 1 }, output_tokens_details = new { reasoning_tokens = 2 } } };
                var raw = subscription ? "data: " + JsonSerializer.Serialize(new { type = scenario == "missing-final" ?
                    "response.in_progress" : "response.completed", response }) + "\n\n" : JsonSerializer.Serialize(response);
                return new(HttpStatusCode.OK) { Content = new StringContent(raw, Encoding.UTF8, subscription ? "text/event-stream" : "application/json") };
            }), name =>
            {
                Check(name == route.CredentialVariable);
                return JsonSerializer.Serialize(new { provider = route.Id, endpoint = audience, model = route.Model,
                    authentication = route.Authentication, token = "fixture-only", expiresAt = Instant.AddMinutes(2),
                    issuedClientId = subscription ? "fixture-client" : null,
                    grantedScopes = subscription ? new[] { "resource.invoke", "chatgpt.tokens.use.direct" } : null });
            }, new FixtureClock(Instant));
            var request = ExecutionRequest.ForPureInference("fixture", route.Model);
            Check(await provider.ExecuteAsync(request) is { Status: ExecutionStatus.Succeeded, Usage.ReasoningOutputTokens: 2,
                Usage.CachedInputTokens: 1, ChargeReceipt: null, AdditionalUsageCreditsConsumed: null });
            foreach (var (name, expected) in new[] { ("foreign-model", ExecutionStatus.InvalidOutput), ("counter", ExecutionStatus.InvalidOutput),
                ("partial", ExecutionStatus.PartialOutput), ("tool", ExecutionStatus.InvalidOutput), ("rate", ExecutionStatus.RateLimited),
                ("redirect", ExecutionStatus.AgentFailed), ("timeout", ExecutionStatus.TimedOut),
                ("context_length_exceeded", ExecutionStatus.ContextOverflow), ("model_not_found", ExecutionStatus.UnsupportedModel),
                ("insufficient_quota", ExecutionStatus.FundingUnavailable), ("disconnect", ExecutionStatus.UnknownProviderOutcome) })
            {
                scenario = name;
                int before = sends;
                Check((await provider.ExecuteAsync(request with { Timeout = TimeSpan.FromMilliseconds(20) })).Status == expected && sends == before + 1);
            }
            if (subscription)
            {
                scenario = "missing-final";
                Check((await provider.ExecuteAsync(request)).Status == ExecutionStatus.InvalidOutput);
            }
            var count = sends;
            audience = "https://example.invalid";
            Check((await provider.ExecuteAsync(request)).Status == ExecutionStatus.AuthenticationUnavailable);
            Check((await provider.ExecuteAsync(request with { Prompt = new string('é', 33) })).Status == ExecutionStatus.PolicyUnavailable);
            Check((await provider.ExecuteAsync(request, new CancellationToken(true))).Status == ExecutionStatus.Cancelled && sends == count);
        }
    }

    private static async Task SigningAndIdentity()
    {
        var route = new NativeInferenceRoute("test", NativeInferenceRoute.Converse, "fixture.test:0", "scoped-aws", 64, 8, 1, "us-east-1");
        var creds = new BedrockSignedTransport.Credential("EXAMPLEACCESS", "fixtureSecret", "fixtureSession", Instant.AddMinutes(4));
        var blob = JsonSerializer.Serialize(new { provider = route.Id, endpoint = route.Endpoint.AbsoluteUri, identity = creds }, QualifiedGateway.Json);
        foreach (bool imds in new[] { false, true })
        {
            var actual = imds ? route with { Authentication = "ec2-imdsv2", InstanceRole = "fixture-role" } : route;
            int network = 0;
            int credentials = 0;
            using var client = new HttpClient(new BedrockSignedTransport(actual, new FixtureClock(Instant), k =>
            {
                Check(!imds && k == route.CredentialVariable);
                credentials++;
                return blob;
            }, uri => new Handler((message, _) =>
            {
                network++;
                if (uri == route.Endpoint)
                {
                    // Independently calculated by botocore 1.40.66 SigV4Auth, including the escaped colon and session header.
                    Check(message.Headers.GetValues("Authorization").Single().EndsWith(
                        "Signature=32a85ff46bd040d1da40f38ae8f99550370a8c1bc8a7f0b5e4f49f33ace11577", StringComparison.Ordinal));
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
                }
                Check(imds && uri.Host == "169.254.169.254");
                if (network == 1)
                {
                    Check(message.Method == HttpMethod.Put && uri.AbsolutePath == "/latest/api/token" &&
                        message.Headers.GetValues("X-aws-ec2-metadata-token-ttl-seconds").Single() == "60");
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("fixture-nonce") });
                }
                Check(network == 2 && uri.AbsolutePath == "/latest/meta-data/iam/security-credentials/fixture-role" &&
                    message.Headers.GetValues("X-aws-ec2-metadata-token").Single() == "fixture-nonce");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StringContent(JsonSerializer.Serialize(new { Code = "Success", Type = "AWS-HMAC",
                        creds.AccessKeyId, creds.SecretAccessKey, Token = creds.SessionToken, creds.Expiration })) });
            })));
            using var result = await client.PostAsync(route.Endpoint, new StringContent("{}"));
            Check(result.IsSuccessStatusCode && network == (imds ? 3 : 1) && credentials == (imds ? 0 : 1));
        }
        using var handler = NativeInferenceRoute.Transport(route.Endpoint);
        Check(!handler.AllowAutoRedirect && !handler.UseProxy && !handler.UseCookies && handler.Credentials == null &&
            handler.ConnectCallback != null && handler.ActivityHeadersPropagator == null);
    }

    private static async Task QualifiedNativeChat()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory, "diagnostics", "v03", Guid.NewGuid().ToString("N")));
        try
        {
            const string endpoint = "https://fixture.invalid/v1/chat/completions";
            var fixture = QualifiedGatewayFixture.Write(dir.FullName, Instant, "local", change: d =>
            {
                d["version"] = 3;
                d["contract"] = "isolated-chat-completions-v1";
                d["endpoint"] = endpoint;
            });
            var gateway = QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey, new FixtureClock(Instant));
            await using var registry = new ProviderRegistry();
            gateway.Register(registry);
            int calls = 0;
            string scenario = "success";
            var adapter = new GatewayInferenceProvider(gateway, registry.ListEnabled().Single().Capabilities, () => new Handler(async (message, token) =>
            {
                calls++;
                Check(message.RequestUri!.AbsoluteUri == endpoint);
                using var envelope = JsonDocument.Parse(await message.Content!.ReadAsByteArrayAsync(token));
                var body = envelope.RootElement;
                Check(body.GetProperty("messages")[0].GetProperty("content").GetString() == "approved evidence" &&
                    body.GetProperty("max_tokens").GetInt32() == gateway.OutputTokens && !body.GetProperty("stream").GetBoolean() &&
                    !body.TryGetProperty("tools", out _) && !body.TryGetProperty("scope", out _));
                return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
                {
                    @object = "chat.completion", model = scenario == "foreign" ? "other" : gateway.Route.Model,
                    choices = new[] { new { finish_reason = "stop", message = new { role = "assistant",
                        content = "synthetic", tool_calls = scenario == "tools" ? new[] { "unexpected" } : null } } },
                    usage = new { prompt_tokens = 2, completion_tokens = scenario == "oversized" ? 9000 : 1 }
                }), Encoding.UTF8, "application/json") };
            }), () => fixture.Credential.Replace("/v1/dispatch", "/v1/chat/completions", StringComparison.Ordinal));
            var request = ExecutionRequest.ForPureInference("approved evidence", gateway.Route.Model, TimeSpan.FromSeconds(2))
                with { AuthorityExpiresAt = Instant.AddMinutes(1) };
            Check((await adapter.ExecuteAsync(request)).Status == ExecutionStatus.PolicyUnavailable && calls == 0);
            typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request,
                new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "task", "rev"));
            Check(await adapter.ExecuteAsync(request) is { Status: ExecutionStatus.Succeeded, Usage.TotalTokens: 3,
                ChargeReceipt: null, LocalComputeSlotsUsed: 1 });
            foreach (string name in new[] { "foreign", "tools", "oversized" })
            {
                scenario = name;
                Check((await adapter.ExecuteAsync(request)).Status == ExecutionStatus.InvalidOutput);
            }
            Check(calls == 4);
        }
        finally { dir.Delete(true); }
    }

    private static void Check(bool condition, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!condition) throw new InvalidOperationException($"Native inference fixture failed at line {line}.");
    }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }
}
