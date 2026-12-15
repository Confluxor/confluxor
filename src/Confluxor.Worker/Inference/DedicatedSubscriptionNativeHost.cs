using System.Net;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Worker.Management;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Win32.SafeHandles;

namespace Confluxor.Worker.Inference;

[UnsupportedOSPlatform("windows")]
internal static class DedicatedSubscriptionNativeHost
{
    internal sealed record Settings(int Version, int Port, Guid Deployment, string QualificationKeySha256,
        string ReviewedRuntimeVersion, string ListenerCertificateSha256, DateTimeOffset MinimumVerifiedAt,
        string DatabaseHost, int DatabasePort, string Database, string DatabaseUsername, string DatabaseRootSha256,
        Guid AuthorityEpoch);

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static async Task<int> RunAsync(string directory, bool checkOnly)
    {
        if (OperatingSystem.IsMacOS())
        {
            Console.Error.WriteLine("Native TLS 1.3 server transport is unavailable on this .NET macOS backend.");
            return 2;
        }

        try
        {
            using var state = new Selection(directory, TimeProvider.System);
            var gateway = state.LoadQualification();
            state.RequirePrivateFiles(gateway);
            if (checkOnly)
            {
                Console.WriteLine("Dedicated subscription receiver local configuration verified.");
                return 0;
            }

            byte[] secret = DedicatedProviderSender.Read(state.DirectoryHandle, "database-password", 1024);
            PostgreSqlSenderDispatchAuthority database;
            try { database = new(state.DatabaseOptions, StrictUtf8.GetString(secret)); }
            finally { CryptographicOperations.ZeroMemory(secret); }

            await using (database)
            {
                await using var listener = Build(state, database);
                await listener.RunAsync();
            }
            return 0;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException or
            JsonException or InvalidOperationException or ArgumentException or CryptographicException or PostgreSqlPersistenceException)
        {
            Console.Error.WriteLine("Dedicated subscription receiver refused native configuration or startup.");
            return 1;
        }
    }

