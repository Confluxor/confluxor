using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.WorkSources;

/// <summary>Stock GitHub work-source HTTPS pinned to an explicitly selected disposable local fixture.</summary>
internal sealed partial class WorkSourceLoopbackFixture : IDisposable
{
    private sealed record Selection(int Version, Uri Origin, string CertificatePath, string CertificateSha256);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true)]
    [JsonSerializable(typeof(Selection))]
    private sealed partial class WorkSourceLoopbackFixtureWire : JsonSerializerContext;

    private readonly string path;
    private readonly string pin;
    private readonly int port;
    private readonly X509Certificate2 certificate;
    private readonly byte[] certificatePin;

    [UnsupportedOSPlatform("windows")]
    internal WorkSourceLoopbackFixture(string path, string pin)
    {
        if (!Canonical(path) || !EngineeringGenerationInventory.Digest(pin))
            throw new InvalidDataException("Pinned work-source fixture configuration is required.");
        this.path = path;
        this.pin = pin;
        var selected = JsonSerializer.Deserialize(ReadSelection(), WorkSourceLoopbackFixtureWire.Default.Selection);
        if (selected is not { Version: 1, Origin: { IsAbsoluteUri: true, Scheme: "https", IdnHost: "127.0.0.1",
                Port: >= 1024 and <= 65535, UserInfo.Length: 0, Query.Length: 0, Fragment.Length: 0, AbsolutePath: "/" } } ||
            !Canonical(selected.CertificatePath) || !EngineeringGenerationInventory.Digest(selected.CertificateSha256))
            throw new InvalidDataException("Invalid GitHub loopback fixture.");
        port = selected.Origin.Port;
        certificatePin = Convert.FromHexString(selected.CertificateSha256);
        var pem = Encoding.ASCII.GetString(ReadFile(selected.CertificatePath, 16384)).Trim();
        if (!PemEncoding.TryFind(pem, out var fields) || fields.Location.GetOffsetAndLength(pem.Length) != (0, pem.Length) ||
            !pem.AsSpan()[fields.Label].SequenceEqual("CERTIFICATE"))
            throw new InvalidDataException("The work-source fixture requires one pinned TLS certificate.");
        certificate = X509Certificate2.CreateFromPem(pem);
        if (!MatchesCertificate(certificate) ||
            !certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData) ||
            certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(extension => extension.CertificateAuthority))
        {
            certificate.Dispose();
            throw new InvalidDataException("The work-source fixture TLS leaf differs from its authorized identity.");
        }
    }

    internal bool Current()
    {
        if (OperatingSystem.IsWindows()) return false;
        try { _ = ReadSelection(); return true; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
    }

    internal SslClientAuthenticationOptions Tls() => new()
    {
        AllowTlsResume = false,
        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
        CertificateChainPolicy = new()
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            CustomTrustStore = { certificate },
            DisableCertificateDownloads = true,
            RevocationMode = X509RevocationMode.NoCheck
        },
        RemoteCertificateValidationCallback = (_, presented, _, errors) =>
            errors == SslPolicyErrors.None && presented is not null && Current() && MatchesCertificate(presented)
    };

    internal ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        if (context.InitialRequestMessage.RequestUri?.IdnHost != "api.github.com" || !Current())
            throw new HttpRequestException("The pinned GitHub fixture is unavailable.");
        return WorkSourceTransport.ConnectAsync(context,
            (socket, _, ct) => socket.ConnectAsync(IPAddress.Loopback, port, ct), token);
    }

    public void Dispose() => certificate.Dispose();

    private bool MatchesCertificate(X509Certificate value) =>
        CryptographicOperations.FixedTimeEquals(value.GetCertHash(HashAlgorithmName.SHA256), certificatePin);

    [UnsupportedOSPlatform("windows")]
    private byte[] ReadSelection()
    {
        var bytes = ReadFile(path, 16384);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != pin)
            throw new InvalidDataException("Work-source fixture policy changed.");
        return bytes;
    }

    [UnsupportedOSPlatform("windows")]
    private static byte[] ReadFile(string path, int limit)
    {
        using var input = PosixPrivateStorage.OpenDeploymentFile(path);
        var length = input.Length;
        if (length is < 1 || length > limit) throw new InvalidDataException("Invalid work-source fixture file size.");
        var bytes = new byte[(int)length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("Work-source fixture file changed while reading.");
        return bytes;
    }

    private static bool Canonical(string? value) =>
        value is not null && Path.IsPathFullyQualified(value) && !value.Any(char.IsControl) &&
        Path.GetFullPath(value) == value;
}
