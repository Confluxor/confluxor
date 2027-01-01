using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Confluxor.CertificateLists.Refresh;

internal static class ServerCertificates
{
    internal static X509Certificate2[] Read(string host, EndPoint endpoint, CancellationToken token,
        X509Certificate2? root = null)
    {
        var policy = new X509ChainPolicy
        {
            DisableCertificateDownloads = true,
            // This handshake carries no application data. We need the chain to fetch issuer-signed lists.
            RevocationMode = X509RevocationMode.NoCheck,
            ApplicationPolicy = { new Oid("1.3.6.1.5.5.7.3.1") }
        };
        if (root != null)
        {
            policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            policy.CustomTrustStore.Add(root);
        }

        List<X509Certificate2> copies = [];
        var options = new SslClientAuthenticationOptions
        {
            TargetHost = host,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateChainPolicy = policy,
            RemoteCertificateValidationCallback = (_, _, chain, errors) =>
            {
                if (errors != SslPolicyErrors.None || chain == null || chain.ChainElements.Count < 2) return false;
                foreach (var element in chain.ChainElements) copies.Add(new X509Certificate2(element.Certificate));
                return true;
            }
        };
        try
        {
            using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            socket.ConnectAsync(endpoint, token).AsTask().GetAwaiter().GetResult();
            using var tls = new SslStream(new NetworkStream(socket));
            tls.AuthenticateAsClientAsync(options, token).GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
            if (copies.Count == 0) throw new AuthenticationException("Missing certificate chain.");
            return copies.ToArray();
        }
        catch
        {
            foreach (var certificate in copies) certificate.Dispose();
            throw;
        }
    }
}
