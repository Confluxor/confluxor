using System.Net;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Inference;

var route = new NativeInferenceRoute("fixture", NativeInferenceRoute.ChatGpt, "fixture-model", "registered-oauth", 4096, 310, 30);
var credential = JsonSerializer.Serialize(new
{
    provider = route.Id, endpoint = route.Endpoint.AbsoluteUri, model = route.Model,
    authentication = route.Authentication, token = "private-fixture-credential", expiresAt = DateTimeOffset.UtcNow.AddHours(1),
    issuedClientId = "fixture-client", grantedScopes = new[] { "resource.invoke", "chatgpt.tokens.use.direct" }
});
const string receipt = """
    {"type":"response.completed","response":{"id":"resp_fixture","object":"response","model":"fixture-model","status":"completed","usage":{"input_tokens":8,"output_tokens":2,"total_tokens":10,"input_tokens_details":{"cached_tokens":0}},"output":[{"type":"message","role":"assistant","status":"completed","content":[{"type":"output_text","text":"receipt"}]}]}}
    """;
var sse = "event: response.completed\ndata: " + receipt + "\n\n";
await Check("pinned stream", sse, ExecutionStatus.Succeeded);
await Check("default strict", sse, ExecutionStatus.InvalidOutput, pinned: false);
await Check("explicit JSON", sse, ExecutionStatus.InvalidOutput, media: ["application/json"]);
await Check("malformed media", sse, ExecutionStatus.InvalidOutput, media: ["@@"]);
await Check("duplicate media", sse, ExecutionStatus.InvalidOutput, media: ["text/event-stream", "text/event-stream"]);
await Check("encoded", sse, ExecutionStatus.InvalidOutput, encoding: "gzip");
await Check("empty", "", ExecutionStatus.InvalidOutput);
await Check("plain JSON", receipt, ExecutionStatus.InvalidOutput);
await Check("truncated event", sse.TrimEnd(), ExecutionStatus.InvalidOutput);
await Check("repeated completion", sse + sse, ExecutionStatus.InvalidOutput);
await Check("wrong model", sse.Replace("fixture-model", "other-model"), ExecutionStatus.InvalidOutput);
await Check("missing receipt", sse.Replace("\"id\":\"resp_fixture\",", ""), ExecutionStatus.InvalidOutput);
await Check("inconsistent usage", sse.Replace("\"total_tokens\":10", "\"total_tokens\":11"), ExecutionStatus.InvalidOutput);
await Check("bounded body", new string('x', 262145), ExecutionStatus.UnknownProviderOutcome);

async Task Check(string name, string body, ExecutionStatus expected, bool pinned = true, string[]? media = null, string? encoding = null)
{
    using var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)) };
    if (media is not null) response.Content.Headers.TryAddWithoutValidation("Content-Type", media);
    if (encoding is not null) response.Content.Headers.ContentEncoding.Add(encoding);
    var provider = new OpenAiResponsesProvider(route, _ => new Receiver(response), _ => credential,
        personalIdentityEncoding: true, allowUntypedEventStream: pinned);
    var result = await provider.ExecuteAsync(ExecutionRequest.ForPureInference("private-fixture-prompt", route.Model));
    if (result.Status != expected ||
        (expected == ExecutionStatus.Succeeded ? result.Usage is not { InputTokens: 8, OutputTokens: 2 } || result.FinalResponse != "receipt"
            : result.Usage is not null || result.FinalResponse is not null))
        throw new InvalidOperationException("Unexpected result for " + name + ": " + result.Status);
    Console.WriteLine("PASS " + name);
}

sealed class Receiver(HttpResponseMessage response) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(response);
}
