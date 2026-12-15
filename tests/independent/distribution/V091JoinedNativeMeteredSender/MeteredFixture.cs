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
internal sealed class MeteredFixture : IDisposable
{
    internal const string Price = "fixture-price-v1";
    internal const decimal MaximumUsd = 0.025m;
    internal readonly ECDsa Reconciler = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    internal string WorkerArtifacts { get; }

    private const UnixFileMode FileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode DirectoryMode = FileMode | UnixFileMode.UserExecute;
    private readonly DirectoryInfo root;
    private readonly DirectoryInfo socket;
    internal QualifiedGateway Gateway { get; }
    internal DedicatedSubscriptionNativeHost.Selection Selection { get; }
    internal string Ledger { get; }
    internal string SerializedHandoffCredential { get; }

    internal MeteredFixture(string custody, string databaseRoot, int databasePort, string database, string databaseUser,
        string databasePassword, string provider, string model, Guid deployment, Guid authorityEpoch, Guid workspace)
    {
        root = Directory.CreateDirectory(Path.Combine(custody, $"joined-native-{Guid.NewGuid():N}"), DirectoryMode);
        // Only the disposable Unix socket uses this short platform path.
        socket = Directory.CreateDirectory("/private/tmp/cfx-" + Guid.NewGuid().ToString("N"), DirectoryMode);
        string directory = Directory.CreateDirectory(Path.Combine(root.FullName, "configuration"), DirectoryMode).FullName;
        WorkerArtifacts = Directory.CreateDirectory(Path.Combine(root.FullName, "worker"), DirectoryMode).FullName;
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

        var native = new NativeInferenceRoute(provider, NativeInferenceRoute.Converse, model,
            "scoped-aws", 4096, 10, 30, "us-east-1") { RequireInputTokenCount = true };
        const string fixtureAccount = "000000000000";
        var pricing = new ProviderPreventiveLimits.BedrockTariff(fixtureAccount, native.Region!, model,
            native.Endpoint.AbsoluteUri, Price, "standard-in-region-text-only-all-in-usd-v1", 0.1m, 0.4m, 0,
            new string('A', 64), now.AddMinutes(3));
        var counter = Credential(MeteredWire.CountKey, MeteredWire.CountSession);
        var sender = Credential(MeteredWire.ConverseKey, MeteredWire.ConverseSession);
        var publicPermitKey = signer.ExportSubjectPublicKeyInfo();
        var senderUid = PosixPrivateStorage.User;
        var config = new DedicatedProviderSender.Configuration(1, senderUid, senderUid + 1, native,
            Digest(publicPermitKey), 4096, null, Price, null, pricing,
            Counter: new($"arn:aws:sts::{fixtureAccount}:assumed-role/count/fixture", Digest(counter)),
            Sender: new($"arn:aws:sts::{fixtureAccount}:assumed-role/converse/fixture", Digest(sender)),
            PermitLedgerDirectory: Ledger, PermitLedgerIdentity: PosixPrivateStorage.Identity(descriptor),
            RequireCommittedHandoff: true);
        var configBytes = JsonSerializer.SerializeToUtf8Bytes(config, QualifiedGateway.Json);
        var endpoint = $"https://localhost:{port}{DedicatedMeteredHandoff.Path}";
        var certificatePin = Digest(leaf.RawData);
        var doc = new QualifiedGateway.Document(6, "dedicated-metered-v1", provider, model, "metered",
            endpoint, certificatePin, "joined-fixture", "outside", "bounded-charge-v1", true, true,
            new string('A', 64), null, 1, Price, "USD", MaximumUsd, null, native.InputBytes, 4096, native.OutputTokens,
            4096, now, now.AddSeconds(60), now.AddMinutes(3),
            [new("direct", "v1", now, 1, 8, true), new("denial", "v1", now, 1, 8, true)],
            TlsRootDer: leaf.RawData, Native: native, InstrumentPublicKey: Reconciler.ExportSubjectPublicKeyInfo(),
            ModelRevision: "fixture-v1", TransportPolicy: "tls13")
        {
            BedrockPricing = pricing,
            DedicatedMetered = new(Digest(configBytes), config.AuthorizationKeySha256, publicPermitKey)
        };
        var evidence = JsonSerializer.SerializeToUtf8Bytes(doc, QualifiedGateway.Json);
        var enrollmentPublic = enrollment.ExportSubjectPublicKeyInfo();
        var envelope = JsonSerializer.SerializeToUtf8Bytes(new QualifiedGateway.Envelope(1, "ES256", evidence,
            enrollment.SignData(evidence, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
            QualifiedGateway.Json);
        var qualified = QualifiedGateway.Load(envelope, enrollmentPublic, TimeProvider.System, null);
        var ingress = Path.Combine(AppContext.BaseDirectory, "Confluxor.SubscriptionIngress");
        var dbCa = File.ReadAllBytes(databaseRoot);
        var settings = new DedicatedSubscriptionNativeHost.Settings(2, port, deployment, Digest(enrollmentPublic),
            qualified.ReviewedRuntimeVersion!, certificatePin, now, "127.0.0.1", databasePort, database,
            databaseUser, Digest(dbCa), authorityEpoch, ingress, Digest(File.ReadAllBytes(ingress)), socket.FullName) { MeteredWorkspace = workspace };
        string listenerPassword = RandomNumberGenerator.GetHexString(32);
        string handoffPassword = RandomNumberGenerator.GetHexString(32);
        Write("native-receiver.json", JsonSerializer.SerializeToUtf8Bytes(settings, QualifiedGateway.Json));
        Write("configuration.json", configBytes);
        Write("bedrock-counter.json", counter);
        Write("bedrock-sender.json", sender);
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
        Selection = new(directory, TimeProvider.System, metered: true);
        Gateway = Selection.LoadQualification();
        Selection.RequirePrivateFiles(Gateway);
        SerializedHandoffCredential = JsonSerializer.Serialize(new GatewayInferenceProvider.Credential(endpoint, certificatePin,
            provider, handoffPassword), QualifiedGateway.Json);

        byte[] Credential(string key, string session) => JsonSerializer.SerializeToUtf8Bytes(
            new BedrockSignedTransport.Credential(key, "fixture-secret-" + key, session, now.AddMinutes(2)),
            QualifiedGateway.Json);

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
        Reconciler.Dispose();
        root.Delete(recursive: true);
        socket.Delete(recursive: true);
    }
}

internal static class MeteredWire
{
    internal const string CountKey = "FAKECOUNTIDENTITY";
    internal const string ConverseKey = "FAKECONVERSEIDENTITY";
    internal const string CountSession = "synthetic-count-session";
    internal const string ConverseSession = "synthetic-converse-session";
}
