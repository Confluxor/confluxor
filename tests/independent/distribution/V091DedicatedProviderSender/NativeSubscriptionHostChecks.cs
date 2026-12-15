using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

[UnsupportedOSPlatform("windows")]
internal static class NativeSubscriptionHostChecks
{
    internal static async Task RunAsync(string root, uint uid, DateTimeOffset now, Action<string> pass)
    {
        const UnixFileMode fileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var directory = Directory.CreateDirectory(Path.Combine(root, "native-receiver"), fileMode | UnixFileMode.UserExecute).FullName;
        var ledger = Directory.CreateDirectory(Path.Combine(root, "native-ledger"), fileMode | UnixFileMode.UserExecute).FullName;
        using var ledgerFd = PosixPrivateStorage.OpenDirectory(ledger);
        using var enrollment = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var permitKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var tls = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var csr = new CertificateRequest("CN=Synthetic Confluxor Receiver", tls, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        csr.CertificateExtensions.Add(san.Build());
        csr.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        csr.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyCertSign, true));
        using var certificate = csr.CreateSelfSigned(now.AddMinutes(-1), now.AddMinutes(10));
        string certPin = DedicatedProviderSender.Digest(certificate.RawData);
        var portProbe = new TcpListener(IPAddress.Loopback, 0);
        portProbe.Start();
        int port = ((IPEndPoint)portProbe.LocalEndpoint).Port;
        portProbe.Stop();
        string endpoint = $"https://127.0.0.1:{port}{DedicatedSubscriptionHandoff.Path}";

        var route = new NativeInferenceRoute("synthetic", NativeInferenceRoute.ChatGpt, "gpt-6.2-sol", "registered-oauth",
            4096, 1024, 30) { SubscriptionInputLimits = SubscriptionInputLimits.Default };
        byte[] publicPermitKey = permitKey.ExportSubjectPublicKeyInfo();
        var config = new DedicatedProviderSender.Configuration(1, uid, uid + 1, route,
            DedicatedProviderSender.Digest(publicPermitKey), 4096, null, "included", null, null,
            PermitLedgerDirectory: ledger, PermitLedgerIdentity: PosixPrivateStorage.Identity(ledgerFd),
            SubscriptionGrantBindingSha256: new string('A', 64), RequireCommittedHandoff: true);
        var configBytes = JsonSerializer.SerializeToUtf8Bytes(config, QualifiedGateway.Json);
        var document = new QualifiedGateway.Document(5, "dedicated-subscription-v1", route.Id, route.Model, "subscription", endpoint,
            certPin, "native-fixture", "outside", "entitlement-only-v2", true, true, new string('B', 64), null, 1,
            config.PriceVersion, "USD", 0, null, route.InputBytes, config.InputTokens, route.OutputTokens, 4096,
            now.AddSeconds(-10), now.AddSeconds(30), now.AddMinutes(2),
            [new("first", "v1", now.AddSeconds(-10), 1, 5, true), new("second", "v1", now.AddSeconds(-10), 1, 5, true)],
            new("fixture-quota", 20, 60, now.AddMinutes(10), true, false),
            TlsRootDer: certificate.RawData, ModelRevision: "fixture-native-v1", TransportPolicy: "tls13")
        {
            SubscriptionInputLimits = SubscriptionInputLimits.Default,
            DedicatedSubscription = new(DedicatedProviderSender.Digest(configBytes), config.AuthorizationKeySha256)
        };
        const string handoff = "synthetic-native-host-handoff";
        var enrollmentPublic = enrollment.ExportSubjectPublicKeyInfo();
        var clock = new TestClock(now);
        var original = Envelope(document);
        var reviewed = QualifiedGateway.Load(original, enrollmentPublic, clock, null).ReviewedRuntimeVersion!;
        byte[] rootPem = Encoding.UTF8.GetBytes(certificate.ExportCertificatePem());
        var settings = new DedicatedSubscriptionNativeHost.Settings(1, port, Guid.NewGuid(),
            DedicatedProviderSender.Digest(enrollmentPublic), reviewed, certPin, now.AddSeconds(-15),
            "localhost", 5432, "fixture", "fixture_sender", DedicatedProviderSender.Digest(rootPem), Guid.NewGuid());
        Write("native-receiver.json", JsonSerializer.SerializeToUtf8Bytes(settings, QualifiedGateway.Json));
        Write("listener.pem", rootPem);
        Write("listener.key", Encoding.UTF8.GetBytes(tls.ExportPkcs8PrivateKeyPem()));
        Write("qualification.json", original);
        Write("qualification.der", enrollmentPublic);
        Write("configuration.json", configBytes);
        Write("database-ca.pem", rootPem);
        Write("database-password", "synthetic-db-password"u8.ToArray());
        Write("handoff-token.sha256", SHA256.HashData(Encoding.ASCII.GetBytes(handoff)));
        Write("authorization.der", publicPermitKey);
        Write("permit-authority.pkcs8", permitKey.ExportPkcs8PrivateKey());

        using var selected = new DedicatedSubscriptionNativeHost.Selection(directory, clock);
        var initial = selected.LoadQualification();
        selected.RequirePrivateFiles(initial);
        Require(!File.Exists(Path.Combine(directory, "subscription.json")),
            "native receiver custody check needs no provider grant or database connection");

