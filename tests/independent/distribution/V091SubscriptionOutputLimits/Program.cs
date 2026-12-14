using System.Net;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Inference;

var subscription = new NativeInferenceRoute("fixture-subscription", NativeInferenceRoute.ChatGpt,
    "fixture-model", "registered-oauth", 4096, 1024, 30);
var commercial = subscription with { Id = "fixture-metered", Protocol = NativeInferenceRoute.Responses,
    Authentication = "api-key" };
var bedrock = commercial with { Protocol = NativeInferenceRoute.Converse,
    Region = "us-east-1", Authentication = "scoped-aws" };

Check(subscription.Descriptor is { GeneratedOutputTokenLimit: CapabilitySupport.Unsupported,
    AcceptedOutputTokenLimit: CapabilitySupport.Supported, PreventsAdditionalUsageCredits: CapabilitySupport.Unknown } &&
    commercial.Descriptor.GeneratedOutputTokenLimit == CapabilitySupport.Supported &&
    bedrock.Descriptor.GeneratedOutputTokenLimit == CapabilitySupport.Supported,
    "preview reports local acceptance while native metered protocols support a generation limit");

var atLimit = await Invoke(subscription, 1024);
Check(atLimit is { Status: ExecutionStatus.Succeeded, FinalResponse: "fixture text", Usage.OutputTokens: 1024 },
    "preview accepts the exact local output-token limit without sending an unsupported cap");

var beyondLimit = await Invoke(subscription, 1025);
Check(beyondLimit is { Status: ExecutionStatus.InvalidOutput, FinalResponse: null, Usage.OutputTokens: 1025,
    ChargeReceipt: null, AdditionalUsageCreditsConsumed: null },
    "preview withholds over-limit text and preserves reported use without asserting zero paid credits");

var commercialResult = await Invoke(commercial, 1025);
using var converseWire = new Fixture(async (request, token) =>
{
    using var payload = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(token));
    Check(payload.RootElement.GetProperty("inferenceConfig").GetProperty("maxTokens").GetInt32() == 1024);
    return JsonResponse(new
    {
        stopReason = "end_turn",
        output = new { message = new { role = "assistant", content = new[] { new { text = "fixture text" } } } },
        usage = new { inputTokens = 8, outputTokens = 1025, totalTokens = 1033 }
    }, false);
});
using var converse = new BedrockConverseProvider("us-east-1", bedrock.Model, 4096, 1024,
    TimeSpan.FromSeconds(30), converseWire);
var converseResult = await converse.ExecuteAsync(ExecutionRequest.ForPureInference("fixture", bedrock.Model));
Check(commercialResult is { Status: ExecutionStatus.InvalidOutput, FinalResponse: null } &&
    converseResult is { Status: ExecutionStatus.InvalidOutput, FinalResponse: null } && converseWire.Sends == 1,
    "metered Responses and Bedrock send their generation caps and refuse an over-limit result");

Console.WriteLine("PASS V09.1 subscription output limits (4 checks)");
return;

static async Task<ExecutionResult> Invoke(NativeInferenceRoute route, int outputTokens)
{
    bool preview = route.Protocol == NativeInferenceRoute.ChatGpt;
    var transport = new Fixture(async (request, token) =>
    {
        using var payload = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(token));
        var root = payload.RootElement;
        Check(request.RequestUri == route.Endpoint && request.Method == HttpMethod.Post &&
            root.GetProperty("stream").GetBoolean() == preview && !root.GetProperty("store").GetBoolean());
        bool capPresent = root.TryGetProperty("max_output_tokens", out var cap);
        Check(preview ? !capPresent : capPresent && cap.GetInt32() == 1024);
        return JsonResponse(new
        {
            @object = "response",
            model = route.Model,
            status = "completed",
            output = new[]
            {
                new { type = "message", role = "assistant", status = "completed",
                    content = new[] { new { type = "output_text", text = "fixture text" } } }
            },
            usage = new { input_tokens = 8, output_tokens = outputTokens, total_tokens = 8 + outputTokens,
                input_tokens_details = new { cached_tokens = 0 } }
        }, preview);
    });
    var credential = JsonSerializer.Serialize(new
    {
        provider = route.Id, endpoint = route.Endpoint.AbsoluteUri, model = route.Model,
        authentication = route.Authentication, token = "fixture-only", expiresAt = DateTimeOffset.UtcNow.AddHours(1),
        issuedClientId = preview ? "fixture-client" : null,
        grantedScopes = preview ? new[] { "resource.invoke", "chatgpt.tokens.use.direct" } : null
    });
    var adapter = new OpenAiResponsesProvider(route, _ => transport, _ => credential);
    var result = await adapter.ExecuteAsync(ExecutionRequest.ForPureInference("fixture", route.Model));
    Check(transport.Sends == 1);
    return result;
}

static HttpResponseMessage JsonResponse<T>(T value, bool stream) => new(HttpStatusCode.OK)
{
    Content = stream
        ? new StringContent("data: " + JsonSerializer.Serialize(new { type = "response.completed", response = value }) + "\n\n",
            Encoding.UTF8, "text/event-stream")
        : new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
};

static void Check(bool condition, string? assertion = null)
{
    if (!condition) throw new InvalidOperationException(assertion ?? "Unexpected provider wire contract.");
    if (assertion is not null) Console.WriteLine("PASS " + assertion);
}

sealed class Fixture(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> response) : HttpMessageHandler
{
    public int Sends { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token)
    {
        ++Sends;
        return response(message, token);
    }
}
