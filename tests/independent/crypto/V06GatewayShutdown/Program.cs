using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Orchestrix.Core;
using Orchestrix.Worker.Inference;

if (args is not [var directory, var portText] || !int.TryParse(portText, out var port) ||
    port is < 1024 or > 65535) return 2;
var now = DateTimeOffset.UtcNow;
using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var anchor = Path.Combine(directory, "authority.der");
File.WriteAllBytes(anchor, signer.ExportSubjectPublicKeyInfo());
var endpoint = $"https://127.0.0.1:{port}/v1/dispatch";
using var leaf = X509CertificateLoader.LoadCertificateFromFile(Path.Combine(directory, "leaf.pem"));
var pin = leaf.GetCertHashString(HashAlgorithmName.SHA256);
var payload = JsonSerializer.SerializeToUtf8Bytes(new
{
    version = 1, contract = "orchestrix-inference-v1", provider = "fixture", model = "fixture-model",
    funding = "local", endpoint, certificateSha256 = pin, recipient = "fixture", location = "inside",
    enforcement = "contained-offline-v1", healthy = true, modelReady = true, assessmentSha256 = new string('B', 64),
    localMemoryMiB = 256, maximumConcurrent = 1, priceVersion = "fixture-v1", currency = "USD", maximumUsd = 0,
    prepaidBalanceUsd = (decimal?)null, inputBytes = 4096, inputTokens = 4096, outputTokens = 128, outputBytes = 512,
    verifiedAt = now, statusExpiresAt = now.AddMinutes(5), expiresAt = now.AddMinutes(10),
    observations = new[] { "first", "second" }.Select(fixture => new
        { fixture, reviewVersion = "v1", reviewedAt = now, latencyMs = 1, totalTokens = 5, passed = true }),
    tlsRootDer = leaf.RawData, transportPolicy = "tls13"
});
var qualification = Path.Combine(directory, "qualification.json");
File.WriteAllBytes(qualification, JsonSerializer.SerializeToUtf8Bytes(new
{
    version = 1, algorithm = "ES256", payload,
    signature = signer.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
}));
var gateway = QualifiedGateway.Load(qualification, anchor);
await using var registry = new ProviderRegistry();
gateway.Register(registry);
Environment.SetEnvironmentVariable(gateway.CredentialVariable,
    JsonSerializer.Serialize(new { provider = "fixture", certificateSha256 = pin, endpoint, token = "synthetic" }));
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
var provider = (IPolicyBoundExecution)await registry.AcquireAsync(gateway.Route.ProviderId, deadline.Token);
var request = ExecutionRequest.ForPureInference(new string('x', 3000), gateway.Route.Model, TimeSpan.FromSeconds(3)) with
    { AuthorityExpiresAt = now.AddMinutes(2) };
typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request,
    new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "task", "revision"));
var result = await provider.ExecuteAsync(request, new(ExecutionMode.PureInference), null, deadline.Token);
if (result.Status == ExecutionStatus.Succeeded &&
    (result.FinalResponse != "verified receipt" || result.Usage is not { InputTokens: 7, OutputTokens: 3 }))
    return 3;
if (result.Status != ExecutionStatus.Succeeded && (result.FinalResponse != null || result.ChargeReceipt != null))
    return 4;
Console.WriteLine(result.Status);
return 0;
