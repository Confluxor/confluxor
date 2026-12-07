using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Orchestrix.Core;
using Orchestrix.Worker.Inference;

if (args is not [var directory, var mode, var portText] || !Path.IsPathFullyQualified(directory) ||
    !int.TryParse(portText, out var port) || port is < 1024 or > 65535) return 2;
var now = DateTimeOffset.UtcNow;
using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var anchor = Path.Combine(directory, "authority.der");
File.WriteAllBytes(anchor, signer.ExportSubjectPublicKeyInfo());
var endpoint = $"https://127.0.0.1:{port}/v1/dispatch";
using var leaf = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(directory, "leaf.pem")));

var pin = leaf.GetCertHashString(HashAlgorithmName.SHA256);
var payload = JsonSerializer.SerializeToUtf8Bytes(new
{
    version = 1, contract = "orchestrix-inference-v1", provider = "fixture", model = "fixture-model",
    funding = "local", endpoint, certificateSha256 = pin, recipient = "fixture", location = "inside",
    enforcement = "contained-offline-v1", healthy = true, modelReady = true, assessmentSha256 = new string('B', 64),
    localMemoryMiB = 256, maximumConcurrent = 1, priceVersion = "fixture-v1", currency = "USD", maximumUsd = 0,
    prepaidBalanceUsd = (decimal?)null, inputBytes = 4096, inputTokens = 4096, outputTokens = 128, outputBytes = 512,
    verifiedAt = now, statusExpiresAt = now.AddMinutes(5), expiresAt = now.AddMinutes(10),
    observations = new[] { "first", "second" }.Select(fixture => new { fixture, reviewVersion = "v1", reviewedAt = now,
        latencyMs = 1, totalTokens = 5, passed = true }), tlsRootDer = leaf.RawData,
    transportPolicy = mode switch { "hybrid" => "hybrid-required", "unknown" => "unknown", "tls13" or "floor" => "tls13", _ => "compatible" }
});
var path = Path.Combine(directory, "qualification.json");
File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(new { version = 1, algorithm = "ES256", payload,
    signature = signer.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation) }));
QualifiedGateway gateway;
try { gateway = QualifiedGateway.Load(path, anchor); }
catch (InvalidDataException) when (mode is "hybrid" or "unknown")
{
    Console.WriteLine("PASS " + mode);
    return 0;
}
if (mode is "hybrid" or "unknown") throw new InvalidDataException("Unsupported policy accepted.");
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
await using var registry = new ProviderRegistry();
gateway.Register(registry);
var provider = (IPolicyBoundExecution)await registry.AcquireAsync(gateway.Route.ProviderId, deadline.Token);
Environment.SetEnvironmentVariable(gateway.CredentialVariable,
    JsonSerializer.Serialize(new { provider = "fixture", certificateSha256 = pin, endpoint, token = "synthetic" }));
try
{
    var request = ExecutionRequest.ForPureInference("synthetic", gateway.Route.Model, TimeSpan.FromSeconds(5)) with
        { AuthorityExpiresAt = now.AddMinutes(2) };
    // This adapter-level fixture supplies the scheduler-owned scope on a synthetic local invocation.
    typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request,
        new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "task", "revision"));
    var result = await provider.ExecuteAsync(request, new(ExecutionMode.PureInference), null, deadline.Token);
    var unsupported = false;
    if (mode == "tls13" && result.Status != ExecutionStatus.RateLimited)
    {
        // Differentiate a backend that explicitly rejects TLS 1.3 from a product failure.
        using var socket = new TcpClient();
        await socket.ConnectAsync("127.0.0.1", port, deadline.Token);
        await using var stream = new SslStream(socket.GetStream());
        var chain = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust,
            DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.Offline };
        chain.CustomTrustStore.Add(leaf);
        try
        {
            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "127.0.0.1",
                EnabledSslProtocols = SslProtocols.Tls13, CertificateChainPolicy = chain }, deadline.Token);
        }
        catch (Exception error) when (error.GetBaseException() is PlatformNotSupportedException) { unsupported = true; }
    }
    var valid = mode == "valid" || mode == "tls13" && !unsupported;
    if (result.Status != (valid ? ExecutionStatus.RateLimited : ExecutionStatus.InvalidOutput))
        throw new InvalidDataException("Adapter status " + result.Status + " for " + mode);
    Console.WriteLine("PASS " + mode + (unsupported ? " unsupported-backend-denied" : ""));
}
finally { Environment.SetEnvironmentVariable(gateway.CredentialVariable, null); }
return 0;
