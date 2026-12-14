using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Inference;

if (args is not [var folder, var receiverPort, var trapPort] || !Path.IsPathFullyQualified(folder) ||
    !int.TryParse(receiverPort, out var first) || !int.TryParse(trapPort, out var second) || first == second)
    throw new ArgumentException("Expected exact local fixture directory and two disposable loopback listeners.");
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
var token = deadline.Token;

const string prompt = "Approved synthetic context";
const string provider = "fixture-local-chat";
const string model = "fixture-chat-v1";
const string credential = "loopback-only-fixture";
const string apiPath = "/v1/chat/completions";
var now = DateTimeOffset.UtcNow;
var endpoint = new Uri($"https://127.0.0.1:{first}{apiPath}");
var trap = new Uri($"https://127.0.0.1:{second}{apiPath}");

using var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(folder, "peer.pem")));
using var alternative = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(folder, "alternate.pem")));
var pin = certificate.GetCertHashString(HashAlgorithmName.SHA256);
var alternatePin = alternative.GetCertHashString(HashAlgorithmName.SHA256);
Need(pin != alternatePin, "The independent fixture leaf must have a different pin.");

using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var anchor = Path.Combine(folder, "qualification-anchor.der");
File.WriteAllBytes(anchor, signer.ExportSubjectPublicKeyInfo());
var qualified = Qualification("exact", pin);
var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "fixture", "v1");
var request = ExecutionRequest.ForPureInference(prompt, model, TimeSpan.FromSeconds(3))
    with { AuthorityExpiresAt = now.AddMinutes(1) };
// This is a transport qualification. Stock scheduler handoff is tested independently.
typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request, scope);
using var foreignTrace = new Activity("untrusted-fixture").Start();
foreignTrace.AddBaggage("ambient-identifier-test", "ambient-identifier-test");

var positive = await InvokeAsync(qualified, request, endpoint, pin);
Need(positive is { Status: ExecutionStatus.Succeeded, FinalResponse: "deterministic outcome", Usage.TotalTokens: 6,
    LocalComputeSlotsUsed: 1, ChargeReceipt: null },
    $"Expected the exact nonbillable qualified peer and observed usage, got {positive.Status}.");
Console.WriteLine("PASS actual TLS qualified chat delivers one bounded tool-free request without ambient credentials or tracing");

var wrongCredential = await InvokeAsync(qualified, request, trap, pin);
var wrongPin = await InvokeAsync(Qualification("wrong-leaf", alternatePin), request, endpoint, alternatePin);
Need(wrongCredential.Status == ExecutionStatus.AuthenticationUnavailable && wrongPin is { Status: ExecutionStatus.InvalidOutput, UnavailableAdapter: Confluxor.Core.Observability.GovernanceAdapter.Network },
    $"Expected credential destination and otherwise trusted TLS leaf pin mismatch refusal, got {wrongCredential.Status}/{wrongPin.Status}.");
Console.WriteLine("PASS wrong credential recipient and an otherwise trusted leaf with the wrong pin receive zero prompt bytes");

var refused = await InvokeAsync(qualified, request, endpoint, pin);
Need(refused.Status == ExecutionStatus.AgentFailed && refused.FinalResponse is null,
    "A qualified receiver's method-preserving redirect must not result in a response.");
Console.WriteLine("PASS actual method-preserving TLS redirect cannot forward to another local receiver");
Console.WriteLine("PASS V03 qualified chat transport (3 checks)");

QualifiedGateway Qualification(string name, string certificatePin)
{
    var payload = JsonSerializer.SerializeToUtf8Bytes(new
    {
        version = 3, contract = "isolated-chat-completions-v1", provider, model,
        funding = "local", endpoint = endpoint.AbsoluteUri, certificateSha256 = certificatePin, recipient = "local-fixture",
        location = "inside", enforcement = "contained-offline-v1", assessmentSha256 = new string('a', 64),
        localMemoryMiB = 2048, maximumConcurrent = 1, healthy = true, modelReady = true, priceVersion = "fixture-v1",
        currency = "USD", maximumUsd = 0, prepaidBalanceUsd = (decimal?)null,
        inputBytes = 128, inputTokens = 32, outputBytes = 128, outputTokens = 8,
        verifiedAt = now, statusExpiresAt = now.AddMinutes(5), expiresAt = now.AddMinutes(10),
        observations = new[] { "one", "two" }.Select(fixture => new
        {
            fixture, reviewVersion = "fixture-v1", reviewedAt = now.AddSeconds(-1), latencyMs = 1, totalTokens = 6, passed = true,
        }),
        tlsRootDer = certificate.RawData,
    });
    var signature = signer.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    var evidence = Path.Combine(folder, name + ".json");
    File.WriteAllBytes(evidence, JsonSerializer.SerializeToUtf8Bytes(new { version = 1, algorithm = "ES256", payload, signature }));
    return QualifiedGateway.Load(evidence, anchor);
}

async Task<ExecutionResult> InvokeAsync(QualifiedGateway gateway, ExecutionRequest invocation, Uri credentialEndpoint, string certificatePin)
{
    var variable = gateway.CredentialVariable;
    var previous = Environment.GetEnvironmentVariable(variable);
    Environment.SetEnvironmentVariable(variable, JsonSerializer.Serialize(new
    {
        endpoint = credentialEndpoint.AbsoluteUri, certificateSha256 = certificatePin, provider, token = credential,
    }));
    try
    {
        await using var registry = new ProviderRegistry();
        gateway.Register(registry);
        return await ((IExecutionProvider)await registry.AcquireAsync(provider, token)).ExecuteAsync(invocation, token);
    }
    finally { Environment.SetEnvironmentVariable(variable, previous); }
}

static void Need(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