        using var rootFd = PosixPrivateStorage.OpenDirectory(directory);
        PosixPrivateStorage.PublishReceipt(rootFd, "database-ca.pem", "wrong root"u8);
        Reject(() => selected.RequirePrivateFiles(initial), "native receiver rejects a changed database CA before connection");
        PosixPrivateStorage.PublishReceipt(rootFd, "database-ca.pem", rootPem);
        PosixPrivateStorage.PublishReceipt(rootFd, "authorization.der", enrollmentPublic);
        Reject(() => selected.RequirePrivateFiles(initial), "native receiver rejects an unrelated permit verification key");
        PosixPrivateStorage.PublishReceipt(rootFd, "authorization.der", publicPermitKey);
        PosixPrivateStorage.PublishReceipt(rootFd, "native-receiver.json",
            JsonSerializer.SerializeToUtf8Bytes(settings with { ListenerCertificateSha256 = new string('C', 64) }, QualifiedGateway.Json));
        Reject(() =>
        {
            using var mismatched = new DedicatedSubscriptionNativeHost.Selection(directory, clock);
        }, "native receiver rejects a listener certificate outside the pinned configuration");
        PosixPrivateStorage.PublishReceipt(rootFd, "native-receiver.json", JsonSerializer.SerializeToUtf8Bytes(settings, QualifiedGateway.Json));
        PosixPrivateStorage.PublishReceipt(rootFd, "qualification.json", Envelope(document with { Endpoint = endpoint.Replace("127.0.0.1", "localhost") }));
        Reject(() => selected.LoadQualification(), "native receiver rejects another signed listener address");

        var renewed = document with { VerifiedAt = now.AddSeconds(-3), StatusExpiresAt = now.AddSeconds(45),
            Entitlement = document.Entitlement! with { UsedPercent = 21 } };
        PosixPrivateStorage.PublishReceipt(rootFd, "qualification.json", Envelope(renewed));
        Require(!initial.ModelQualificationCurrent && selected.LoadQualification().EvidenceDigest != initial.EvidenceDigest,
            "renewed signed entitlement fences the previous request epoch");
        PosixPrivateStorage.PublishReceipt(rootFd, "qualification.json", original);
        Reject(() => selected.LoadQualification(), "the receiver refuses an older signed entitlement even while it remains unexpired");
        PosixPrivateStorage.PublishReceipt(rootFd, "qualification.json", Envelope(renewed));

        var authority = new TestHandoffStorage(null, "task");
        if (OperatingSystem.IsMacOS())
        {
            Require(await DedicatedSubscriptionNativeHost.RunAsync(directory, checkOnly: true) == 2,
                "macOS preflight refuses unavailable managed TLS 1.3 server support before database or listener startup");
            try
            {
                await using var unavailable = DedicatedSubscriptionNativeHost.Build(selected, authority);
                throw new InvalidOperationException("Native macOS listener did not fail closed.");
            }
            catch (PlatformNotSupportedException) { pass("macOS cannot enable a listener that would weaken the TLS 1.3 floor"); }
        }
        else
        {
            await using var nativeHost = DedicatedSubscriptionNativeHost.Build(selected, authority);
            await nativeHost.StartAsync();
            try
            {
                Require(nativeHost.Urls.SequenceEqual(new[] { $"https://127.0.0.1:{port}" }),
                    "native receiver listens only on pinned IPv4 loopback HTTPS");
                using var client = Client(SslProtocols.Tls13, certPin);
                if (await Send(client, "wrong") != HttpStatusCode.Forbidden ||
                    await Send(client, handoff, "localhost:" + port) != HttpStatusCode.Forbidden ||
                    await Send(client, handoff) != HttpStatusCode.Forbidden || authority.Attempts != 0)
                    throw new InvalidOperationException("Native receiver crossed its HTTPS request authority checks.");
                await RequireTlsRefusal(SslProtocols.Tls12, certPin, "native listener refuses TLS 1.2");
                await RequireTlsRefusal(SslProtocols.Tls13, new string('A', 64), "the HTTPS connection refuses a different certificate pin");
                pass("real pinned TLS 1.3 enforces strict protocol, peer identity, handoff bearer, Host header and permit checks");
            }
            finally { await nativeHost.StopAsync(); }
        }

        void Reject(Action action, string label)
        {
            try { action(); }
            catch (Exception failure) when (failure is InvalidDataException or IOException or CryptographicException)
            { pass(label); return; }
            throw new InvalidOperationException(label);
        }

        void Require(bool condition, string label)
        {
            if (!condition) throw new InvalidOperationException(label);
            pass(label);
        }

        byte[] Envelope(QualifiedGateway.Document value)
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json);
            return JsonSerializer.SerializeToUtf8Bytes(new QualifiedGateway.Envelope(1, "ES256", body,
                enrollment.SignData(body, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)), QualifiedGateway.Json);
        }

        HttpClient Client(SslProtocols protocol, string pin)
        {
            var chain = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust,
                RevocationMode = X509RevocationMode.NoCheck, DisableCertificateDownloads = true };
            chain.CustomTrustStore.Add(certificate);
            var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, SslOptions = new()
            {
                EnabledSslProtocols = protocol,
                CertificateChainPolicy = chain,
                RemoteCertificateValidationCallback = (_, peer, _, errors) => errors == SslPolicyErrors.None && peer != null &&
                    Convert.ToHexString(peer.GetCertHash(HashAlgorithmName.SHA256)) == pin
            } };
            return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        }

        async Task<HttpStatusCode> Send(HttpClient client, string token, string? host = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
                { Content = new StringContent("null", Encoding.UTF8, "application/json") };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (host is not null) request.Headers.Host = host;
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }

        async Task RequireTlsRefusal(SslProtocols protocol, string pin, string label)
        {
            using var client = Client(protocol, pin);
            try { await Send(client, handoff); }
            catch (HttpRequestException) { return; }
            throw new InvalidOperationException(label);
        }

        void Write(string name, byte[] bytes)
        {
            using var output = new FileStream(Path.Combine(directory, name), new FileStreamOptions
                { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = fileMode });
            output.Write(bytes);
        }
    }
}
