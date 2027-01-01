using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace Confluxor.SenderSetup;

/// <summary>What the sender's files are made from: this installation, the checked proof, and what really is on this Mac.</summary>
internal sealed record SenderFacts(SetupLayout At, SetupRequest Request, uint SenderUserId, string AccountSha256, string LedgerIdentity,
    byte[] ProofKey, string GuardSha256, string SenderSha256, string TlsHelperSha256, string NetworkLimitSha256,
    byte[] DatabaseAuthority, byte[] Library, byte[] Root, DateTimeOffset Now);

/// <summary>
/// The sender's private files, its public route, and the owner's handover files. The setup runs as root and may not
/// load the Worker, so it writes the Worker's formats itself. The order of the names matters, because the Worker compares
/// hashes of the same text. SenderSettingsChecks holds every format against the Worker's own code.
/// </summary>
/// <param name="Private">Files in the sender's own folder, which hold its secrets.</param>
/// <param name="RouteSha256">The route's lasting identity, which the guard signs.</param>
internal sealed record SenderFiles(IReadOnlyList<(string Name, byte[] Contents)> Private, byte[] Route, string RouteSha256,
    string SettingsSha256, string TransportSha256, byte[] HandoffToken, byte[] DatabaseVerifier)
{
    internal const string TransportFolder = "transport", LibraryName = "bridge.dylib", RootName = "root.der";
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Every private file that <see cref="Make"/> can return, so that a stopped setup can be put back.</summary>
    internal static readonly string[] Names = ["native-receiver.json", "configuration.json", "listener.pem", "listener.p12", "listener-password",
        "authorization.der", "permit-authority.pkcs8", "handoff-token.sha256", "database-password", "database-ca.pem"];

    internal static SenderFiles Make(SenderFacts facts)
    {
        var (at, request) = (facts.At, facts.Request);
        var since = DateTimeOffset.FromUnixTimeSeconds(facts.Now.ToUnixTimeSeconds());
        using ECDsa permits = ECDsa.Create(ECCurve.NamedCurves.nistP256), listenerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var authority = permits.ExportSubjectPublicKeyInfo();
        using var listener = Listener(listenerKey, since);
        string listenerPassword = Secret(), listenerSha256 = Hash(listener.RawData), epoch = Guid.NewGuid().ToString("D");
        var token = Encoding.ASCII.GetBytes(Secret());
        var password = Encoding.ASCII.GetBytes(Secret());
        var installation = new { request.Deployment, request.Profile };

        // The owner's agreed limits for one personal Build.
        var configuration = new
        {
            Version = 1, SenderUid = facts.SenderUserId, WorkerUid = request.OwnerUserId,
            Route = new
            {
                Id = request.Provider, Protocol = "chatgpt-responses-preview", request.Model, Authentication = "registered-oauth",
                InputBytes = 4096, OutputTokens = 1024, TimeoutSeconds = 120, Region = Nothing, InstanceRole = Nothing, Funding = Nothing,
                OutputSchema = Nothing, RegistrationDirectory = Nothing,
                SubscriptionInputLimits = new { MaximumWords = 2000, MaximumSerializedBytes = 16384 },
                PersonalBuildBudget = new
                {
                    FinalUtf8Bytes = 65536, WritableExcerptBytes = 16384, RawStreamBytes = 4 * 1024 * 1024, CoordinationSeconds = 150, CatalogueValiditySeconds = 180
                }
            },
            AuthorizationKeySha256 = Hash(authority), InputTokens = 4096, ModelRevision = Nothing, PriceVersion = "included", EffectiveInput = Nothing,
            Tariff = Nothing, SubscriptionCredentialSha256 = Nothing, Counter = Nothing, Sender = Nothing, TransportPolicy = "tls13",
            PermitLedgerDirectory = at.SenderLedger, PermitLedgerIdentity = facts.LedgerIdentity, SubscriptionGrantBindingSha256 = facts.AccountSha256,
            RequireCommittedHandoff = true, PersonalInstallation = installation
        };
        var receiver = Write(new
        {
            Version = 1, Port = request.SenderPort, request.Deployment, QualificationKeySha256 = Nothing, ReviewedRuntimeVersion = Nothing,
            ListenerCertificateSha256 = listenerSha256, MinimumVerifiedAt = since, DatabaseHost = "127.0.0.1", request.DatabasePort,
            Database = "orchestrix", DatabaseUsername = "confluxor_personal_subscription_sender", DatabaseRootSha256 = Hash(facts.DatabaseAuthority),
            AuthorityEpoch = epoch, MacTlsIngressPath = at.TlsHelper, MacTlsIngressSha256 = facts.TlsHelperSha256, MacSocketDirectory = at.SenderSocketFolder,
            PersonalInstallation = installation, QualificationMode = "personal-installed-subscription-catalogue-v1"
        });
        var route = Write(new
        {
            Version = 1, Purpose = "confluxor-personal-sender-route-v1", Installation = installation, AuthorityEpoch = epoch, Port = request.SenderPort,
            QualifiedSince = since, ListenerCertificate = listener.RawData, Sender = configuration, facts.ProofKey, ProofKeySha256 = Hash(facts.ProofKey),
            facts.GuardSha256, facts.SenderSha256, facts.TlsHelperSha256, facts.NetworkLimitSha256, EnrolledReceiverSettingsSha256 = Hash(receiver),
            EnrolledCertificateSha256 = listenerSha256, HandoffTokenSha256 = Hash(token)
        });
        var lasting = Hash(Write(new
        {
            Version = 1, Installation = installation, AuthorityEpoch = epoch, request.Provider, request.Model,
            Recipient = FormattableString.Invariant($"https://localhost:{request.SenderPort}/v1/dedicated-subscription"), PermitAuthoritySha256 = Hash(authority),
            GrantBindingSha256 = facts.AccountSha256, PermitLedgerIdentity = facts.LedgerIdentity, Upstream = SetupFiles.Destination
        }));
        var selection = Write(new
        {
            Version = 2, LibrarySha256 = Hash(facts.Library), RootSha256 = Hash(facts.Root), RevocationLists = at.Lists
        });
        return new(
        [
            ("native-receiver.json", receiver), ("configuration.json", Write(configuration)),
            ("listener.pem", Encoding.ASCII.GetBytes(listener.ExportCertificatePem() + "\n")),
            ("listener.p12", listener.Export(X509ContentType.Pkcs12, listenerPassword)), ("listener-password", Encoding.ASCII.GetBytes(listenerPassword)),
            ("authorization.der", authority), ("permit-authority.pkcs8", permits.ExportPkcs8PrivateKey()), ("handoff-token.sha256", SHA256.HashData(token)),
            // Only the sender gets the password. The owner gets its PostgreSQL verifier.
            ("database-password", password), ("database-ca.pem", facts.DatabaseAuthority),
            ($"{TransportFolder}/{LibraryName}", facts.Library), ($"{TransportFolder}/{RootName}", facts.Root),
            ($"{TransportFolder}/selection.json", selection)
        ], route, lasting, Hash(receiver), Hash(selection), token, Encoding.ASCII.GetBytes(CreateVerifier(password, RandomNumberGenerator.GetBytes(16))));
    }

    internal static string CreateVerifier(byte[] password, byte[] salt)
    {
        var salted = Rfc2898DeriveBytes.Pbkdf2(password, salt, 4096, HashAlgorithmName.SHA256, 32);
        try
        {
            var storedKey = SHA256.HashData(HMACSHA256.HashData(salted, "Client Key"u8));
            var serverKey = HMACSHA256.HashData(salted, "Server Key"u8);
            return $"SCRAM-SHA-256$4096:{Convert.ToBase64String(salt)}${Convert.ToBase64String(storedKey)}:{Convert.ToBase64String(serverKey)}";
        }
        finally { CryptographicOperations.ZeroMemory(salted); }
    }

    /// <summary>Only the certificate itself, so that a key in the same file is never copied. Null when it cannot sign the database's.</summary>
    internal static byte[]? DatabaseAuthority(ReadOnlySpan<byte> file, DateTimeOffset now)
    {
        try
        {
            using var certificate = X509Certificate2.CreateFromPem(Encoding.UTF8.GetString(file));
            return certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(limits => limits.CertificateAuthority) &&
                certificate.NotBefore.ToUniversalTime() <= now.UtcDateTime && now.UtcDateTime < certificate.NotAfter.ToUniversalTime()
                ? Encoding.ASCII.GetBytes(certificate.ExportCertificatePem() + "\n") : null;
        }
        catch (CryptographicException) { return null; }
    }

    internal static string Hash(ReadOnlySpan<byte> contents) => Convert.ToHexString(SHA256.HashData(contents));

    private static readonly string? Nothing = null; // The Worker's text names these as null.
    private static byte[] Write<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Json);
    private static string Secret() => RandomNumberGenerator.GetHexString(64, lowercase: true); // 256 random bits

    private static X509Certificate2 Listener(ECDsa key, DateTimeOffset now)
    {
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false)); // TLS server
        return request.CreateSelfSigned(now.AddDays(-1), now.AddDays(365));
    }
}
