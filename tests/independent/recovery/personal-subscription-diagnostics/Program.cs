using System.Net;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Inference;

var route = new NativeInferenceRoute("fixture", NativeInferenceRoute.ChatGpt, "fixture-model", "registered-oauth", 4096, 600, 30);
var dispatch = Guid.NewGuid();
var credential = JsonSerializer.Serialize(new
{
    provider = route.Id, endpoint = route.Endpoint.AbsoluteUri, model = route.Model,
    authentication = route.Authentication, token = "private-fixture-credential", expiresAt = DateTimeOffset.UtcNow.AddHours(1),
    issuedClientId = "fixture-client", grantedScopes = new[] { "resource.invoke", "chatgpt.tokens.use.direct" }
});
var log = new StringWriter();
var saved = Console.Error;
try
{
    Console.SetError(log);
    await Expect(new(HttpStatusCode.OK) { Content = new StringContent("private-fixture-body", null, "application/json") },
        ExecutionStatus.InvalidOutput, "reason=media");
    await Expect(new(HttpStatusCode.BadRequest) { Content = new StringContent("private-fixture-body", null, "text/plain") },
        ExecutionStatus.InvalidProviderRequest, "http=400");
    await Expect(new(HttpStatusCode.OK) { Content = new StringContent("data: private-fixture-body\n\n", null, "text/event-stream") },
        ExecutionStatus.InvalidOutput, "reason=stream");
}
finally { Console.SetError(saved); }

async Task Expect(HttpResponseMessage response, ExecutionStatus status, string classification)
{
    var provider = new OpenAiResponsesProvider(route, _ => new Receiver(response), _ => credential,
        diagnosticDispatch: dispatch);
    var result = await provider.ExecuteAsync(ExecutionRequest.ForPureInference("private-fixture-prompt", route.Model));
    var recorded = log.ToString().TrimEnd();
    if (result.Status != status || result.Usage is not null ||
        recorded != $"Subscription response rejected: dispatch={dispatch} {classification}")
        throw new InvalidOperationException("Expected one dispatch-bound redacted failure classification with unknown usage.");
    log.GetStringBuilder().Clear();
    Console.WriteLine("PASS explicit sender correlation " + classification);
}

sealed class Receiver(HttpResponseMessage response) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.Headers.Accept.Single().MediaType != "text/event-stream")
            throw new InvalidOperationException("Expected streaming content negotiation.");
        return Task.FromResult(response);
    }
}
