using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Confluxor.CertificateLists;
using Confluxor.CertificateLists.Refresh;
using Confluxor.Worker.Inference;
using Refresh = Confluxor.CertificateLists.Refresh.Program;

internal static class Loopback
{
    internal static readonly string[] Scenarios = ["chain and no application data", "wrong name", "unknown root",
        "expired", "future", "client only", "silent server", "closed port", "refresh then Apply",
        "reset without application data", "reset after application data"];

    internal static void Test(string scenario, string folder)
    {
        const string host = "auth.openai.com";
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = listener.LocalEndpoint;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        if (scenario == "closed port")
        {
            listener.Stop();
            try { DisposeChain(ServerCertificates.Read(host, endpoint, timeout.Token)); }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionRefused) { return; }
            throw new Exception("Closed port accepted");
        }
        if (scenario == "silent server")
        {
            var accepted = listener.AcceptTcpClientAsync(timeout.Token);
            using var shortLimit = new CancellationTokenSource(200);
            try { DisposeChain(ServerCertificates.Read(host, endpoint, shortLimit.Token)); }
            catch (OperationCanceledException) when (shortLimit.IsCancellationRequested)
            {
                using var peer = accepted.AsTask().GetAwaiter().GetResult();
                return;
            }
            throw new Exception("Missing handshake timeout");
        }

        var now = DateTimeOffset.UtcNow;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var ca = new CertificateRequest("CN=Test root", key, HashAlgorithmName.SHA256);
        ca.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        ca.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        ca.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(ca.PublicKey, false));
        using var root = ca.CreateSelfSigned(now.AddDays(-10), now.AddDays(10));
        using var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Test leaf", serverKey, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("auth.openai.com");
        names.AddDnsName("api.openai.com");
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid(scenario == "client only" ? "1.3.6.1.5.5.7.3.2" : "1.3.6.1.5.5.7.3.1") }, true));
        request.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension([Pki.First]));
        using var leaf = request.Create(root, now.AddDays(scenario == "future" ? 1 : -2),
            now.AddDays(scenario == "expired" ? -1 : 2), RandomNumberGenerator.GetBytes(16));
        using var server = leaf.CopyWithPrivateKey(serverKey);
        var context = SslStreamCertificateContext.Create(server, null, offline: true);

        var handshakeDone = new TaskCompletionSource();
        async Task<bool> ReceivedData(CancellationToken token)
        {
            using var peer = await listener.AcceptTcpClientAsync(token);
            using var network = new CountingNetworkStream(peer.Client);
            using var tls = new SslStream(network);
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificateContext = context }, token);
            network.BytesRead = 0;
            handshakeDone.TrySetResult();
            // TLS may already have buffered a byte alongside the final handshake record.
            try
            {
                if (await tls.ReadAsync(new byte[1], token) != 0) return true;
            }
            catch (IOException e) when (e.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset })
            {
                // Closing with unread TLS 1.3 tickets can reset an otherwise idle connection.
            }
            return network.BytesRead != 0;
        }

        if (scenario is "reset without application data" or "reset after application data")
        {
            var sendByte = scenario == "reset after application data";
            var serving = ReceivedData(timeout.Token);
            using (var client = new TcpClient())
            {
                client.ConnectAsync((IPEndPoint)endpoint, timeout.Token).AsTask().GetAwaiter().GetResult();
                using var tls = new SslStream(client.GetStream());
                tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = host,
                    CertificateChainPolicy = new X509ChainPolicy { DisableCertificateDownloads = true,
                        RevocationMode = X509RevocationMode.Offline },
                    // Trust only this test's freshly generated leaf and matching hostname.
                    RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                        (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == 0 && leaf.Equals(certificate)
                }, timeout.Token).GetAwaiter().GetResult();
                if (sendByte) tls.WriteByte(1);
                // The server may still be sending TLS 1.3 tickets. Reset only after its handshake has finished.
                handshakeDone.Task.WaitAsync(timeout.Token).GetAwaiter().GetResult();
                client.LingerState = new LingerOption(true, 0);
                client.Client.Close();
            }
            if (serving.GetAwaiter().GetResult() != sendByte)
                throw new Exception("Unexpected application data before reset");
            return;
        }

        X509Certificate2[] Connect(string name, CancellationToken token)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, token);
            var serving = ReceivedData(stop.Token);
            X509Certificate2[] chain;
            try { chain = ServerCertificates.Read(name, endpoint, stop.Token, scenario == "unknown root" ? null : root); }
            catch
            {
                stop.Cancel();
                try { serving.GetAwaiter().GetResult(); }
                catch (Exception error) when (error is OperationCanceledException or IOException or AuthenticationException) { }
                throw;
            }
            if (serving.GetAwaiter().GetResult()) throw new Exception("Application data received");
            return chain;
        }

        if (scenario == "refresh then Apply")
        {
            var bytes = new CertificateRevocationListBuilder().Build(root, 1, now.AddDays(1), HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1, now.AddHours(-1));
            var output = new StringWriter();
            var code = Refresh.Run([folder], Connect, (_, _) => bytes, () => now, output, timeout.Token);
            var lists = new StoredCertificateLists(folder);
            if (code != 0 || !lists.Read(new(Pki.First), default).SequenceEqual(bytes)) throw new Exception(output.ToString());
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(root);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.Offline;
            chain.ChainPolicy.DisableCertificateDownloads = true;
            var options = new SslClientAuthenticationOptions();
            IssuerRevocationLists.Apply(options, lists.Read);
            if (chain.Build(leaf) || !options.RemoteCertificateValidationCallback!(options, leaf, chain,
                    SslPolicyErrors.RemoteCertificateChainErrors)) throw new Exception("Stored list did not resolve revocation");
            return;
        }

        var valid = scenario == Scenarios[0];
        X509Certificate2[] result;
        try { result = Connect(scenario == "wrong name" ? "wrong.example.test" : host, timeout.Token); }
        catch (AuthenticationException) when (!valid) { return; }
        try
        {
            if (!valid || result.Length != 2 || !result[0].Equals(leaf) || !result[1].Equals(root))
                throw new Exception("Unexpected chain");
        }
        finally { DisposeChain(result); }
    }

    private sealed class CountingNetworkStream(Socket socket) : NetworkStream(socket)
    {
        public long BytesRead { get; set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            var count = await base.ReadAsync(buffer, token);
            BytesRead += count;
            return count;
        }
    }

    private static void DisposeChain(X509Certificate2[] chain)
    {
        foreach (var certificate in chain) certificate.Dispose();
    }
}
