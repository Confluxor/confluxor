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
    await Refused(null, null, "media-missing");
    await Refused("application/json", null, "media-json");
    await Refused("text/html", null, "media-other");
    await Refused("text/event-stream", "gzip", "encoding-unsupported");
    await Refused("text/event-stream", "identity", "stream");
    await Refused("text/event-stream", "identity", "media", personal: false);

}
finally { Console.SetError(saved); }

async Task Refused(string? media, string? encoding, string reason, bool personal = true)
{
    using var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: private-fixture-body\n\n") };
    response.Content.Headers.ContentType = media is null ? null : new(media);
    if (encoding is not null) response.Content.Headers.ContentEncoding.Add(encoding);
    var provider = new OpenAiResponsesProvider(route, _ => new Receiver(response), _ => credential,
        diagnosticDispatch: dispatch, personalIdentityEncoding: personal);
    var result = await provider.ExecuteAsync(ExecutionRequest.ForPureInference("private-fixture-prompt", route.Model));
    var recorded = log.ToString().TrimEnd();
    if (result.Status != ExecutionStatus.InvalidOutput || result.Usage is not null ||
        recorded != $"Subscription response rejected: dispatch={dispatch} reason={reason}")
        throw new InvalidOperationException("Expected one dispatch-bound redacted failure classification with unknown usage.");
    log.GetStringBuilder().Clear();
    Console.WriteLine("PASS personal wire classification " + reason);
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
