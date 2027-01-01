using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Worker.Transport;

namespace Confluxor.Worker.Inference;

internal static class PersonalSubscriptionTransport
{
    private sealed record Selection(int Version, string LibrarySha256, string RootSha256,
        JsonElement RevocationsSha256, JsonElement RevocationLists);

    /// <summary>Loads the pinned native transport. Each transfer is bounded natively by transferSeconds, the route's
    /// configured timeout, so the managed permit deadline still ends a send first.</summary>
    internal static Func<Uri, string, HttpMessageHandler> Load(string directory, string pin, Uri endpoint, int maximumResponseBytes,
        int transferSeconds, int maximumRequestBytes)
    {
        var (transport, trust, fixedBundle, _, _) = Read(directory, pin, endpoint, connected: false);
        var revocations = fixedBundle!;
        // Refuse at load, not at the first send, when the library cannot apply the configured bound.
        transport.HandlerWithRevocation(uri => uri == endpoint, trust, revocations, maximumResponseBytes, transferSeconds, maximumRequestBytes).Dispose();
        return (request, policy) => request == endpoint && policy == "tls13"
            ? transport.HandlerWithRevocation(uri => uri == endpoint, trust, revocations, maximumResponseBytes, transferSeconds, maximumRequestBytes)
            : throw new InvalidOperationException("The request is outside the selected subscription transport.");
    }

    /// <summary>The same pinned transport, for a sender that gets each open connection from the guard. The handler owns
    /// the connection.</summary>
    [UnsupportedOSPlatform("windows")]
    internal static Func<Socket, Uri, HttpMessageHandler> LoadConnected(string directory, string pin, Uri endpoint, int maximumResponseBytes,
        int transferSeconds, int maximumRequestBytes)
    {
        var prepare = PrepareConnected(directory, pin, endpoint, maximumResponseBytes, transferSeconds, maximumRequestBytes, installer: 0);
        return (connection, request) =>
        {
            try { return prepare()(connection, request); }
            catch
            {
                connection.Dispose();
                throw;
            }
        };
    }

    /// <summary>Validate the installation once. Each invocation captures one call's bundle before asking the guard.</summary>
    [UnsupportedOSPlatform("windows")]
    internal static Func<Func<Socket, Uri, HttpMessageHandler>> PrepareConnected(string directory, string pin, Uri endpoint,
        int maximumResponseBytes, int transferSeconds, int maximumRequestBytes, uint installer)
    {
        var (transport, trust, fixedBundle, folder, issuer) = Read(directory, pin, endpoint, connected: true);
        transport.RequireConnectionSupport();
        if (folder is null)
        {
            transport.HandlerWithRevocation(uri => uri == endpoint, trust, fixedBundle!, maximumResponseBytes, transferSeconds, maximumRequestBytes).Dispose();
            return () => WithBundle(fixedBundle!);
        }

        // No list is required for startup or for answering questions about earlier calls.
        if (transferSeconds is < 1 or > PersonalBuildTechnicalBounds.TransportSeconds ||
            maximumRequestBytes < 1 || maximumRequestBytes > PersonalBuildTechnicalBounds.PermitBytes(PersonalBuildTechnicalBounds.RequestBytes))
            throw new InvalidOperationException("The connected transfer bounds are outside their limits.");
        var lists = new PersonalRevocationLists(folder, issuer, TimeProvider.System, installer);
        return () => WithBundle(lists.Read());

        Func<Socket, Uri, HttpMessageHandler> WithBundle(byte[] revocations) => (connection, request) =>
        {
            if (request == endpoint)
                return transport.HandlerOverConnection(connection, uri => uri == endpoint, trust, revocations, maximumResponseBytes, transferSeconds, maximumRequestBytes);
            connection.Dispose();
            throw new InvalidOperationException("The request is outside the selected subscription transport.");
        };
    }

    private static (HybridCurlTransport Transport, byte[] Trust, byte[]? FixedBundle, string? Folder, byte[] Issuer)
        Read(string directory, string pin, Uri endpoint, bool connected)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowDuplicateProperties = false
        };
        var root = Path.Combine(directory, "transport");
        var selection = JsonSerializer.Deserialize<Selection>(ChatGptOAuthTransport.ReadPinned(
            Path.Combine(root, "selection.json"), pin, 4096), options);
        string? folder = null;
        if (selection is { Version: 2, RevocationsSha256.ValueKind: JsonValueKind.Undefined, RevocationLists.ValueKind: JsonValueKind.String }
            && connected && PostgreSqlMountedCredential.ValidDirectory(selection.RevocationLists.GetString()))
            folder = selection.RevocationLists.GetString();
        else if (selection is not { Version: 1, RevocationLists.ValueKind: JsonValueKind.Undefined, RevocationsSha256.ValueKind: JsonValueKind.String })
            throw new InvalidDataException("Invalid personal subscription transport selection.");
        if (endpoint.Scheme != Uri.UriSchemeHttps ||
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
        var revocations = folder is null ? ChatGptOAuthTransport.ReadPinned(Path.Combine(root, "revocations.pem"),
            selection.RevocationsSha256.GetString(), 8 * 1024 * 1024) : null;
        var transport = HybridCurlTransport.Load(Path.Combine(root, "bridge.dylib"), selection.LibrarySha256);
        transport.RequireRevocationSupport();
        return (transport, trust, revocations, folder, certificate.SubjectName.RawData);
    }
}
