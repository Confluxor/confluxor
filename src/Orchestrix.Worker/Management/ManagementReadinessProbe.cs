using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Orchestrix.Worker.Management;

internal static class ManagementReadinessProbe
{
    public static async Task<int> RunAsync()
    {
        try
        {
            var value = Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_PORT") ?? "8443";
            if (!ushort.TryParse(value, out var port) || port < 1024) return 2;
            var protocols = Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_MIN_TLS") switch
            {
                null or "1.2" => SslProtocols.Tls12 | SslProtocols.Tls13,
                "1.3" => SslProtocols.Tls13,
                _ => throw new InvalidOperationException("Invalid TLS policy.")
            };
            using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false };
            handler.SslOptions.EnabledSslProtocols = protocols;
            using var anchor = ReadAnchor();
            if (anchor is not null)
                handler.SslOptions.CertificateChainPolicy = new X509ChainPolicy
                {
                    TrustMode = X509ChainTrustMode.CustomRootTrust,
                    CustomTrustStore = { anchor },
                    DisableCertificateDownloads = true
                };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
            using var result = await client.GetAsync($"https://127.0.0.1:{port}/health/ready",
                HttpCompletionOption.ResponseHeadersRead);
            return result.StatusCode == HttpStatusCode.OK ? 0 : 1;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException
            or OperationCanceledException or InvalidOperationException or CryptographicException or ArgumentException)
        {
            return 1;
        }
    }

    private static X509Certificate2? ReadAnchor()
    {
        var path = Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_PROBE_CA_PEM");
        if (path is null) return null;
        var file = new FileInfo(path);
        if (!Path.IsPathFullyQualified(path) || !file.Exists || file.LinkTarget is not null)
            throw new InvalidOperationException("Invalid probe trust file.");
        using var input = file.OpenRead();
        var length = input.Length;
        if (length is <= 0 or > 65536) throw new InvalidOperationException("Invalid probe trust file.");
        var pem = new byte[(int)length];
        input.ReadExactly(pem);
        if (input.ReadByte() != -1) throw new InvalidOperationException("Invalid probe trust file.");
        return X509Certificate2.CreateFromPem(System.Text.Encoding.ASCII.GetString(pem));
    }
}
