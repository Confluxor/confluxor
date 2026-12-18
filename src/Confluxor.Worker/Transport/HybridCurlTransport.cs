using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Confluxor.Worker.Transport;

/// <summary>Operator-provisioned libcurl/OpenSSL transport. The native transfer checks the live TLS session.</summary>
internal sealed class HybridCurlTransport
{
    private const int MaximumRequest = Confluxor.Core.PersonalBuildTechnicalBounds.RequestBytes;
    private const int MaximumHeaders = 16 * 1024;
    private static readonly Lazy<HybridCurlTransport> Configured = new(() => Load(
        Environment.GetEnvironmentVariable("CONFLUXOR_HYBRID_CURL_LIBRARY"),
        Environment.GetEnvironmentVariable("CONFLUXOR_HYBRID_CURL_SHA256")));

    private readonly Transfer transfer;
    private readonly RevocationTransfer? revocationTransfer;
    internal HybridCurlSource? Source { get; }

    private HybridCurlTransport(Transfer transfer, HybridCurlSource? source, RevocationTransfer? revocationTransfer) =>
        (this.transfer, Source, this.revocationTransfer) = (transfer, source, revocationTransfer);

    internal static HybridCurlTransport RequireConfigured() => Configured.Value;

    internal static HybridCurlTransport Load(string? path, string? digest)
    {
        if (path is null || !Path.IsPathFullyQualified(path) || Path.GetFullPath(path) != path ||
            digest is not { Length: 64 } || !digest.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException("Strict HTTPS requires an operator-pinned native transport.");

        for (var ancestor = new DirectoryInfo(Path.GetDirectoryName(path)!); ancestor is not null; ancestor = ancestor.Parent)
            if (!ancestor.Exists || (ancestor.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("The native HTTPS installation must use a canonical path.");

        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
            throw new InvalidOperationException("The native HTTPS library must be a regular file.");
        using var library = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (library.Length is <= 0 or > 64 * 1024 * 1024 ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(library), Convert.FromHexString(digest)))
            throw new InvalidOperationException("The native HTTPS library does not match its deployment pin.");

        // Keep the vetted library loaded for process lifetime. Initialization and configuration run once.
        var handle = NativeLibrary.Load(path);
        try
        {
            var initialize = Marshal.GetDelegateForFunctionPointer<Initialize>(NativeLibrary.GetExport(handle, "ox_curl_initialize"));
            var transfer = Marshal.GetDelegateForFunctionPointer<Transfer>(NativeLibrary.GetExport(handle, "ox_curl_transfer"));
            if (initialize() != 1)
                throw new InvalidOperationException("The native HTTPS library has an unsupported backend or version.");
            var revocation = NativeLibrary.TryGetExport(handle, "ox_curl_transfer_revocation_v1", out var symbol)
                ? Marshal.GetDelegateForFunctionPointer<RevocationTransfer>(symbol) : null;
            return new(transfer, HybridCurlSource.TryLoad(handle), revocation);
        }
        catch
        {
            NativeLibrary.Free(handle);
            throw;
        }
    }

    internal HttpMessageHandler Handler(Func<Uri, bool> permits, byte[]? rootDer = null, string? certificateSha256 = null, int maximumResponse = 256 * 1024)
    {
        byte[]? rootPem = null;
        if (rootDer is not null)
        {
            using var root = X509CertificateLoader.LoadCertificate(rootDer);
            rootPem = Encoding.ASCII.GetBytes(root.ExportCertificatePem());
        }
        return new HandlerImpl(transfer, permits, rootPem,
            certificateSha256 is null ? null : Convert.FromHexString(certificateSha256), maximumResponse);
    }

    internal void RequireRevocationSupport()
    {
        if (revocationTransfer is null)
            throw new InvalidOperationException("The pinned HTTPS library lacks the required revocation profile.");
    }

    internal HttpMessageHandler HandlerWithRevocation(Func<Uri, bool> permits, byte[] trustAnchorDer, byte[] crls, int maximumResponse)
    {
        RequireRevocationSupport();
        if (crls.Length is <= 0 or > 8 * 1024 * 1024)
            throw new InvalidOperationException("The revocation bundle is absent or exceeds its limit.");
        using var root = X509CertificateLoader.LoadCertificate(trustAnchorDer);
        byte[] rootPem = Encoding.ASCII.GetBytes(root.ExportCertificatePem());
        return new HandlerImpl(TransferWithRevocation, permits, rootPem, null, maximumResponse);

        int TransferWithRevocation(string url, string method, byte[] headers, byte[]? body, int bodyLength,
            byte[]? rootBytes, int rootLength, byte[]? pin, Receive receive, Cancel cancel, out int status)
        {
            var result = revocationTransfer!(url, method, headers, body, bodyLength, rootBytes, rootLength, pin, crls,
                crls.Length, receive, cancel, out status);
            // libcurl TLS connect, peer verification and CRL file errors. Keep provider data out of diagnostics.
            if (result is 35 or 60 or 82)
                throw new HttpRequestException(HttpRequestError.SecureConnectionError, "OAuth TLS verification failed.");
            return result;
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Initialize();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Transfer([MarshalAs(UnmanagedType.LPUTF8Str)] string url,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string method, byte[] headers, byte[]? body, int bodyLength,
        byte[]? root, int rootLength, byte[]? pin, Receive receive, Cancel cancel, out int status);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RevocationTransfer([MarshalAs(UnmanagedType.LPUTF8Str)] string url,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string method, byte[] headers, byte[]? body, int bodyLength,
        byte[]? root, int rootLength, byte[]? pin, byte[] crls, int crlLength, Receive receive, Cancel cancel, out int status);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Receive(IntPtr bytes, nuint length, int header);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Cancel();

    internal sealed class HybridTransferException(int nativeCode)
        : HttpRequestException("Strict HTTPS did not complete an authenticated hybrid transfer.")
    {
        internal int NativeCode { get; } = nativeCode;
    }

    private sealed class HandlerImpl(Transfer transfer, Func<Uri, bool> permits, byte[]? root, byte[]? pin, int maximumResponse) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri is not { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0, Fragment.Length: 0 } uri ||
                !permits(uri) || request.Version != HttpVersion.Version11 ||
                request.Method.Method is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE") ||
                request.Headers.Host is { } host && !string.Equals(host, uri.Authority, StringComparison.OrdinalIgnoreCase) ||
                request.Headers.ExpectContinue is true || request.Headers.TransferEncoding.Count != 0 ||
                request.Headers.Contains("Proxy-Authorization") || request.Headers.Contains("Upgrade") ||
                request.Headers.Contains("Trailer") || request.Headers.Contains("TE") ||
                request.Headers.Connection.Any(value => !value.Equals("close", StringComparison.OrdinalIgnoreCase)))
                throw new HttpRequestException("The request is outside the strict HTTPS transport profile.");

            byte[]? body = null;
            if (request.Content is { } content)
            {
                await content.LoadIntoBufferAsync(MaximumRequest, token);
                body = await content.ReadAsByteArrayAsync(token);
            }

            var headers = new StringBuilder("Expect:\n");
            Append(request.Headers);
            if (request.Content is not null)
                Append(request.Content.Headers);
            var wireHeaders = Encoding.ASCII.GetBytes(headers.Append('\0').ToString());
            try
            {
                // Each request owns a fresh connection. The progress callback observes cancellation
                // while native code owns TLS and the HTTP transfer.
                return await Task.Run(() => Exchange(request, uri, wireHeaders, body, token), token);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(wireHeaders);
                if (body is not null) CryptographicOperations.ZeroMemory(body);
            }

            void Append(System.Net.Http.Headers.HttpHeaders values)
            {
                foreach (var (name, items) in values.NonValidated)
                {
                    if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (var value in items)
                    {
                        if (value.Length == 0 || value.Any(c => c < 32 || c > 126) ||
                            headers.Length + name.Length + value.Length + 3 > MaximumHeaders)
                            throw new HttpRequestException("Invalid strict HTTPS request headers.");
                        headers.Append(name).Append(": ").Append(value).Append('\n');
                    }
                }
            }
        }

        private HttpResponseMessage Exchange(HttpRequestMessage request, Uri uri, byte[] headers, byte[]? body, CancellationToken token)
        {
            using var payload = new MemoryStream();
            using var fields = new MemoryStream();
            var buffer = new byte[16384];
            var responseTooLarge = false;
            int ReceiveBytes(IntPtr bytes, nuint length, int header)
            {
                var target = header == 1 ? fields : payload;
                var limit = header == 1 ? MaximumHeaders : maximumResponse;
                if (token.IsCancellationRequested || length > (nuint)buffer.Length) return 0;
                if (length > (nuint)(limit - target.Length))
                {
                    responseTooLarge = true;
                    return 0;
                }
                Marshal.Copy(bytes, buffer, 0, (int)length);
                target.Write(buffer, 0, (int)length);
                return 1;
            }

            try
            {
                token.ThrowIfCancellationRequested();
                var result = transfer(uri.AbsoluteUri, request.Method.Method, headers, body, body?.Length ?? -1,
                    root, root?.Length ?? 0, pin, ReceiveBytes, () => token.IsCancellationRequested ? 1 : 0, out var status);
                token.ThrowIfCancellationRequested();
                if (responseTooLarge)
                    throw new HttpRequestException(HttpRequestError.ConfigurationLimitExceeded, "Strict HTTPS response exceeds its limit.");
                if (result != 0)
                    throw new HybridTransferException(result);

                var response = new HttpResponseMessage((HttpStatusCode)status)
                {
                    RequestMessage = request,
                    Version = HttpVersion.Version11,
                    Content = new ByteArrayContent(payload.ToArray())
                };
                try
                {
                    var blocks = Encoding.Latin1.GetString(fields.GetBuffer(), 0, (int)fields.Length)
                        .Split("\r\n\r\n", StringSplitOptions.RemoveEmptyEntries);
                    var statusLine = FormattableString.Invariant($"HTTP/1.1 {status}");
                    var final = blocks.LastOrDefault(block => block == statusLine ||
                        block.StartsWith(statusLine + " ", StringComparison.Ordinal) ||
                        block.StartsWith(statusLine + "\r\n", StringComparison.Ordinal));
                    if (final is null) throw new HttpRequestException("The strict HTTPS response header is invalid.");
                    foreach (var field in final.Split("\r\n").Skip(1))
                    {
                        int colon = field.IndexOf(':');
                        if (colon <= 0) throw new HttpRequestException("The strict HTTPS response header is invalid.");
                        string name = field[..colon];
                        string value = field[(colon + 1)..].Trim();
                        if (!response.Headers.TryAddWithoutValidation(name, value) &&
                            !response.Content.Headers.TryAddWithoutValidation(name, value))
                            throw new HttpRequestException("The strict HTTPS response header is invalid.");
                    }
                    return response;
                }
                catch
                {
                    response.Dispose();
                    throw;
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(buffer);
                CryptographicOperations.ZeroMemory(payload.GetBuffer().AsSpan(0, (int)payload.Length));
                CryptographicOperations.ZeroMemory(fields.GetBuffer().AsSpan(0, (int)fields.Length));
            }
        }
    }
}
