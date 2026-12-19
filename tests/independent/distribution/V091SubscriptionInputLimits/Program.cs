using System.Net;
using System.Security.Cryptography;
using System.Text;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Inference;

const string model = "gpt-6.2-sol";
var defaults = SubscriptionInputLimits.Default;
var passed = 0;
byte[]? Payload(string text, SubscriptionInputLimits? limits = null) =>
    ProviderPreventiveLimits.LocalSubscriptionPayload(model, text, limits ?? defaults);
void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    passed++;
    Console.WriteLine("PASS " + name);
}

Check(defaults is { MaximumWords: 2000, MaximumSerializedBytes: 16384 } && defaults.Valid, "defaults");
Check(!new SubscriptionInputLimits(0, 16384).Valid && !new SubscriptionInputLimits(2000, 65537).Valid &&
    new SubscriptionInputLimits(65536, 65536).Valid, "administrative range");
var words = string.Join(' ', Enumerable.Repeat("word", 2000));
Check(Payload(words) is not null, "exact 2000 words");
Check(Payload(words + " last") is null, "2001 words despite unused byte budget");
int overhead = OpenAiResponsesProvider.SubscriptionPayload(model, "").Length;
var bytes = new string('x', 16384 - overhead);
Check(Payload(bytes)?.Length == 16384, "exact serialized byte limit");
Check(Payload(bytes + "x") is null, "16385 bytes despite one word");
Check(Payload("é e\u0301 中文 مرحبا 𐐷 १२", new(6, 16384)) is not null &&
    Payload("é e\u0301 中文 مرحبا 𐐷 १२", new(5, 16384)) is null, "Unicode words, marks and supplementary letters");
Check(Payload("\ud800") is null, "invalid surrogate cannot be replaced in transit");
var code = "function f(){return 4;}\n{\"key\":\"one\",\"number\":1}";
Check(Payload(code, new(8, 16384)) is not null && Payload(code, new(7, 16384)) is null, "source and minified JSON count words");
var escaped = string.Concat(Enumerable.Repeat("😀", 1400));
Check(Encoding.UTF8.GetByteCount(escaped) < 16384 && Payload(escaped) is null, "actual JSON escaping counts against bytes");
var combined = $"instructions {words}";
Check(Payload(combined) is null, "full assembled input is measured");
Check(new SubscriptionInputLimits(1800, 18000).Tighten(new(1900, 13000)) == new SubscriptionInputLimits(1800, 13000),
    "both workspace ceilings intersect independently");
var payload = Payload("pass")!;
Check(new SubscriptionInputDispatchCheck("fixture", defaults, 1, payload.Length).AllowedBy(defaults) &&
    !new SubscriptionInputDispatchCheck("fixture", defaults, 2, payload.Length).AllowedBy(new(1, 16384)),
    "current tighter workspace fence denies exact validated metrics");
Check(!SHA256.HashData(payload).SequenceEqual(SHA256.HashData(Payload("pass changed")!)), "mutated input changes the transmitted digest");

var route = new NativeInferenceRoute("fixture", NativeInferenceRoute.ChatGpt, model, "registered-oauth", 4096, 1024, 30);
var sends = 0;
var lookups = 0;
byte[]? sent = null;
var provider = new OpenAiResponsesProvider(route, _ => new Handler(async (message, token) =>
{
    sends++;
    sent = await message.Content!.ReadAsByteArrayAsync(token);
    var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""
        event: response.completed
        data: {"type":"response.completed","response":{"object":"response","model":"gpt-6.2-sol","status":"completed","usage":{"input_tokens":11234,"input_tokens_details":{"cached_tokens":0},"output_tokens":3,"total_tokens":11237},"output":[{"type":"message","role":"assistant","status":"completed","content":[{"type":"output_text","text":"ok"}]}]}}

        """ + "\n") };
    response.Content.Headers.ContentType = new("text/event-stream");
    return response;
}), _ =>
{
    lookups++;
    return """{"provider":"fixture","endpoint":"https://api.openai.com/v1/responses","model":"gpt-6.2-sol","authentication":"registered-oauth","token":"synthetic-valid-token","expiresAt":"2099-01-01T00:00:00Z","issuedClientId":"fixture","grantedScopes":["resource.invoke","chatgpt.tokens.use.direct"]}""";
});
var denied = await provider.ExecuteAsync(ExecutionRequest.ForPureInference(words + " last", model));
Check(denied.Status == ExecutionStatus.PolicyUnavailable && sends == 0 && lookups == 0, "oversize refused before credential or transport");
var outcome = await provider.ExecuteAsync(ExecutionRequest.ForPureInference(bytes, model));
Check(sends == 1 && sent!.SequenceEqual(Payload(bytes)!), "canonical checked bytes are exact transmitted bytes");
Check(outcome.Status == ExecutionStatus.Succeeded && outcome.Usage?.InputTokens == 11234,
    "provider-reported input recorded above former token ceiling");
await SubscriptionAdministrationChecks.RunAsync(Check);
Console.WriteLine($"Subscription input limits: {passed} passed, 0 failed, 0 skipped.");
return 0;

sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
}