    internal static WebApplication Build(Selection state, ISenderDispatchAuthority authority)
    {
        if (OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("Native TLS 1.3 server transport is unavailable on this .NET macOS backend.");
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection();
        builder.Logging.ClearProviders();
        builder.Host.UseConsoleLifetime();
        builder.WebHost.UseKestrel().PreferHostingUrls(false);
        builder.Services.AddRouting();
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(35));
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Configure(new ConfigurationBuilder().Build(), reloadOnChange: false);
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = DedicatedSubscriptionHandoff.MaximumPermitBytes;
            options.Limits.MaxRequestHeadersTotalSize = 8192;
            options.Limits.MaxRequestLineSize = 2048;
            options.Limits.MaxConcurrentConnections = 16;
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
            options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(10);
            options.Listen(IPAddress.Loopback, state.Configuration.Port, listen =>
            {
                listen.Protocols = HttpProtocols.Http1;
                listen.UseHttps(https =>
                {
                    https.ServerCertificate = state.Certificate;
                    https.SslProtocols = SslProtocols.Tls13;
                    https.OnAuthenticate = (_, ssl) => ssl.AllowTlsResume = false;
                });
            });
        });

        var app = builder.Build();
        app.MapPost(DedicatedSubscriptionHandoff.Path, (Func<HttpContext, Task<IResult>>)ReceiveAsync);
        return app;

        async Task<IResult> ReceiveAsync(HttpContext context)
        {
            if (!context.Request.IsHttps || !IPAddress.Loopback.Equals(context.Connection.RemoteIpAddress) ||
                context.Request.Host.Value != state.Endpoint.Authority || context.Request.QueryString.HasValue)
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            try
            {
                var gateway = state.LoadQualification();
                var receiver = new DedicatedSubscriptionAuthority(state.Directory, gateway, state.Configuration.Deployment, authority);
                return await receiver.HandleAsync(context);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException or
                JsonException or InvalidOperationException or ArgumentException or CryptographicException)
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }
    }

    internal sealed class Selection : IDisposable
    {
        internal string Directory { get; }
        internal SafeFileHandle DirectoryHandle { get; }
        internal Settings Configuration { get; }
        internal X509Certificate2 Certificate { get; }
        internal Uri Endpoint { get; }
        internal PostgreSqlSenderAuthorityOptions DatabaseOptions => new(Configuration.DatabaseHost, Configuration.DatabasePort,
            Configuration.Database, Configuration.DatabaseUsername, Path.Combine(Directory, "database-ca.pem"),
            Configuration.DatabaseRootSha256, Configuration.AuthorityEpoch);

        private readonly TimeProvider clock;
        private readonly string settingsDigest;
        private readonly byte[] qualificationKey;
        private readonly object gate = new();
        private DateTimeOffset latestVerified;
        private string? latestDigest;

        internal Selection(string directory, TimeProvider clock)
        {
            this.clock = clock;
            Directory = directory;
            DirectoryHandle = PosixPrivateStorage.OpenDirectory(directory);
            try
            {
                PosixPrivateStorage.RequireExclusiveAcl(DirectoryHandle);
                var settings = DedicatedProviderSender.Read(DirectoryHandle, "native-receiver.json", 8192);
                settingsDigest = DedicatedProviderSender.Digest(settings);
                Configuration = JsonSerializer.Deserialize<Settings>(settings, QualifiedGateway.Json) ?? throw Refused();
                if (Configuration.Version != 1 || Configuration.Port is < 1024 or > 65535 || Configuration.Deployment == Guid.Empty ||
                    Configuration.AuthorityEpoch == Guid.Empty || !QualifiedGateway.ValidDigest(Configuration.QualificationKeySha256) ||
                    !QualifiedGateway.ValidDigest(Configuration.ReviewedRuntimeVersion) ||
                    !QualifiedGateway.ValidDigest(Configuration.ListenerCertificateSha256) ||
                    !QualifiedGateway.ValidDigest(Configuration.DatabaseRootSha256) ||
                    Configuration.DatabasePort is < 1 or > 65535 || Configuration.MinimumVerifiedAt == default ||
                    Configuration.MinimumVerifiedAt > clock.GetUtcNow() ||
                    Uri.CheckHostName(Configuration.DatabaseHost) == UriHostNameType.Unknown ||
                    !DatabaseName(Configuration.Database) || !DatabaseName(Configuration.DatabaseUsername))
                    throw Refused();
                latestVerified = Configuration.MinimumVerifiedAt;
                Endpoint = new Uri($"https://127.0.0.1:{Configuration.Port}{DedicatedSubscriptionHandoff.Path}");
                qualificationKey = DedicatedProviderSender.Read(DirectoryHandle, "qualification.der", 4096);
                if (DedicatedProviderSender.Digest(qualificationKey) != Configuration.QualificationKeySha256)
                    throw Refused();
                Certificate = LoadListenerCertificate();
            }
            catch { DirectoryHandle.Dispose(); throw; }
        }

        internal QualifiedGateway LoadQualification()
        {
            lock (gate)
            {
                if (!CurrentDirectory())
                    throw Refused();
                byte[] encoded = DedicatedProviderSender.Read(DirectoryHandle, "qualification.json", 32768);
                string digest = DedicatedProviderSender.Digest(encoded);
                var gateway = QualifiedGateway.Load(encoded, qualificationKey, clock, () => CurrentEpoch(digest));
                if (gateway.Evidence.DedicatedSubscription is not { } sender || gateway.Endpoint != Endpoint ||
                    gateway.Evidence.TransportPolicy != "tls13" || gateway.ReviewedRuntimeVersion != Configuration.ReviewedRuntimeVersion ||
                    gateway.Evidence.CertificateSha256 != Configuration.ListenerCertificateSha256 ||
                    gateway.VerifiedAt < latestVerified || gateway.VerifiedAt == latestVerified && latestDigest is not null &&
                    latestDigest != gateway.EvidenceDigest)
                    throw Refused();

                byte[] configurationBytes = DedicatedProviderSender.Read(DirectoryHandle, "configuration.json", 16384);
                var configuration = JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(configurationBytes, QualifiedGateway.Json);
                if (DedicatedProviderSender.Digest(configurationBytes) != sender.ConfigurationSha256 ||
                    configuration is not { RequireCommittedHandoff: true, SubscriptionGrantBindingSha256: { } account, PermitLedgerDirectory: { } ledgerPath } ||
                    !QualifiedGateway.ValidDigest(account) ||
                    configuration.SenderUid != PosixPrivateStorage.User || configuration.SenderUid == 0 ||
                    configuration.WorkerUid == 0 || configuration.SenderUid == configuration.WorkerUid ||
                    configuration.Route != gateway.DedicatedSubscriptionRoute ||
                    configuration.AuthorizationKeySha256 != sender.AuthorityKeySha256 ||
                    configuration.PriceVersion != gateway.PriceVersion || configuration.InputTokens != gateway.InputTokens ||
                    configuration.TransportPolicy != gateway.Evidence.TransportPolicy)
                    throw Refused();

                using var ledger = PosixPrivateStorage.OpenDirectory(ledgerPath);
                PosixPrivateStorage.RequireExclusiveAcl(ledger);
                if (PosixPrivateStorage.Identity(ledger) != configuration.PermitLedgerIdentity ||
                    PosixPrivateStorage.Identity(ledger) == PosixPrivateStorage.Identity(DirectoryHandle))
                    throw Refused();

                latestVerified = gateway.VerifiedAt;
                latestDigest = gateway.EvidenceDigest;
                return gateway;
            }
        }

        internal void RequirePrivateFiles(QualifiedGateway gateway)
        {
            var sender = gateway.Evidence.DedicatedSubscription ?? throw Refused();
            if (DedicatedProviderSender.Read(DirectoryHandle, "handoff-token.sha256", 32).Length != 32 ||
                DedicatedProviderSender.Digest(DedicatedProviderSender.Read(DirectoryHandle, "authorization.der", 4096)) !=
                sender.AuthorityKeySha256)
                throw Refused();
            byte[] key = DedicatedProviderSender.Read(DirectoryHandle, "permit-authority.pkcs8", 4096);
            try
            {
                using var signer = ECDsa.Create();
                signer.ImportPkcs8PrivateKey(key, out var used);
                if (used != key.Length || signer.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7" ||
                    DedicatedProviderSender.Digest(signer.ExportSubjectPublicKeyInfo()) != sender.AuthorityKeySha256)
                    throw Refused();
            }
            finally { CryptographicOperations.ZeroMemory(key); }

            using var password = PosixPrivateStorage.OpenReceipt(DirectoryHandle, "database-password") ?? throw Refused();
            PosixPrivateStorage.RequireExclusiveAcl(password);
            byte[] root = DedicatedProviderSender.Read(DirectoryHandle, "database-ca.pem", 16384);
            if (RandomAccess.GetLength(password) is < 1 or > 1024 ||
                DedicatedProviderSender.Digest(root) != Configuration.DatabaseRootSha256)
                throw Refused();
            using var certificate = X509Certificate2.CreateFromPem(StrictUtf8.GetString(root));
            if (!certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(x => x.CertificateAuthority))
                throw Refused();
        }

        private bool CurrentEpoch(string digest)
        {
            try
            {
                return CurrentDirectory() &&
                    DedicatedProviderSender.Digest(DedicatedProviderSender.Read(DirectoryHandle, "qualification.json", 32768)) == digest &&
                    Certificate.NotAfter.ToUniversalTime() > clock.GetUtcNow().UtcDateTime;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException)
            { return false; }
        }

        private bool CurrentDirectory()
        {
            using var selected = PosixPrivateStorage.OpenDirectory(Directory);
            PosixPrivateStorage.RequireExclusiveAcl(selected);
            return PosixPrivateStorage.Identity(selected) == PosixPrivateStorage.Identity(DirectoryHandle) &&
                DedicatedProviderSender.Digest(DedicatedProviderSender.Read(selected, "native-receiver.json", 8192)) == settingsDigest;
        }

        private X509Certificate2 LoadListenerCertificate()
        {
            var pem = StrictUtf8.GetString(DedicatedProviderSender.Read(DirectoryHandle, "listener.pem", 32768));
            byte[] key = DedicatedProviderSender.Read(DirectoryHandle, "listener.key", 16384);
            var chars = new char[key.Length];
            try
            {
                int count = StrictUtf8.GetChars(key, chars);
                var certificate = X509Certificate2.CreateFromPem(pem, chars.AsSpan(0, count));
                if (certificate.HasPrivateKey && certificate.MatchesHostname(Endpoint.Host, allowWildcards: false, allowCommonName: false) &&
                    DedicatedProviderSender.Digest(certificate.RawData) == Configuration.ListenerCertificateSha256 &&
                    certificate.NotBefore.ToUniversalTime() <= clock.GetUtcNow().UtcDateTime &&
                    certificate.NotAfter.ToUniversalTime() > clock.GetUtcNow().UtcDateTime)
                    return certificate;
                certificate.Dispose();
                throw Refused();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
                Array.Clear(chars);
            }
        }

        private static bool DatabaseName(string? value) => value is { Length: > 0 and <= 63 } &&
            char.IsAsciiLetterLower(value[0]) && value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');

        public void Dispose()
        {
            Certificate.Dispose();
            DirectoryHandle.Dispose();
        }
    }

    private static InvalidDataException Refused() => new("Native dedicated subscription receiver activation is unavailable.");
}
