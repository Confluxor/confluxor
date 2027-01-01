using System.Formats.Asn1;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Confluxor.Worker.Inference;

namespace Confluxor.CertificateLists.Refresh;

internal static class Program
{
    private const string Auth = "auth.openai.com";
    private const string Api = "api.openai.com";

    private static int Main(string[] args) => Run(args,
        (host, token) => ServerCertificates.Read(host, new DnsEndPoint(host, 443), token),
        IssuerRevocationLists.Download, () => DateTimeOffset.UtcNow, Console.Out, CancellationToken.None);

    internal static int Run(string[] args, Func<string, CancellationToken, X509Certificate2[]> connect,
        Func<Uri, CancellationToken, byte[]> download, Func<DateTimeOffset> clock, TextWriter output,
        CancellationToken token, int connectMs = 15_000, int downloadMs = 30_000, int runMs = 180_000)
    {
        if (args.Length != 1) return 2;
        using var run = CancellationTokenSource.CreateLinkedTokenSource(token);
        run.CancelAfter(runMs);
        StoredCertificateLists lists;
        FileStream ownership;
        try
        {
            lists = new StoredCertificateLists(args[0]);
            var path = Path.Combine(Path.GetFullPath(args[0]), "refresh.lock");
            if (new FileInfo(path).LinkTarget != null) return 2;
            if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            ownership = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.OpenOrCreate,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            });
        }
        catch (IOException error) when (error.HResult is 35 or 11) { return 3; } // EWOULDBLOCK on macOS and Linux
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException) { return 2; }

        byte[] Fetch(Uri uri, CancellationToken parent)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(parent);
            limit.CancelAfter(downloadMs);
            var bytes = download(uri, limit.Token);
            limit.Token.ThrowIfCancellationRequested();
            return bytes;
        }

        using var held = ownership;
        var success = true;
        foreach (var host in new[] { Auth, Api })
        {
            X509Certificate2[] chain = [];
            try
            {
                run.Token.ThrowIfCancellationRequested();
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(run.Token))
                {
                    limit.CancelAfter(connectMs);
                    chain = connect(host, limit.Token);
                    limit.Token.ThrowIfCancellationRequested();
                }
                var results = CertificateListRefresh.Run(chain, lists, Fetch, clock(), run.Token);
                if (results.Count == 0)
                {
                    output.WriteLine($"{host} NoLists");
                    success = false;
                }
                foreach (var result in results)
                {
                    output.WriteLine($"{host} {result.Outcome} {result.Address.AbsoluteUri}");
                    if (result.Outcome is not (ListOutcome.Saved or ListOutcome.Unchanged)) success = false;
                }
            }
            catch (Exception error) when (error is IOException or SocketException or AuthenticationException
                or CryptographicException or AsnContentException or OperationCanceledException or TimeoutException
                or ArgumentException or HttpRequestException)
            {
                output.WriteLine($"{host} Failed");
                success = false;
            }
            finally
            {
                foreach (var certificate in chain) certificate.Dispose();
            }
            if (run.IsCancellationRequested) return 1;
        }
        return success ? 0 : 1;
    }
}
