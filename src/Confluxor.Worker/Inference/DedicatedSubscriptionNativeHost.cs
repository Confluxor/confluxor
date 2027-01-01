using Confluxor.Core;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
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
    internal sealed record Settings(int Version, int Port, Guid Deployment, string? QualificationKeySha256,
        string? ReviewedRuntimeVersion, string ListenerCertificateSha256, DateTimeOffset MinimumVerifiedAt,
        string DatabaseHost, int DatabasePort, string Database, string DatabaseUsername, string DatabaseRootSha256,
        Guid AuthorityEpoch, string? MacTlsIngressPath = null, string? MacTlsIngressSha256 = null,
        string? MacSocketDirectory = null)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public Guid? MeteredWorkspace { get; init; }

        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public PersonalSenderInstallation? PersonalInstallation { get; init; }

        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? QualificationMode { get; init; }
    }

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static async Task<int> RunAsync(string directory, bool checkOnly, bool metered = false,
        string? personalSettingsPin = null, string? subscriptionTransportPin = null,
        AcceptedAuthorRecovery? consumedAuthor = null, bool recoveryCheck = false)
    {
        try
        {
            if (recoveryCheck && (!checkOnly || metered || consumedAuthor is not null))
                throw new InvalidDataException("Recovery checks apply only to closed personal subscription startup.");
            using var state = new Selection(directory, TimeProvider.System, metered, personalSettingsPin);
            // A serving sender may outlive its grant: each send re-reads the qualification strictly.
            var gateway = state.LoadQualification(allowExpiredCatalogue: !checkOnly || recoveryCheck,
                localRecovery: !metered && (!checkOnly || recoveryCheck));
            state.RequirePrivateFiles(gateway);
            Func<Uri, string, HttpMessageHandler>? subscriptionTransport = null;
            if (subscriptionTransportPin is not null)
            {
                if (metered || state.Configuration.PersonalInstallation is null ||
                    !gateway.InstallationCatalogueQualification || !gateway.UsesPersonalSubscription)
                    throw new InvalidDataException("Explicit subscription transport requires a personal registered receiver.");
                subscriptionTransport = PersonalSubscriptionTransport.Load(directory, subscriptionTransportPin,
                    gateway.DedicatedSubscriptionRoute.Endpoint, gateway.DedicatedSubscriptionRoute.MaximumResponseStreamBytes,
                    gateway.DedicatedSubscriptionRoute.TimeoutSeconds,
                    gateway.PersonalBuildBudget is not null && gateway.LocalSubscriptionLimits is { } limits
                        ? limits.MaximumSerializedBytes : Transport.HybridCurlTransport.DefaultMaximumRequest);
            }
            if (checkOnly)
            {
                if (consumedAuthor is not null && !gateway.ConfirmsConsumedAuthorPermit(consumedAuthor))
                    throw new InvalidDataException("The selected author permit is unavailable.");
                Console.WriteLine("Dedicated subscription receiver local configuration verified.");
                if (gateway.InstallationCatalogueQualification)
                    Console.WriteLine($"Personal subscription authority {gateway.Route.ProviderId} {gateway.EvidenceDigest} {state.Configuration.AuthorityEpoch:D}");
                return 0;
            }

            byte[] secret = DedicatedProviderSender.Read(state.DirectoryHandle, "database-password", 1024);
            try
            {
                if (metered)
                {
                    var options = new PostgreSqlMeteredSenderAuthorityOptions(state.Configuration.DatabaseHost,
                        state.Configuration.DatabasePort, state.Configuration.Database, state.Configuration.DatabaseUsername,
                        Path.Combine(state.Directory, "database-ca.pem"), state.Configuration.DatabaseRootSha256,
                        state.Configuration.AuthorityEpoch, state.Configuration.Deployment, state.Configuration.MeteredWorkspace!.Value,
                        gateway.EvidenceDigest, gateway.EvidenceDigest);
                    await using var authority = new PostgreSqlMeteredSenderDispatchAuthority(options, StrictUtf8.GetString(secret));
                    CryptographicOperations.ZeroMemory(secret);
                    await using var listener = BuildMetered(state, authority.BeginAsync);
                    await RunListenerAsync(state, listener);
                }
                else
                {
                    await using var authority = new PostgreSqlSenderDispatchAuthority(state.DatabaseOptions, StrictUtf8.GetString(secret))
                    {
                        Refused = DedicatedSubscriptionAuthority.ReportDatabaseRefusal
                    };
                    CryptographicOperations.ZeroMemory(secret);
                    await using var listener = Build(state, authority, subscriptionTransport, pinnedPersonalTransport: subscriptionTransport is not null);
                    await RunListenerAsync(state, listener);
                }
            }
            finally { CryptographicOperations.ZeroMemory(secret); }
            return 0;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException or
            JsonException or InvalidOperationException or ArgumentException or CryptographicException or PostgreSqlPersistenceException or
            OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine("Dedicated subscription receiver refused native configuration or startup.");
            return 1;
        }
    }

    /// <summary>Checks or runs a personal sender under its own account, which works with the guard. Every setting comes
    /// from the installer's files or is pinned by the caller.</summary>
    internal static async Task<int> RunGuardedAsync(string servicePath, string routePath, string settingsPin, string transportPin,
        bool checkOnly, uint installer = 0)
    {
        try
        {
            var start = PersonalSenderStart.Load(servicePath, routePath, TimeProvider.System, installer);
            using var state = new Selection(start.Service.SenderDirectory, TimeProvider.System, personalSettingsPin: settingsPin, guarded: start);
            var gateway = state.LoadQualification(allowExpiredCatalogue: true, localRecovery: true);
            state.RequirePrivateFiles(gateway);
            var route = gateway.DedicatedSubscriptionRoute;
            var transport = PersonalSubscriptionTransport.PrepareConnected(state.Directory, transportPin, route.Endpoint,
                route.MaximumResponseStreamBytes, route.TimeoutSeconds, gateway.LocalSubscriptionLimits!.MaximumSerializedBytes, installer);
            if (checkOnly)
            {
                Console.WriteLine("Personal sender under its own account: local configuration verified.");
                return 0;
            }

            byte[] secret = DedicatedProviderSender.Read(state.DirectoryHandle, "database-password", 1024);
            try
            {
                await using var authority = new PostgreSqlSenderDispatchAuthority(state.DatabaseOptions, StrictUtf8.GetString(secret))
                {
                    Refused = DedicatedSubscriptionAuthority.ReportDatabaseRefusal
                };
                CryptographicOperations.ZeroMemory(secret);
                await using var listener = Build(state, authority, start, start.Guard(transport));
                await RunListenerAsync(state, listener);
            }
            finally { CryptographicOperations.ZeroMemory(secret); }
            return 0;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException or
            JsonException or InvalidOperationException or ArgumentException or CryptographicException or PostgreSqlPersistenceException or
            OperationCanceledException or System.ComponentModel.Win32Exception or DllNotFoundException or EntryPointNotFoundException or
            BadImageFormatException)
        {
            Console.Error.WriteLine("The personal sender under its own account refused its configuration or startup.");
            return 1;
        }
    }

    internal static WebApplication Build(Selection state, ISenderDispatchAuthority authority, PersonalSenderStart start,
        PersonalGuardedRoute guarded) =>
        BuildListener(state, (gateway, context) => new DedicatedSubscriptionAuthority(state.Directory, gateway,
            state.Configuration.Deployment, authority)
            { PersonalInstallation = state.Configuration.PersonalInstallation, PinnedPersonalTransport = true,
                Guarded = guarded, Proofs = start.Proofs }.HandleAsync(context));

    internal static WebApplication Build(Selection state, ISenderDispatchAuthority authority) =>
        Build(state, authority, fixtureTransport: null);

    internal static WebApplication Build(Selection state, ISenderDispatchAuthority authority,
        Func<Uri, string, HttpMessageHandler>? fixtureTransport, bool pinnedPersonalTransport = false) =>
        BuildListener(state, (gateway, context) => new DedicatedSubscriptionAuthority(state.Directory, gateway,
            state.Configuration.Deployment, authority)
            { FixtureTransport = fixtureTransport, PersonalInstallation = state.Configuration.PersonalInstallation,
                PinnedPersonalTransport = pinnedPersonalTransport }.HandleAsync(context));

    internal static WebApplication BuildMetered(Selection state, DedicatedMeteredAuthority.BeginDispatch authority,
        Func<Uri, string, HttpMessageHandler>? fixtureTransport = null) =>
        BuildListener(state, (gateway, context) => new DedicatedMeteredAuthority(state.Directory, gateway, authority)
            { FixtureTransport = fixtureTransport, PersonalInstallation = state.Configuration.PersonalInstallation }.HandleAsync(context));

    private static WebApplication BuildListener(Selection state, Func<QualifiedGateway, HttpContext, Task<IResult>> receive)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection();
        builder.Logging.ClearProviders();
        builder.Host.UseConsoleLifetime();
        builder.WebHost.UseKestrel().PreferHostingUrls(false);
        builder.Services.AddRouting();
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout =
            state.LoadQualification(allowExpiredCatalogue: true, localRecovery: state.Configuration.MeteredWorkspace is null).ProviderDuration +
            PersonalBuildTechnicalBounds.SenderProcessOverhead);
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Configure(new ConfigurationBuilder().Build(), reloadOnChange: false);
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = state.Configuration.MeteredWorkspace is null
                ? PersonalBuildTechnicalBounds.PermitBytes(PersonalBuildTechnicalBounds.RequestBytes)
                : DedicatedSubscriptionHandoff.MaximumPermitBytes;
            options.Limits.MaxRequestHeadersTotalSize = 8192;
            options.Limits.MaxRequestLineSize = 2048;
            options.Limits.MaxConcurrentConnections = 16;
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
            options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(10);
            if (state.MacSocket is { } socket)
                options.ListenUnixSocket(socket, listen => listen.Protocols = HttpProtocols.Http1);
            else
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
        app.MapPost(state.Endpoint.AbsolutePath, (Func<HttpContext, Task<IResult>>)ReceiveAsync);
        return app;

        async Task<IResult> ReceiveAsync(HttpContext context)
        {
            if (context.Request.Host.Value != state.Endpoint.Authority || context.Request.QueryString.HasValue)
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (state.MacSocket is not null)
            {
                // This application binds only the selected private Unix socket in this profile.
                // No header or TCP endpoint can assert the native TLS hop.
                if (context.Connection.RemoteIpAddress is not null || context.Connection.LocalIpAddress is not null)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                context.Request.Scheme = "https";
            }
            else if (!context.Request.IsHttps || !IPAddress.Loopback.Equals(context.Connection.RemoteIpAddress))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            try
            {
                var outcomeRead = state.Configuration.MeteredWorkspace is null &&
                    DedicatedSubscriptionHandoff.IsOutcomeRead(context.Request.ContentType);
                var gateway = state.LoadQualification(allowExpiredCatalogue: outcomeRead, localRecovery: outcomeRead);
                return await receive(gateway, context);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException or
                JsonException or InvalidOperationException or ArgumentException or CryptographicException)
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }
    }

    private static async Task RunListenerAsync(Selection state, WebApplication listener)
    {
        if (state.MacSocket is not { } socket)
        {
            await listener.RunAsync();
            return;
        }

        state.RequireUnusedSocket();
        await listener.StartAsync();
        using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(7));
        using var frontend = await StartMacIngressAsync(state, socket, startup.Token);
        try
        {
            var shutdown = listener.WaitForShutdownAsync();
            var exited = frontend.WaitForExitAsync();
            if (await Task.WhenAny(shutdown, exited) == exited && !shutdown.IsCompleted)
                throw new IOException("The native TLS ingress stopped.");
            await shutdown;
        }
        finally
        {
            if (!frontend.HasExited) frontend.Kill();
        }
    }

    internal static async Task<Process> StartMacIngressAsync(Selection state, string socket, CancellationToken token,
        TimeSpan? providerDuration = null)
    {
        const int compatibilityConnectionSeconds = 40;
        const int connectionOverheadSeconds = 10;
        var executable = state.VerifyMacIngress();
        var duration = providerDuration ?? state.LoadQualification(allowExpiredCatalogue: true,
            localRecovery: state.Configuration.MeteredWorkspace is null).ProviderDuration;
        if (duration <= TimeSpan.Zero || duration > TimeSpan.FromSeconds(PersonalBuildTechnicalBounds.TransportSeconds))
            throw Refused();
        var connectionSeconds = (int)Math.Ceiling(duration.TotalSeconds) + connectionOverheadSeconds;
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = state.Directory, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true
        };
        start.Environment.Clear();
        start.ArgumentList.Add(state.Configuration.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add(socket);
        start.ArgumentList.Add(state.Configuration.ListenerCertificateSha256);
        if (connectionSeconds > compatibilityConnectionSeconds)
            start.ArgumentList.Add(connectionSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var process = Process.Start(start) ?? throw Refused();
        try
        {
            byte[] identity = DedicatedProviderSender.Read(state.DirectoryHandle, "listener.p12", 32768);
            try
            {
                byte[] password = DedicatedProviderSender.Read(state.DirectoryHandle, "listener-password", 256);
                try
                {
                    var lengths = new byte[2 * sizeof(int)];
                    BinaryPrimitives.WriteInt32BigEndian(lengths, identity.Length);
                    BinaryPrimitives.WriteInt32BigEndian(lengths.AsSpan(sizeof(int)), password.Length);
                    await process.StandardInput.BaseStream.WriteAsync(lengths, token);
                    await process.StandardInput.BaseStream.WriteAsync(identity, token);
                    await process.StandardInput.BaseStream.WriteAsync(password, token);
                    await process.StandardInput.BaseStream.FlushAsync(token);
                    process.StandardInput.Close();
                }
                finally { CryptographicOperations.ZeroMemory(password); }
            }
            finally { CryptographicOperations.ZeroMemory(identity); }
            if (await process.StandardOutput.ReadLineAsync(token) != "READY")
                throw Refused();
            return process;
        }
        catch
        {
            if (!process.HasExited) process.Kill();
            process.Dispose();
            throw;
        }
    }

    internal static string VerifyMacIngressFile(string executable, string digest)
    {
        if (PosixPrivateStorage.VerifyTool(executable) != executable)
            throw Refused();
        using var input = PosixPrivateStorage.OpenDeploymentFile(executable);
        if (input.Length is < 1 or > 16 * 1024 * 1024 ||
            Convert.ToHexString(SHA256.HashData(input)) != digest)
            throw Refused();
        return executable;
    }

    internal sealed class Selection : IDisposable
    {
        internal string Directory { get; }
        internal SafeFileHandle DirectoryHandle { get; }
        internal Settings Configuration { get; }
        internal X509Certificate2 Certificate { get; }
        internal Uri Endpoint { get; }
        internal string? MacSocket { get; }
        private readonly SafeFileHandle? socketDirectory;
        internal PostgreSqlSenderAuthorityOptions DatabaseOptions => new(Configuration.DatabaseHost, Configuration.DatabasePort,
            Configuration.Database, Configuration.DatabaseUsername, Path.Combine(Directory, "database-ca.pem"),
            Configuration.DatabaseRootSha256, Configuration.AuthorityEpoch);

        private readonly TimeProvider clock;
        private readonly PersonalSenderStart? guarded;
        private readonly string settingsDigest;
        private readonly byte[]? qualificationKey;
        private readonly object gate = new();
        private DateTimeOffset latestVerified;
        private string? latestDigest;

        internal Selection(string directory, TimeProvider clock, bool metered = false, string? personalSettingsPin = null,
            PersonalSenderStart? guarded = null)
        {
            this.clock = clock;
            this.guarded = guarded;
            Directory = directory;
            DirectoryHandle = PosixPrivateStorage.OpenDirectory(directory);
            try
            {
                PosixPrivateStorage.RequireExclusiveAcl(DirectoryHandle);
                var settings = DedicatedProviderSender.Read(DirectoryHandle, "native-receiver.json", 8192);
                settingsDigest = DedicatedProviderSender.Digest(settings);
                Configuration = JsonSerializer.Deserialize<Settings>(settings, QualifiedGateway.Json) ?? throw Refused();
                if ((Configuration.PersonalInstallation is null ? personalSettingsPin is not null :
                        personalSettingsPin is null || !string.Equals(settingsDigest, personalSettingsPin, StringComparison.OrdinalIgnoreCase)) ||
                    Configuration.Version != (metered ? 2 : 1) ||
                    (metered ? Configuration.MeteredWorkspace is not { } workspace || workspace == Guid.Empty
                        : Configuration.MeteredWorkspace is not null) || Configuration.Port is < 1024 or > 65535 || Configuration.Deployment == Guid.Empty ||
                    Configuration.AuthorityEpoch == Guid.Empty ||
                    Configuration.PersonalInstallation is { } personal &&
                        (personal.Deployment != Configuration.Deployment || Configuration.DatabaseHost is not ("localhost" or "127.0.0.1")) ||
                    !ValidQualificationMode(metered) ||
                    !QualifiedGateway.ValidDigest(Configuration.ListenerCertificateSha256) ||
                    !QualifiedGateway.ValidDigest(Configuration.DatabaseRootSha256) ||
                    Configuration.DatabasePort is < 1 or > 65535 || Configuration.MinimumVerifiedAt == default ||
                    Configuration.MinimumVerifiedAt > clock.GetUtcNow() ||
                    Uri.CheckHostName(Configuration.DatabaseHost) == UriHostNameType.Unknown ||
                    !DatabaseName(Configuration.Database) || !DatabaseName(Configuration.DatabaseUsername))
                    throw Refused();
                latestVerified = Configuration.MinimumVerifiedAt;
                var path = metered ? DedicatedMeteredHandoff.Path : DedicatedSubscriptionHandoff.Path;
                Endpoint = new Uri($"https://localhost:{Configuration.Port}{path}");
                if (Configuration.QualificationMode is null)
                {
                    qualificationKey = DedicatedProviderSender.Read(DirectoryHandle, "qualification.der", 4096);
                    if (DedicatedProviderSender.Digest(qualificationKey) != Configuration.QualificationKeySha256)
                        throw Refused();
                }
                if (OperatingSystem.IsMacOS())
                {
                    var socketRoot = Configuration.MacSocketDirectory ?? throw Refused();
                    if (!OperatingSystem.IsMacOSVersionAtLeast(15) || !QualifiedGateway.ValidDigest(Configuration.MacTlsIngressSha256) ||
                        Configuration.MacTlsIngressPath is null)
                        throw Refused();
                    socketDirectory = PosixPrivateStorage.OpenDirectory(socketRoot);
                    PosixPrivateStorage.RequireExclusiveAcl(socketDirectory);
                    MacSocket = Path.Combine(socketRoot, "receiver.sock");
                    if (StrictUtf8.GetByteCount(MacSocket) >= 104 ||
                        PosixPrivateStorage.Identity(socketDirectory) == PosixPrivateStorage.Identity(DirectoryHandle))
                        throw Refused();
                }
                else if (Configuration.MacSocketDirectory is not null || Configuration.MacTlsIngressPath is not null ||
                    Configuration.MacTlsIngressSha256 is not null)
                    throw Refused();
                Certificate = LoadListenerCertificate();
            }
            catch { socketDirectory?.Dispose(); DirectoryHandle.Dispose(); throw; }
        }

        private bool ValidQualificationMode(bool metered) => Configuration.QualificationMode switch
        {
            null => QualifiedGateway.ValidDigest(Configuration.QualificationKeySha256) &&
                QualifiedGateway.ValidDigest(Configuration.ReviewedRuntimeVersion),
            PersonalSubscriptionQualification.EvidenceKind => !metered && OperatingSystem.IsMacOS() &&
                Configuration.PersonalInstallation is not null && Configuration.QualificationKeySha256 is null &&
                Configuration.ReviewedRuntimeVersion is null,
            _ => false
        };

        private QualifiedGateway ReadGateway(bool allowExpiredCatalogue, bool localRecovery)
        {
            // The guard's proofs replace the catalogue file. Without a current proof the route refuses every call.
            if (guarded is not null) return guarded.Proofs.Open(guarded.Route.StableRoute, null);
            if (Configuration.QualificationMode == PersonalSubscriptionQualification.EvidenceKind &&
                Configuration.PersonalInstallation is { } installation)
            {
                var verified = PersonalSubscriptionQualification.Read(Directory, settingsDigest, installation, clock,
                    clock.GetUtcNow(), allowExpiredCatalogue, localRecovery);
                return QualifiedGateway.FromPersonalCatalogue(verified, clock, CurrentPersonalEpoch);

                bool CurrentPersonalEpoch()
                {
                    try
                    {
                        return CurrentDirectory() && Certificate.NotAfter.ToUniversalTime() > clock.GetUtcNow().UtcDateTime &&
                            PersonalSubscriptionQualification.Read(Directory, settingsDigest, installation, clock,
                                verified.Evidence.ExpiresUtc).EpochSha256 == verified.EpochSha256;
                    }
                    catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
                    { return false; }
                }
            }

            byte[] encoded = DedicatedProviderSender.Read(DirectoryHandle, "qualification.json", 32768);
            string digest = DedicatedProviderSender.Digest(encoded);
            return QualifiedGateway.Load(encoded, qualificationKey ?? throw Refused(), clock, () => CurrentEpoch(digest),
                personalReceiver: Configuration.PersonalInstallation is not null && Configuration.MeteredWorkspace is null);
        }

        internal QualifiedGateway LoadQualification(bool allowExpiredCatalogue = false, bool localRecovery = false)
        {
            lock (gate)
            {
                if (!CurrentDirectory())
                    throw Refused();
                var gateway = ReadGateway(allowExpiredCatalogue, localRecovery);
                var subscription = gateway.Evidence.DedicatedSubscription;
                var metered = gateway.Evidence.DedicatedMetered;
                var senderDigest = Configuration.MeteredWorkspace is null ? subscription?.ConfigurationSha256 : metered?.ConfigurationSha256;
                var authorityDigest = Configuration.MeteredWorkspace is null ? subscription?.AuthorityKeySha256 : metered?.AuthorityKeySha256;
                // A proof ends, and its route then has no newer observation. The installed start time stays the same.
                var verifiedAt = guarded is null ? gateway.VerifiedAt : gateway.QuoteValidFrom;
                if (senderDigest is null || authorityDigest is null || gateway.Endpoint != Endpoint ||
                    guarded is not null && (guarded.Route.AuthorityEpoch != Configuration.AuthorityEpoch ||
                        guarded.Route.TlsHelperSha256 != Configuration.MacTlsIngressSha256) ||
                    gateway.Evidence.TransportPolicy != "tls13" || gateway.ReviewedRuntimeVersion != Configuration.ReviewedRuntimeVersion ||
                    gateway.Evidence.CertificateSha256 != Configuration.ListenerCertificateSha256 ||
                    verifiedAt < latestVerified || verifiedAt == latestVerified && latestDigest is not null &&
                    latestDigest != gateway.EvidenceDigest)
                    throw Refused();

                byte[] configurationBytes = DedicatedProviderSender.Read(DirectoryHandle, "configuration.json", 16384);
                var configuration = JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(configurationBytes, QualifiedGateway.Json);
                if (DedicatedProviderSender.Digest(configurationBytes) != senderDigest ||
                    configuration is not { RequireCommittedHandoff: true, PermitLedgerDirectory: { } ledgerPath } ||
                    PosixPrivateStorage.DirectoryTreesOverlap(Directory, ledgerPath) ||
                    (metered is null ? !QualifiedGateway.ValidDigest(configuration.SubscriptionGrantBindingSha256)
                        : configuration.SubscriptionGrantBindingSha256 is not null || configuration.Tariff != gateway.Evidence.BedrockPricing) ||
                    configuration.Route.UsesPrivateQwenEnvelope && Configuration.PersonalInstallation is null ||
                    !PersonalSenderInstallation.Allows(configuration, Configuration.PersonalInstallation, Directory, guarded?.Service) ||
                    configuration.Route != (metered is null ? gateway.DedicatedSubscriptionRoute : gateway.Evidence.Native) ||
                    configuration.AuthorizationKeySha256 != authorityDigest ||
                    configuration.PriceVersion != gateway.PriceVersion || configuration.InputTokens != gateway.InputTokens ||
                    configuration.TransportPolicy != gateway.Evidence.TransportPolicy)
                    throw Refused();

                using var ledger = PosixPrivateStorage.OpenDirectory(ledgerPath);
                PosixPrivateStorage.RequireExclusiveAcl(ledger);
                if (PosixPrivateStorage.Identity(ledger) != configuration.PermitLedgerIdentity ||
                    PosixPrivateStorage.Identity(ledger) == PosixPrivateStorage.Identity(DirectoryHandle) ||
                    socketDirectory is not null && PosixPrivateStorage.Identity(ledger) == PosixPrivateStorage.Identity(socketDirectory))
                    throw Refused();

                latestVerified = verifiedAt;
                latestDigest = gateway.EvidenceDigest;
                return gateway;
            }
        }

        internal void RequirePrivateFiles(QualifiedGateway gateway)
        {
            var authorityDigest = gateway.Evidence.DedicatedSubscription?.AuthorityKeySha256 ??
                gateway.Evidence.DedicatedMetered?.AuthorityKeySha256 ?? throw Refused();
            if (MacSocket is not null)
            {
                _ = VerifyMacIngress();
                using var identity = PosixPrivateStorage.OpenReceipt(DirectoryHandle, "listener.p12") ?? throw Refused();
                PosixPrivateStorage.RequireExclusiveAcl(identity);
                using var listenerPassword = PosixPrivateStorage.OpenReceipt(DirectoryHandle, "listener-password") ?? throw Refused();
                PosixPrivateStorage.RequireExclusiveAcl(listenerPassword);
                if (RandomAccess.GetLength(identity) is < 1 or > 32768 ||
                    RandomAccess.GetLength(listenerPassword) is < 1 or > 256)
                    throw Refused();
            }
            byte[] handoffToken = DedicatedProviderSender.Read(DirectoryHandle, "handoff-token.sha256", 32);
            if (handoffToken.Length != 32 ||
                guarded is not null && Convert.ToHexString(handoffToken) != guarded.Route.HandoffTokenSha256 ||
                DedicatedProviderSender.Digest(DedicatedProviderSender.Read(DirectoryHandle, "authorization.der", 4096)) !=
                authorityDigest)
                throw Refused();
            byte[] key = DedicatedProviderSender.Read(DirectoryHandle, "permit-authority.pkcs8", 4096);
            try
            {
                using var signer = ECDsa.Create();
                signer.ImportPkcs8PrivateKey(key, out var used);
                if (used != key.Length || signer.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7" ||
                    DedicatedProviderSender.Digest(signer.ExportSubjectPublicKeyInfo()) != authorityDigest)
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

        internal string VerifyMacIngress()
        {
            if (MacSocket is null || Configuration.MacTlsIngressPath is not { } executable ||
                Configuration.MacTlsIngressSha256 is not { } digest)
                throw Refused();
            return VerifyMacIngressFile(executable, digest);
        }

        internal void RequireUnusedSocket()
        {
            if (guarded is not null) RemoveLeftoverSocket();
            if (socketDirectory is null || !CurrentSocketDirectory() ||
                !PosixPrivateStorage.IsSourcePathAbsent(socketDirectory, "receiver.sock"))
                throw Refused();
        }

        // A power failure or a killed sender leaves its socket behind, and macOS starts the service again. The lock on the
        // private folder lasts until this program ends, however it ends. So the old socket has no owner, and in addition
        // nothing may answer there. Only the sender under its own account does this. The others still refuse any old file.
        private void RemoveLeftoverSocket()
        {
            if (socketDirectory is null || !CurrentSocketDirectory() || !PosixPrivateStorage.TryLock(socketDirectory)) throw Refused();
            if (!File.Exists(MacSocket)) return;
            using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try { probe.Connect(new UnixDomainSocketEndPoint(MacSocket)); }
            catch (SocketException error) when (error.SocketErrorCode == SocketError.ConnectionRefused)
            {
                PosixPrivateStorage.RemoveReceipt(socketDirectory, "receiver.sock");
                return;
            }
            catch (SocketException) { }
            throw Refused();
        }

        private bool CurrentSocketDirectory()
        {
            if (socketDirectory is null)
                return true;
            using var selected = PosixPrivateStorage.OpenDirectory(Configuration.MacSocketDirectory!);
            PosixPrivateStorage.RequireExclusiveAcl(selected);
            return PosixPrivateStorage.Identity(selected) == PosixPrivateStorage.Identity(socketDirectory);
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
            return PosixPrivateStorage.Identity(selected) == PosixPrivateStorage.Identity(DirectoryHandle) && CurrentSocketDirectory() &&
                DedicatedProviderSender.Digest(DedicatedProviderSender.Read(selected, "native-receiver.json", 8192)) == settingsDigest;
        }

        private X509Certificate2 LoadListenerCertificate()
        {
            var pem = StrictUtf8.GetString(DedicatedProviderSender.Read(DirectoryHandle, "listener.pem", 32768));
            if (MacSocket is not null)
            {
                var publicCertificate = X509Certificate2.CreateFromPem(pem);
                if (ValidCertificate(publicCertificate))
                    return publicCertificate;
                publicCertificate.Dispose();
                throw Refused();
            }
            byte[] key = DedicatedProviderSender.Read(DirectoryHandle, "listener.key", 16384);
            var chars = new char[key.Length];
            try
            {
                int count = StrictUtf8.GetChars(key, chars);
                var certificate = X509Certificate2.CreateFromPem(pem, chars.AsSpan(0, count));
                if (certificate.HasPrivateKey && ValidCertificate(certificate))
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

        private bool ValidCertificate(X509Certificate2 certificate) =>
            certificate.MatchesHostname(Endpoint.Host, allowWildcards: false, allowCommonName: false) &&
            DedicatedProviderSender.Digest(certificate.RawData) == Configuration.ListenerCertificateSha256 &&
            certificate.NotBefore.ToUniversalTime() <= clock.GetUtcNow().UtcDateTime &&
            certificate.NotAfter.ToUniversalTime() > clock.GetUtcNow().UtcDateTime;

        private static bool DatabaseName(string? value) => value is { Length: > 0 and <= 63 } &&
            char.IsAsciiLetterLower(value[0]) && value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');

        public void Dispose()
        {
            Certificate.Dispose();
            socketDirectory?.Dispose();
            DirectoryHandle.Dispose();
        }
    }

    private static InvalidDataException Refused() => new("Native dedicated subscription receiver activation is unavailable.");
}
