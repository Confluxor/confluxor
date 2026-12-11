using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Confluxor.Persistence.PostgreSql;

namespace Confluxor.Host;

internal sealed class MacLocalInstallation(string root, string release, uint user)
{
    private const string WorkerLabel = "org.confluxor.local.management";
    private const string DatabaseLabel = "org.confluxor.local.postgres";
    private const string Launchctl = "/bin/launchctl";
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode PrivateDirectory = PrivateFile | UnixFileMode.UserExecute;
    private const string Host = "127.0.0.1";
    private const string LocalToolLocale = "C";
    private static readonly UTF8Encoding Utf8 = new(false);

    private string Domain => $"gui/{user}";
    private string Worker => Path.Combine(release, "Confluxor.Worker");
    private string Signer => Path.Combine(release, "local-identity-signer");
    private string Portal => Path.Combine(release, "local-portal");
    private string Profile => Path.Combine(root, "profile");
    private string Database => FilePath("postgres");
    private string FilePath(string name) => Path.Combine(Profile, name);

    internal static async Task<int> RunAsync(string[] arguments, string executableDirectory)
    {
        if (arguments is [] or ["--help"])
        {
            Console.WriteLine("Usage: ConfluxorHost local prepare [--postgres-bin ABSOLUTE_DIRECTORY]");
            Console.WriteLine("       ConfluxorHost local start  (enrolls the local macOS owner on first start)");
            Console.WriteLine("       ConfluxorHost local start --identity-file ABSOLUTE_FILE [--cli-template ABSOLUTE_FILE]");
            Console.WriteLine("       ConfluxorHost local start --diagnostics  (nonbillable queue check only)");
            Console.WriteLine("       ConfluxorHost local diagnostic | portal | status | stop");
            return 0;
        }

        try
        {
            if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
                throw new LocalSetupException("Local setup requires Apple Silicon macOS.");
            var user = EffectiveUser();
            if (user == 0)
                throw new LocalSetupException("Local setup requires the intended Apple Silicon macOS user account.");

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var root = Path.Combine(home, ".confluxor-local");
            var release = Path.GetFullPath(Path.Combine(executableDirectory, ".."));
            if (!Path.IsPathFullyQualified(home) || !PostgreSqlMountedCredential.ValidDirectory(root))
                throw new LocalSetupException("Local setup requires a supported private home directory.");
            var installation = new MacLocalInstallation(root, release, user);
            using var interrupted = new CancellationTokenSource();
            Console.CancelKeyPress += Cancel;
            try
            {
                await installation.Run(arguments, interrupted.Token);
                return 0;
            }
            finally
            {
                Console.CancelKeyPress -= Cancel;
            }

            void Cancel(object? _, ConsoleCancelEventArgs args)
            {
                args.Cancel = true;
                interrupted.Cancel();
            }
        }
        catch (LocalSetupException error)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Local setup was interrupted. Run local status to inspect the retained installation.");
            return 130;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or CryptographicException or SocketException or Win32Exception or JsonException or System.Xml.XmlException)
        {
            Console.Error.WriteLine("Local setup failed a filesystem, process or TLS check. Inspect local status before retrying.");
            return 1;
        }
    }

    [SupportedOSPlatform("macos")]
    private async Task Run(string[] arguments, CancellationToken token)
    {
        if (arguments is not (["prepare"] or ["prepare", "--postgres-bin", _] or ["start", "--identity-file", _]
            or ["start", "--identity-file", _, "--cli-template", _] or ["start"] or ["start", "--diagnostics"]
            or ["diagnostic"] or ["portal"] or ["status"] or ["stop"]))
            throw new LocalSetupException("Invalid local setup arguments. Run ConfluxorHost local --help.");

        if (arguments[0] == "prepare" && !Directory.Exists(root))
        {
            RequireDirectoryParent();
            Directory.CreateDirectory(root, PrivateDirectory);
            WritePrivate(Path.Combine(root, "installation"), Guid.NewGuid().ToString("D"));
        }
        if (!Directory.Exists(root))
            throw new LocalSetupException("No local installation exists. Run local prepare first.");
        string marker;
        try { marker = PostgreSqlMountedCredential.Read(root, "installation", token); }
        catch (InvalidOperationException) { throw new LocalSetupException("The local directory lacks the verified private installation marker."); }
        if (!Guid.TryParseExact(marker, "D", out var deployment) || deployment == Guid.Empty)
            throw new LocalSetupException("The local installation marker is invalid.");
        using var owned = new FileStream(Path.Combine(root, "installation"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var configuration = ReadConfiguration();
        if (arguments[0] == "prepare")
        {
            if (configuration is null)
                configuration = await Prepare(arguments.Length == 3 ? arguments[2] : null, token);
            Console.WriteLine($"The isolated PostgreSQL database is prepared in {Profile}.");
            Console.WriteLine("Run local start to enroll the local macOS owner and start Confluxor. Admission, inference and publication start disabled.");
            return;
        }
        if (configuration is null)
            throw new LocalSetupException($"Local preparation is incomplete. Run local prepare again. Any earlier attempt is retained in {root}.");

        var (bin, postgresPort, workerPort) = configuration.Value;
        if (arguments[0] == "status")
        {
            var loaded = await JobLoaded(WorkerLabel, token);
            if (loaded)
            {
                await WaitForWorker(workerPort, token);
                Console.WriteLine($"Confluxor is ready at https://{Host}:{workerPort}.");
            }
            else
            {
                if (WorkerOwnsState() || await JobLoaded(DatabaseLabel, token) || MacLocalPostgreSql.HasPostmasterFile(Database))
                    throw new LocalSetupException("Local shutdown is not confirmed. Run local stop before taking a backup.");
                Console.WriteLine($"Local installation prepared and stopped. State is in {root}.");
            }
            return;
        }

        if ((await Process(Launchctl, ["print", Domain], token)).Code != 0)
            throw new LocalSetupException("Sign in to the macOS desktop to manage this local installation.");
        if (arguments[0] == "diagnostic")
        {
            if (!await JobLoaded(WorkerLabel, token) || !ProfileSetting("LOCAL_DIAGNOSTICS", "enabled"))
                throw new LocalSetupException("Start Confluxor in explicit diagnostics mode before requesting the fixed queue check.");
            ConfirmDiagnostics();
            await RunDiagnostic(workerPort, token);
            return;
        }
        if (arguments[0] == "portal")
        {
            if (!Executable(Portal) || !Directory.Exists(Path.Combine(release, "console")))
                throw new LocalSetupException("This runtime does not include the native local portal.");
            if (!await JobLoaded(WorkerLabel, token) || !ProfileSetting("LOCAL_IDENTITY_DIRECTORY", Profile))
                throw new LocalSetupException("Start Confluxor using your macOS account before opening the personal portal.");
            await WaitForWorker(workerPort, token);
            VerifyPrivateFile(FilePath("management-ca.pem"), 32768);
            await OpenLocalPortal(workerPort, token);
            return;
        }
        if (arguments[0] == "stop")
        {
            await StopOwnedServices(bin, postgresPort, token);
            Console.WriteLine("Confluxor is stopped. The local database and private state are preserved.");
            return;
        }

        var diagnostics = arguments is ["start", "--diagnostics"];
        var identity = arguments.Length >= 3 ? arguments[2] : null;
        if (identity is not null && (!Path.IsPathFullyQualified(identity) ||
            new FileInfo(identity) is not { Exists: true, LinkTarget: null, Length: > 0 and <= 262144 }))
            throw new LocalSetupException("Select a readable absolute path to an approved identity profile.");
        if (!File.Exists(Worker) || new FileInfo(Worker).LinkTarget is not null)
            throw new LocalSetupException("The installed runtime Worker is missing.");

        var registration = arguments.Length == 5 ? ReadLocalRegistration(arguments[4], workerPort) : null;
        var workerWasLoaded = await JobLoaded(WorkerLabel, token);
        if (workerWasLoaded)
            throw new LocalSetupException("Confluxor is already loaded. Run local status, or stop before making a configuration change.");
        if (WorkerOwnsState() || await JobLoaded(DatabaseLabel, token) || MacLocalPostgreSql.HasPostmasterFile(Database))
            throw new LocalSetupException("An existing local process has not stopped. Run local stop before starting again.");

        await MacLocalPostgreSql.Find(bin, token);
        if (diagnostics)
            ConfirmDiagnostics();
        if (identity is null)
            await EnsureLocalIdentity(token);
        var databaseProfile = WriteAgent(DatabaseLabel, [Path.Combine(bin, "postgres"), "-D", Database]);
        Dictionary<string, string> settings = new()
        {
            ["PORT"] = workerPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["CREDENTIAL_BACKEND"] = "stdin",
            ["CERT_PEM"] = FilePath("management.pem"),
            ["KEY_PEM"] = FilePath("management.key"),
            ["MIN_TLS"] = "1.2",
            ["STATE_DIR"] = FilePath("state"),
            ["PORTAL"] = Directory.Exists(Path.Combine(release, "console")) && (identity is not null || Executable(Portal))
                ? "operations" : "disabled",
            ["WORKSPACES"] = "enabled",
            ["CLARIFICATION_DB"] = "portable",
            ["DB_HOST"] = Host,
            ["DB_PORT"] = postgresPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["DB_SECRET_DIRECTORY"] = FilePath("runtime"),
            ["DB_CA_FILE"] = FilePath("postgres-ca.pem"),
            ["GOVERNANCE_DEPLOYMENT_ID"] = deployment.ToString("D"),
            ["ADMISSION"] = diagnostics ? "enabled" : "disabled",
            ["DISPATCH"] = diagnostics ? "enabled" : "disabled",
            ["PUBLICATION"] = "disabled",
        };
        if (diagnostics)
            settings["LOCAL_DIAGNOSTICS"] = "enabled";
        if (identity is null)
            settings["LOCAL_IDENTITY_DIRECTORY"] = Profile;
        else
            settings["IDENTITY_FILE"] = identity;
        if (settings["PORTAL"] != "disabled")
            settings["CONSOLE_ASSETS"] = Path.Combine(release, "console");
        var workerProfile = WriteAgent(WorkerLabel, [Worker, "manage"],
            settings.ToDictionary(item => "CONFLUXOR_MANAGEMENT_" + item.Key, item => item.Value),
            FilePath("management.frames"));
        try
        {
            await Bootstrap(databaseProfile, "PostgreSQL", token);
            await MacLocalPostgreSql.WaitForPostmasterReady(Database, postgresPort, token);
            await MacLocalPostgreSql.VerifyRuntime(Profile, postgresPort, token, wait: true);
            await Bootstrap(workerProfile, "Confluxor", token);
            await WaitForWorker(workerPort, token);
            if (registration is not null)
                PublishPrivate(FilePath("cli-registration.json"), registration);
        }
        catch
        {
            await StopOwnedServices(bin, postgresPort, CancellationToken.None);
            throw;
        }
        Console.WriteLine($"Confluxor is ready at https://{Host}:{workerPort}.");
        Console.WriteLine($"The public loopback CA for explicitly configured clients is {FilePath("management-ca.pem")}.");
        if (registration is not null)
            Console.WriteLine($"Sign in with: confluxor --loopback-ca {ShellQuote(FilePath("management-ca.pem"))} " +
                $"login {ShellQuote(FilePath("cli-registration.json"))}");
        if (identity is null)
        {
            Console.WriteLine($"Sign in with: confluxor --loopback-ca {ShellQuote(FilePath("management-ca.pem"))} " +
                $"local-login https://{Host}:{workerPort}/");
            if (settings["PORTAL"] != "disabled")
                Console.WriteLine("To use the guided portal, choose Open the personal portal in local-setup.command.");
            Console.WriteLine("For the first personal-workspace claim, add --owner bootstrap to that sign-in command.");
            Console.WriteLine("Run bootstrap status, then bootstrap personal-workspace OPERATION OWNER DISPLAY_NAME in the CLI.");
        }
        else
        {
            Console.WriteLine("Sign in through your configured issuer, then claim the personal workspace.");
        }
        if (diagnostics)
            Console.WriteLine("Diagnostic queue available through local diagnostic. Funding and publication are closed.");
        Console.WriteLine("Inference remains disabled.");
    }

    private bool ProfileSetting(string key, string expected)
    {
        var path = FilePath(WorkerLabel + ".plist");
        var bytes = new byte[8193];
        var size = PostgreSqlMountedCredential.ReadListenerKey(path, bytes);
        var settings = Value(XDocument.Parse(Utf8.GetString(bytes, 0, size)).Root?.Element("dict"), "EnvironmentVariables");
        return Value(settings, "CONFLUXOR_MANAGEMENT_" + key) is { } value && value.Name == "string" && value.Value == expected;

        static XElement? Value(XElement? dictionary, string name) =>
            dictionary?.Elements("key").SingleOrDefault(item => item.Value == name)?.ElementsAfterSelf().FirstOrDefault();
    }

    private static void ConfirmDiagnostics()
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
            throw new LocalSetupException("The local queue diagnostic requires interactive terminal confirmation.");
        Console.WriteLine("The fixed local queue check creates one diagnostic record and uses no provider.");
        Console.Write("Type LOCAL DIAGNOSTIC to confirm: ");
        if (Console.ReadLine() != "LOCAL DIAGNOSTIC")
            throw new LocalSetupException("The local queue diagnostic was not confirmed.");
    }

    private async Task RunDiagnostic(int port, CancellationToken token)
    {
        var frames = new byte[131];
        var length = PostgreSqlMountedCredential.ReadListenerKey(FilePath("management.frames"), frames);
        try
        {
            if (length != 130 || frames[64] != '\n' || frames[129] != '\n' ||
                frames[..64].Any(value => !char.IsAsciiHexDigitLower((char)value)) ||
                frames[65..129].Any(value => !char.IsAsciiHexDigitLower((char)value)))
                throw new LocalSetupException("The private diagnostic grants are unavailable.");
            var anchorPath = FilePath("management-ca.pem");
            using var anchor = X509Certificate2.CreateFromPem(VerifyPrivateFile(anchorPath, 32768));
            using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false };
            handler.SslOptions.CertificateChainPolicy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust, CustomTrustStore = { anchor },
                DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.Offline,
            };
            using var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 4096
            };
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            var task = Guid.NewGuid();
            var destination = new Uri(FormattableString.Invariant($"https://{Host}:{port}/api/v1/tasks/{task:D}"));
            var authorization = new AuthenticationHeaderValue("Bearer", Encoding.ASCII.GetString(frames, 65, 64));
            using (var submit = new HttpRequestMessage(HttpMethod.Put, destination))
            {
                submit.Headers.Authorization = authorization;
                using var reply = await client.SendAsync(submit, deadline.Token);
                if (reply.StatusCode != HttpStatusCode.Accepted)
                    throw new LocalSetupException("The service declined diagnostic admission. Start with --diagnostics to enable the fixed check.");
            }
            while (!deadline.IsCancellationRequested)
            {
                using var status = new HttpRequestMessage(HttpMethod.Get, destination);
                status.Headers.Authorization = authorization;
                using var reply = await client.SendAsync(status, deadline.Token);
                if (reply.StatusCode != HttpStatusCode.OK)
                    throw new LocalSetupException("The diagnostic receipt was unavailable from the running service.");
                using var body = JsonDocument.Parse(await reply.Content.ReadAsByteArrayAsync(deadline.Token));
                if (body.RootElement.ValueKind != JsonValueKind.Object ||
                    !body.RootElement.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String ||
                    !id.TryGetGuid(out var recorded) || recorded != task ||
                    !body.RootElement.TryGetProperty("state", out var state) || state.ValueKind != JsonValueKind.String ||
                    state.GetString() is not ("queued" or "completed"))
                    throw new LocalSetupException("The service did not return a matching diagnostic receipt.");
                if (state.GetString() == "completed")
                {
                    Console.WriteLine("The native nonbillable diagnostic queue check completed.");
                    return;
                }
                await Task.Delay(300, deadline.Token);
            }
            throw new LocalSetupException("The diagnostic completion was not confirmed.");
        }
        catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException && !token.IsCancellationRequested)
        {
            throw new LocalSetupException("The diagnostic completion was not confirmed over the verified local connection.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(frames);
        }
    }

    [SupportedOSPlatform("macos")]
    private static bool Executable(string path) =>
        new FileInfo(path) is { Exists: true, LinkTarget: null } &&
        (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != 0;

    private async Task OpenLocalPortal(int port, CancellationToken token)
    {
        var start = new ProcessStartInfo(Portal) { UseShellExecute = false };
        start.Environment.Clear();
        start.Environment["PATH"] = "/usr/bin:/bin";
        start.ArgumentList.Add(FormattableString.Invariant($"https://{Host}:{port}/"));
        start.ArgumentList.Add(FilePath("management-ca.pem"));
        using var process = System.Diagnostics.Process.Start(start)
            ?? throw new LocalSetupException("The Confluxor local portal could not open.");
        try
        {
            await process.WaitForExitAsync(token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            throw;
        }
        if (process.ExitCode != 0)
            throw new LocalSetupException("The Confluxor local portal refused the selected loopback service.");
    }

    [SupportedOSPlatform("macos")]
    private async Task EnsureLocalIdentity(CancellationToken token)
    {
        if (!Executable(Signer))
            throw new LocalSetupException("The installed runtime is missing the native local identity signer.");

        var publicKeyPath = FilePath("identity-public");
        var blobPath = FilePath("identity-key");
        var recordPath = FilePath("identity-enrolled");
        if (Present(publicKeyPath) || Present(blobPath) || Present(recordPath))
        {
            try
            {
                var key = PostgreSqlMountedCredential.Read(Profile, "identity-public", token);
                var expected = PostgreSqlMountedCredential.Read(Profile, "identity-enrolled", token);
                if (Fingerprint(key) != expected)
                    throw new InvalidOperationException("Unexpected local enrollment record.");
                VerifyPrivateFile(blobPath, 4096, text: false);
            }
            catch (Exception error) when (error is InvalidOperationException or CryptographicException)
            {
                throw new LocalSetupException("The local owner enrollment is incomplete or changed. Preserve the profile for recovery.");
            }
            return;
        }

        var staging = FilePath("identity-enrollment-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging, PrivateDirectory);
        var stagedBlob = Path.Combine(staging, "identity-key");
        var stagedPublic = Path.Combine(staging, "identity-public");
        Console.WriteLine("Approve the macOS prompt to enroll the local Confluxor owner.");
        var result = await Process(Signer, ["enroll", stagedBlob], token);
        if (result.Code != 0 || !TryReadNativePublicKey(result.Output, out var publicKey))
            throw new LocalSetupException("macOS did not confirm local owner enrollment. Retry Start from the signed-in desktop session.");
        VerifyPrivateFile(stagedBlob, 4096, text: false);
        WritePrivate(stagedPublic, publicKey + "\n");
        // Record enrollment before releasing either identity input. A partial or withdrawn identity
        // cannot silently generate a replacement key under the existing installation identifier.
        WritePrivate(recordPath, Fingerprint(publicKey));
        File.Move(stagedBlob, blobPath);
        File.Move(stagedPublic, publicKeyPath);
        Directory.Delete(staging);

        static bool Present(string path) => File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null;

        static string Fingerprint(string key) => TryReadNativePublicKey(key + "\n", out var canonical)
            ? Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(canonical)))
            : throw new InvalidOperationException("Invalid local owner key.");

    }

    private static string VerifyPrivateFile(string path, int maximumBytes, bool text = true)
    {
        var buffer = new byte[maximumBytes + 1];
        try
        {
            var size = PostgreSqlMountedCredential.ReadListenerKey(path, buffer);
            return text ? Utf8.GetString(buffer, 0, size) : "";
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }

    internal static bool TryReadNativePublicKey(string output, out string publicKey)
    {
        publicKey = "";
        // A successful response is one canonical base64url line followed by LF.
        if (output.Length != 88 || output[^1] != '\n')
            return false;
        var candidate = output[..87];
        if (candidate.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            return false;
        var bytes = Convert.FromBase64String(candidate.Replace('-', '+').Replace('_', '/') + "=");
        if (bytes is not [4, ..] || bytes.Length != 65 || candidate !=
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_'))
            return false;
        try
        {
            using var key = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = bytes[1..33], Y = bytes[33..] } });
            publicKey = candidate;
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    internal static string ReadLocalRegistration(string path, int port)
    {
        if (!Path.IsPathFullyQualified(path) ||
            new FileInfo(path) is not { Exists: true, LinkTarget: null, Length: > 0 and <= 16384 })
            throw new LocalSetupException("Select an approved local CLI registration template of at most 16 KiB.");
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        string[] fields = ["origin", "issuer", "discovery", "authorizationEndpoint", "tokenEndpoint",
            "clientId", "redirectUri", "resourceParameter", "resource", "scope"];
        if (root.ValueKind != JsonValueKind.Object)
            throw new LocalSetupException("The approved local CLI template must be a registration object.");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in root.EnumerateObject())
        {
            if (!fields.Contains(item.Name, StringComparer.Ordinal) || item.Value.ValueKind != JsonValueKind.String ||
                !values.TryAdd(item.Name, item.Value.GetString()!))
                throw new LocalSetupException("The approved local CLI template contains invalid registration fields.");
        }
        if (values.Count != fields.Length || values["origin"] != "https://127.0.0.1/")
            throw new LocalSetupException("The local CLI template must declare the exact origin https://127.0.0.1/.");
        values["origin"] = FormattableString.Invariant($"https://{Host}:{port}/");
        return JsonSerializer.Serialize(values);
    }

    private static string ShellQuote(string value) => "'" + value.Replace("'", "'\"'\"'") + "'";

    [SupportedOSPlatform("macos")]
    private void RequireDirectoryParent()
    {
        var parent = new DirectoryInfo(Path.GetDirectoryName(root)!);
        if (!parent.Exists || parent.LinkTarget is not null ||
            (File.GetUnixFileMode(parent.FullName) & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
            throw new LocalSetupException("Local setup requires a home directory without shared write permissions.");
    }

    [SupportedOSPlatform("macos")]
    private async Task<(string Bin, int PostgresPort, int WorkerPort)> Prepare(string? postgresBin, CancellationToken token)
    {
        var bin = await MacLocalPostgreSql.Find(postgresBin, token);
        if (Directory.Exists(Profile) || File.Exists(Profile))
            throw new LocalSetupException("The selected local profile is incomplete. Preserve it before proceeding.");
        var staging = Path.Combine(root, "preparing-" + Guid.NewGuid().ToString("N"));

        var databasePort = new TcpListener(IPAddress.Loopback, 0);
        var workerPort = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            databasePort.Start();
            workerPort.Start();
            var pg = ((IPEndPoint)databasePort.LocalEndpoint).Port;
            var web = ((IPEndPoint)workerPort.LocalEndpoint).Port;
            databasePort.Stop();
            workerPort.Stop();
            Directory.CreateDirectory(staging, PrivateDirectory);
            Directory.CreateDirectory(Path.Combine(staging, "state"), PrivateDirectory);
            WriteCertificate(staging, "management");
            WriteCertificate(staging, "postgres");
            WritePrivate(Path.Combine(staging, "management.frames"), RandomSecret() + "\n" + RandomSecret() + "\n");
            await MacLocalPostgreSql.Prepare(staging, bin, pg, token);
            WritePrivate(Path.Combine(staging, "local-settings"), JsonSerializer.Serialize(new[]
            {
                bin, FormattableString.Invariant($"{pg}"), FormattableString.Invariant($"{web}"),
            }));
            Directory.Move(staging, Profile);
            return (bin, pg, web);
        }
        finally
        {
            databasePort.Stop();
            workerPort.Stop();
        }
    }

    private (string Bin, int PostgresPort, int WorkerPort)? ReadConfiguration()
    {
        if (!File.Exists(FilePath("local-settings"))) return null;
        var lines = JsonSerializer.Deserialize<string[]>(PostgreSqlMountedCredential.Read(Profile, "local-settings"));
        if (lines is not [var bin, var pg, var web] || !Path.IsPathFullyQualified(bin) ||
            !ushort.TryParse(pg, out var postgresPort) || !ushort.TryParse(web, out var workerPort) ||
            postgresPort < 1024 || workerPort < 1024 || postgresPort == workerPort ||
            !Directory.Exists(Database) || new DirectoryInfo(Database).LinkTarget is not null)
            throw new LocalSetupException("The prepared local settings are incomplete or invalid.");
        return (bin, postgresPort, workerPort);
    }

    [SupportedOSPlatform("macos")]
    internal static void WriteCertificate(string directory, string name)
    {
        var now = DateTimeOffset.UtcNow;
        using var rsa = RSA.Create(3072);
        var request = new CertificateRequest($"CN=Confluxor {name} loopback", rsa,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var directlyTrusted = name == "management";
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(directlyTrusted, directlyTrusted, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment |
            (directlyTrusted ? X509KeyUsageFlags.KeyCertSign : X509KeyUsageFlags.None), true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());

        X509Certificate2 Sign(X500DistinguishedName issuer, RSA key, DateTimeOffset until) =>
            request.Create(issuer, X509SignatureGenerator.CreateForRSA(key, RSASignaturePadding.Pkcs1),
                now.AddMinutes(-2), until, RandomNumberGenerator.GetBytes(16));

        if (directlyTrusted)
        {
            // Use a dedicated, directly trusted loopback leaf. It has no intermediate online
            // revocation dependency and is loaded only into the application's custom trust store.
            using var certificate = Sign(request.SubjectName, rsa, now.AddYears(1));
            var pem = certificate.ExportCertificatePem() + "\n";
            WritePrivate(Path.Combine(directory, name + "-ca.pem"), pem);
            WritePrivate(Path.Combine(directory, name + ".pem"), pem);
        }
        else
        {
            using var caKey = RSA.Create(3072);
            var caRequest = new CertificateRequest($"CN=Confluxor {name} local CA", caKey,
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
            caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
            caRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caRequest.PublicKey, false));
            using var ca = caRequest.Create(caRequest.SubjectName,
                X509SignatureGenerator.CreateForRSA(caKey, RSASignaturePadding.Pkcs1), now.AddMinutes(-5), now.AddYears(1),
                RandomNumberGenerator.GetBytes(16));
            using var certificate = Sign(ca.SubjectName, caKey, now.AddYears(1).AddDays(-1));
            WritePrivate(Path.Combine(directory, name + "-ca.pem"), ca.ExportCertificatePem() + "\n");
            WritePrivate(Path.Combine(directory, name + ".pem"), certificate.ExportCertificatePem() + "\n");
        }
        WritePrivate(Path.Combine(directory, name + ".key"), rsa.ExportPkcs8PrivateKeyPem() + "\n");
    }

    [SupportedOSPlatform("macos")]
    private string WriteAgent(string label, string[] arguments, Dictionary<string, string>? environment = null, string? input = null)
    {
        var path = FilePath(label + ".plist");
        PublishPrivate(path, BuildLaunchAgent(root, label, arguments, environment, input).ToString());
        return path;
    }

    internal static XDocument BuildLaunchAgent(string root, string label, string[] arguments,
        Dictionary<string, string>? environment = null, string? input = null)
    {
        var log = Path.Combine(root, "profile", label + ".log");
        var details = new XElement("dict",
            Key("Label", new XElement("string", label)),
            Key("ProgramArguments", new XElement("array", arguments.Select(item => new XElement("string", item)))),
            Key("WorkingDirectory", new XElement("string", root)),
            Key("LimitLoadToSessionType", new XElement("string", "Aqua")),
            Key("RunAtLoad", new XElement("true")),
            Key("Umask", new XElement("integer", 63)),
            Key("ExitTimeOut", new XElement("integer", 30)),
            Key("StandardOutPath", new XElement("string", log)),
            Key("StandardErrorPath", new XElement("string", log)));
        if (input is not null) details.Add(Key("StandardInPath", new XElement("string", input)));
        // Match the locale of the successful pg_ctl preparation process. The
        // macOS postmaster may reject a GUI launchd environment without it.
        if (label == DatabaseLabel)
            environment = new() { ["LC_ALL"] = LocalToolLocale };
        if (environment is not null)
            details.Add(Key("EnvironmentVariables", new XElement("dict", environment.Select(item =>
                Key(item.Key, new XElement("string", item.Value))))));

        return new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XElement("plist", new XAttribute("version", "1.0"), details));

        static XNode[] Key(string name, XElement value) => [new XElement("key", name), value];
    }

    private async Task Bootstrap(string profile, string name, CancellationToken token)
    {
        if ((await Process(Launchctl, ["bootstrap", Domain, profile], token)).Code != 0)
            throw new LocalSetupException($"The private {name} launchd job could not start. Inspect its private log.");
    }

    private async Task<bool> JobLoaded(string label, CancellationToken token) =>
        (await InspectJob(label, token)).Loaded;

    private async Task<(bool Loaded, ProcessIdentity? Process)> InspectJob(string label, CancellationToken token)
    {
        var inspected = await Process(Launchctl, ["print", $"{Domain}/{label}"], token);
        if (inspected.Code != 0) return (false, null);
        var pid = OwnedJobPid(inspected.Output, FilePath(label + ".plist"));
        return (true, pid is { } active ? ProcessIdentity.Observe(active) : null);
    }

    internal static int? OwnedJobPid(string output, string profile)
    {
        var lines = output.Split('\n').Select(line => line.Trim()).ToArray();
        if (!lines.Contains($"path = {profile}", StringComparer.Ordinal))
            throw new LocalSetupException("An existing launchd job has the same label and a different origin. It was left untouched.");
        var entries = lines.Where(line => line.StartsWith("pid = ", StringComparison.Ordinal)).ToArray();
        if (entries.Length == 0) return null;
        if (entries.Length != 1 || !int.TryParse(entries[0].AsSpan(6), out var pid) || pid <= 1)
            throw new LocalSetupException("The private launchd job did not report an unambiguous process.");
        return pid;
    }

    private async Task Bootout(string label, CancellationToken token, bool requireInactive = false)
    {
        var job = await InspectJob(label, token);
        if (requireInactive && (job.Process?.IsRunning() == true || MacLocalPostgreSql.HasPostmasterFile(Database)))
            throw new LocalSetupException("PostgreSQL is still active. The launchd job was left in place.");
        if (job.Loaded &&
            (await Process(Launchctl, ["bootout", $"{Domain}/{label}"], token)).Code != 0)
            throw new LocalSetupException("The private launchd job could not stop. Inspect local status before retrying.");
    }

    private async Task StopOwnedServices(string bin, int postgresPort, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(70));
        var stop = deadline.Token;
        try
        {
            var worker = await InspectJob(WorkerLabel, stop);
            var database = await InspectJob(DatabaseLabel, stop);
            var postmaster = MacLocalPostgreSql.ReadPostmasterPid(Database, postgresPort);
            var postgres = postmaster is { } pid ? ProcessIdentity.Observe(pid) : null;
            if (database.Process is { } job && postgres is { } running && job != running)
                throw new LocalSetupException("PostgreSQL launchd and private cluster process identities differ. No database signal was sent.");
            await Bootout(WorkerLabel, stop);
            await WaitUntilStopped(() => worker.Process?.IsRunning() == true || WorkerOwnsState(), stop);
            if (await JobLoaded(WorkerLabel, stop))
                throw new LocalSetupException("The private management job remains loaded.");

            // Do not ask launchd to terminate a live postmaster: it may escalate
            // after ExitTimeOut. Let PostgreSQL shut itself down before unloading.
            if (database.Process is { } owned && owned.IsRunning())
            {
                if (postgres != owned || MacLocalPostgreSql.ReadPostmasterPid(Database, postgresPort) != owned.Id)
                    throw new LocalSetupException("The live PostgreSQL job could not be matched to the private cluster. No database signal was sent.");
                await MacLocalPostgreSql.RequestSmartShutdown(bin, Database, stop);
            }
            await WaitUntilStopped(() => database.Process?.IsRunning() == true || postgres?.IsRunning() == true ||
                MacLocalPostgreSql.HasPostmasterFile(Database), stop);
            await Bootout(DatabaseLabel, stop, requireInactive: true);
            if (await JobLoaded(DatabaseLabel, stop) || MacLocalPostgreSql.HasPostmasterFile(Database))
                throw new LocalSetupException("PostgreSQL shutdown is not confirmed. Keep the cluster and inspect its private log.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new LocalSetupException("Confluxor shutdown could not be confirmed before the deadline. Keep the cluster intact and inspect its private logs.");
        }
    }

    private bool WorkerOwnsState()
    {
        var file = new FileInfo(FilePath("state/management.lock"));
        if (file.LinkTarget is not null)
            throw new LocalSetupException("The private Worker state lock has an unexpected link.");
        if (!file.Exists) return false;
        try
        {
            using var probe = file.Open(FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (IOException) { return true; }
    }

    internal static async Task WaitUntilStopped(Func<bool> active, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        while (active())
            await Task.Delay(100, token);
    }

    internal readonly record struct ProcessIdentity(int Id, DateTime Started)
    {
        internal static ProcessIdentity? Observe(int id)
        {
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(id);
                return process.HasExited ? null : new ProcessIdentity(id, process.StartTime);
            }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        internal bool IsRunning() => Observe(Id) == this;
    }

    private async Task WaitForWorker(int port, CancellationToken token)
    {
        for (var attempt = 0; attempt < 15; attempt++)
        {
            var result = await Process(Worker, ["ready"], token, environment: new()
            {
                ["CONFLUXOR_MANAGEMENT_PORT"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["CONFLUXOR_MANAGEMENT_PROBE_CA_PEM"] = FilePath("management-ca.pem"),
            });
            if (result.Code == 0) return;
            await Task.Delay(300, token);
        }
        throw new LocalSetupException("Confluxor did not pass HTTPS readiness. Inspect the private management log.");
    }

    internal static string RandomSecret() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    [SupportedOSPlatform("macos")]
    private static void PublishPrivate(string path, string value)
    {
        var staged = path + "." + Guid.NewGuid().ToString("N");
        WritePrivate(staged, value);
        File.Move(staged, path, overwrite: true);
    }

    [SupportedOSPlatform("macos")]
    internal static void WritePrivate(string path, string value)
    {
        using var file = new FileStream(path, new FileStreamOptions
        {
            Access = FileAccess.Write, Mode = FileMode.CreateNew, UnixCreateMode = PrivateFile
        });
        using var output = new StreamWriter(file, Utf8);
        output.Write(value);
    }

    internal static async Task<(int Code, string Output)> Process(string executable, string[] arguments, CancellationToken token,
        string? input = null, Dictionary<string, string>? environment = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
        };
        start.Environment.Clear();
        start.Environment["PATH"] = "/usr/bin:/bin";
        start.Environment["LC_ALL"] = LocalToolLocale;
        if (environment is not null)
            foreach (var item in environment) start.Environment[item.Key] = item.Value;
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Process unavailable.");
        var stdout = process.StandardOutput.ReadToEndAsync(deadline.Token);
        var stderr = process.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            if (input is not null)
                await process.StandardInput.WriteAsync(input.AsMemory(), deadline.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(deadline.Token);
            await stderr;
            return (process.ExitCode, await stdout);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            if (!token.IsCancellationRequested)
                throw new LocalSetupException("A local setup process timed out. Inspect local status before retrying.");
            throw;
        }
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint EffectiveUser();
}

internal sealed class LocalSetupException(string message) : Exception(message);
