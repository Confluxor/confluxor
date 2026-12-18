using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Worker.Transport;

namespace Confluxor.Worker.Inference;

internal static class PersonalSubscriptionTransport
{
    private sealed record Selection(int Version, string LibrarySha256, string RootSha256, string RevocationsSha256);

    internal static Func<Uri, string, HttpMessageHandler> Load(string directory, string pin, Uri endpoint, int maximumResponseBytes)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowDuplicateProperties = false
        };
        var root = Path.Combine(directory, "transport");
        var selection = JsonSerializer.Deserialize<Selection>(ChatGptOAuthTransport.ReadPinned(
            Path.Combine(root, "selection.json"), pin, 4096), options);
        if (selection is not { Version: 1 } || endpoint.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(endpoint.UserInfo) || !string.IsNullOrEmpty(endpoint.Query) ||
            !string.IsNullOrEmpty(endpoint.Fragment))
            throw new InvalidDataException("Invalid personal subscription transport selection.");
        var trust = ChatGptOAuthTransport.ReadPinned(Path.Combine(root, "root.der"), selection.RootSha256, 32768);
        using var certificate = X509CertificateLoader.LoadCertificate(trust);
        if (!certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData) ||
            certificate.Extensions.OfType<X509BasicConstraintsExtension>().SingleOrDefault()?.CertificateAuthority != true ||
            certificate.Extensions.OfType<X509KeyUsageExtension>().SingleOrDefault()?.KeyUsages
                .HasFlag(X509KeyUsageFlags.KeyCertSign) != true)
            throw new InvalidDataException("Personal subscription transport requires a pinned certificate authority.");
        var revocations = ChatGptOAuthTransport.ReadPinned(Path.Combine(root, "revocations.pem"),
            selection.RevocationsSha256, 8 * 1024 * 1024);
        var transport = HybridCurlTransport.Load(Path.Combine(root, "bridge.dylib"), selection.LibrarySha256);
        transport.RequireRevocationSupport();
        return (request, policy) => request == endpoint && policy == "tls13"
            ? transport.HandlerWithRevocation(uri => uri == endpoint, trust, revocations, maximumResponseBytes)
            : throw new InvalidOperationException("The request is outside the selected subscription transport.");
    }
}
