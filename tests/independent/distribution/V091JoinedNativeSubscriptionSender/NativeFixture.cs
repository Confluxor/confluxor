using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

[SupportedOSPlatform("macos")]
internal sealed class NativeFixture : IDisposable
{
    internal const string UpstreamToken = "synthetic-in-memory-provider-token";

    private const UnixFileMode FileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode DirectoryMode = FileMode | UnixFileMode.UserExecute;
    private readonly DirectoryInfo root;
    private readonly DirectoryInfo socket;
    internal QualifiedGateway Gateway { get; }
    internal DedicatedSubscriptionNativeHost.Selection Selection { get; }
    internal string ConfigurationDirectory { get; }
    internal string Ledger { get; }
    internal string SerializedHandoffCredential { get; }

    internal NativeFixture(string custody, string databaseRoot, int databasePort, string database, string databaseUser,
        string databasePassword, string provider, string model, Guid deployment, Guid authorityEpoch)
    {
        root = Directory.CreateDirectory(Path.Combine(custody, $"joined-native-{Guid.NewGuid():N}"), DirectoryMode);
        // Only the disposable Unix socket uses this short platform path.
        socket = Directory.CreateDirectory("/private/tmp/cfx-" + Guid.NewGuid().ToString("N"), DirectoryMode);
        ConfigurationDirectory = Directory.CreateDirectory(Path.Combine(root.FullName, "configuration"), DirectoryMode).FullName;
        string directory = ConfigurationDirectory;
        Ledger = Directory.CreateDirectory(Path.Combine(root.FullName, "ledger"), DirectoryMode).FullName;
        using var descriptor = PosixPrivateStorage.OpenDirectory(Ledger);
        using var enrollment = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var tlsKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow;
        var cert = new CertificateRequest("CN=Joined synthetic sender", tlsKey, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        cert.CertificateExtensions.Add(san.Build());
        // The locally pinned synthetic loopback identity is its own trust anchor.
        // The database trust root remains independently generated and separate.
        cert.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        cert.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature |
            X509KeyUsageFlags.KeyCertSign, true));
        cert.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
        using var leaf = cert.CreateSelfSigned(now.AddMinutes(-1), now.AddMinutes(10));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var native = new NativeInferenceRoute(provider, NativeInferenceRoute.ChatGpt, model, "registered-oauth", 4096, 1024, 30)
        { SubscriptionInputLimits = SubscriptionInputLimits.Default };
        var bearer = JsonSerializer.SerializeToUtf8Bytes(new { provider, endpoint = native.Endpoint.AbsoluteUri, model,
            authentication = native.Authentication, token = UpstreamToken, expiresAt = now.AddMinutes(2),
            issuedClientId = "synthetic-issued-client", grantedScopes = new[] { "resource.invoke", "chatgpt.tokens.use.direct" } });
        var publicPermitKey = signer.ExportSubjectPublicKeyInfo();
        var senderUid = PosixPrivateStorage.User;
        var config = new DedicatedProviderSender.Configuration(1, senderUid, senderUid + 1, native,
            Digest(publicPermitKey), 4096, null, "included", null, null,
            SubscriptionCredentialSha256: Digest(bearer), PermitLedgerDirectory: Ledger,
            PermitLedgerIdentity: PosixPrivateStorage.Identity(descriptor),
            SubscriptionGrantBindingSha256: new string('C', 64), RequireCommittedHandoff: true);
        var configBytes = JsonSerializer.SerializeToUtf8Bytes(config, QualifiedGateway.Json);
        var endpoint = $"https://localhost:{port}{DedicatedSubscriptionHandoff.Path}";
        var certificatePin = Digest(leaf.RawData);
        var doc = new QualifiedGateway.Document(5, "dedicated-subscription-v1", provider, model, "subscription",
            endpoint, certificatePin, "joined-fixture", "outside", "entitlement-only-v2", true, true,
            new string('A', 64), null, 1, "included", "USD", 0, null, native.InputBytes, 4096, native.OutputTokens,
            4096, now, now.AddSeconds(55), now.AddMinutes(3),
            [new("direct", "v1", now, 1, 8, true), new("denial", "v1", now, 1, 8, true)],
            new("joined-fixture-window", 10, 60, now.AddMinutes(10), true, false),
            TlsRootDer: leaf.RawData, ModelRevision: "fixture-v1", TransportPolicy: "tls13")
        {
            SubscriptionInputLimits = SubscriptionInputLimits.Default,
            DedicatedSubscription = new(Digest(configBytes), config.AuthorizationKeySha256)
        };
        var evidence = JsonSerializer.SerializeToUtf8Bytes(doc, QualifiedGateway.Json);
        var enrollmentPublic = enrollment.ExportSubjectPublicKeyInfo();
        var envelope = JsonSerializer.SerializeToUtf8Bytes(new QualifiedGateway.Envelope(1, "ES256", evidence,
            enrollment.SignData(evidence, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
            QualifiedGateway.Json);
        var qualified = QualifiedGateway.Load(envelope, enrollmentPublic, TimeProvider.System, null);
        var ingress = Path.Combine(AppContext.BaseDirectory, "Confluxor.SubscriptionIngress");
        var dbCa = File.ReadAllBytes(databaseRoot);
        var settings = new DedicatedSubscriptionNativeHost.Settings(1, port, deployment, Digest(enrollmentPublic),
            qualified.ReviewedRuntimeVersion!, certificatePin, now, "127.0.0.1", databasePort, database,
            databaseUser, Digest(dbCa), authorityEpoch, ingress, Digest(File.ReadAllBytes(ingress)), socket.FullName);
        string listenerPassword = RandomNumberGenerator.GetHexString(32);
        string handoffPassword = RandomNumberGenerator.GetHexString(32);
        Write("native-receiver.json", JsonSerializer.SerializeToUtf8Bytes(settings, QualifiedGateway.Json));
        Write("configuration.json", configBytes);
        Write("subscription.json", bearer);
        Write("qualification.json", envelope);
        Write("qualification.der", enrollmentPublic);
        Write("authorization.der", publicPermitKey);
        Write("permit-authority.pkcs8", signer.ExportPkcs8PrivateKey());
        Write("listener.pem", Encoding.ASCII.GetBytes(leaf.ExportCertificatePem()));
        Write("listener.p12", leaf.Export(X509ContentType.Pkcs12, listenerPassword));
        Write("listener-password", Encoding.ASCII.GetBytes(listenerPassword));
        Write("database-ca.pem", dbCa);
        Write("database-password", Encoding.ASCII.GetBytes(databasePassword));
        Write("handoff-token.sha256", SHA256.HashData(Encoding.ASCII.GetBytes(handoffPassword)));
        Selection = new(directory, TimeProvider.System);
        Gateway = Selection.LoadQualification();
        Selection.RequirePrivateFiles(Gateway);
        SerializedHandoffCredential = JsonSerializer.Serialize(new GatewayInferenceProvider.Credential(endpoint, certificatePin,
            provider, handoffPassword), QualifiedGateway.Json);

        void Write(string name, byte[] bytes)
        {
            using var file = new FileStream(Path.Combine(directory, name), new FileStreamOptions
            { Mode = System.IO.FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = FileMode });
            file.Write(bytes);
        }
    }

    private static string Digest(byte[] contents) => Convert.ToHexString(SHA256.HashData(contents));

    public void Dispose()
    {
        Selection.Dispose();
        root.Delete(recursive: true);
        socket.Delete(recursive: true);
    }
}

internal sealed class SyntheticProvider(Uri endpoint, byte[] exactWire, string model, Action sent, Func<bool> truncate) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.Method != HttpMethod.Post || request.RequestUri != endpoint ||
            request.Headers.Authorization?.Parameter != NativeFixture.UpstreamToken ||
            request.Content is null || !(await request.Content.ReadAsByteArrayAsync(token)).SequenceEqual(exactWire))
            throw new InvalidOperationException("The bounded fake rejected a changed native request.");
        sent();
        if (truncate())
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("data: {\"type\":\"response.output_text.delta\",\"delta\":\"synthetic partial\"}\n\n",
                    Encoding.UTF8, "text/event-stream")
            };
        var reply = JsonSerializer.Serialize(new
        {
            type = "response.completed",
            response = new
            {
                @object = "response", model, status = "completed",
                usage = new { input_tokens = 5, input_tokens_details = new { cached_tokens = 0 }, output_tokens = 3, total_tokens = 8 },
                output = new[] { new { type = "message", role = "assistant", status = "completed",
                    content = new[] { new { type = "output_text", text = "synthetic proof" } } } }
            }
        });
        return new(HttpStatusCode.OK) { Content = new StringContent($"data: {reply}\n\n", Encoding.UTF8, "text/event-stream") };
    }
}
