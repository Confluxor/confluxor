using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Core.Scheduling;
using System.Text.Json.Serialization;

namespace Confluxor.Host;

internal sealed partial class MacLocalInstallation(string root, string release, uint user, string? profileName = null)
{
    internal string Launchctl { get; init; } = "/bin/launchctl";
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode PrivateDirectory = PrivateFile | UnixFileMode.UserExecute;
    private const string Host = "127.0.0.1";
    private const string LocalToolLocale = "C";
    private static readonly UTF8Encoding Utf8 = new(false);

    private string Domain => $"gui/{user}";
    private string WorkerLabel => ServiceLabel("management", profileName);
    private string DatabaseLabel => ServiceLabel("postgres", profileName);
    private string MeteredSenderLabel => ServiceLabel("sender-metered", profileName);
    private string SubscriptionSenderLabel => ServiceLabel("sender-subscription", profileName);
    private string Worker => Path.Combine(release, "Confluxor.Worker");
    // Run the copy inside Confluxor.app when there is one, so macOS gives the window the app's name and icon.
    private string Portal => Path.Combine(release, "Confluxor.app", "Contents", "MacOS", "local-portal") is var app && File.Exists(app)
        ? app : Path.Combine(release, "local-portal");
    private string Profile => Path.Combine(root, "profile");
    private string Database => FilePath("postgres");
    private string FilePath(string name) => Path.Combine(Profile, name);

    internal static async Task<int> RunAsync(string[] arguments, string executableDirectory)
    {
        if (arguments is [] or ["--help"])
        {
            Console.WriteLine("Usage: ConfluxorHost local prepare [--postgres-bin ABSOLUTE_DIRECTORY]");
            Console.WriteLine("       ConfluxorHost local --profile NAME prepare [--postgres-bin ABSOLUTE_DIRECTORY] --rehearsal");
            Console.WriteLine("       ConfluxorHost local start --engineering-setup");
            Console.WriteLine("       ConfluxorHost local start --engineering-profile ABSOLUTE_FILE --sha256 SHA256");
            Console.WriteLine("       ConfluxorHost local --profile NAME switch-personal-build ABSOLUTE_FILE --sha256 SHA256");
            Console.WriteLine("       ConfluxorHost local --profile NAME enroll-subscription-sender ABSOLUTE_BACKUP_DATABASE WORKSPACE PROVIDER QUALIFICATION EPOCH --closed-sha256 SHA256");
            Console.WriteLine("       ConfluxorHost local --profile NAME narrow-personal-subscription-output CONFIGURATION_SHA256 OUTPUT_TOKENS --closed-sha256 SHA256");
            Console.WriteLine("       ConfluxorHost local --profile NAME restore-personal-subscription-output CONFIGURATION_SHA256 OUTPUT_TOKENS --closed-sha256 SHA256");
            Console.WriteLine("       ConfluxorHost local --profile NAME rebind-disabled-subscription-sender ABSOLUTE_BACKUP_DATABASE WORKSPACE PROVIDER PREVIOUS_QUALIFICATION QUALIFICATION EPOCH RECEIVER_SHA256 --closed-sha256 SHA256 [--accepted-author-sha256 SHA256]");
            Console.WriteLine("       ConfluxorHost local --profile NAME prepare-subscription-login ABSOLUTE_BACKUP_DATABASE WORKSPACE PROVIDER QUALIFICATION EPOCH --closed-sha256 SHA256");
            Console.WriteLine("       ConfluxorHost local --profile NAME enable-subscription-authority ABSOLUTE_BACKUP_DATABASE WORKSPACE PROVIDER QUALIFICATION EPOCH --closed-sha256 SHA256");
            Console.WriteLine("       ConfluxorHost local --profile NAME withdraw-subscription-authority ABSOLUTE_BACKUP_DATABASE WORKSPACE PROVIDER QUALIFICATION EPOCH --closed-sha256 SHA256");
            Console.WriteLine("       ConfluxorHost local --profile NAME enroll-personal-receiver RECEIVER_SHA256 INVENTORY_SHA256 --closed-sha256 SHA256");
            Console.WriteLine("       ConfluxorHost local start  (uses the current macOS account)");
            Console.WriteLine("       ConfluxorHost local start --identity-file ABSOLUTE_FILE [--cli-template ABSOLUTE_FILE]");
            Console.WriteLine("       ConfluxorHost local start --diagnostics  (nonbillable queue check only)");
            Console.WriteLine("       ConfluxorHost local diagnostic | portal | status | stop");
            Console.WriteLine("       Add --profile NAME before any local command to select a separate named installation.");
            return 0;
        }

        try
        {
            if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
                throw new LocalSetupException("Local setup requires Apple Silicon macOS.");
            var user = EffectiveUser();
            if (user == 0)
                throw new LocalSetupException("Local setup requires the intended Apple Silicon macOS user account.");

            string? profileName = null;
            if (arguments[0] == "--profile")
            {
                if (arguments is not [_, var name, _, ..] || !ValidProfileName(name))
                    throw new LocalSetupException("Select an explicit profile name using 1–32 lowercase ASCII letters, digits or single hyphens between them, starting with a letter. The default uses no selector.");
                profileName = name;
                arguments = arguments[2..];
            }

            var home = AccountHome(user);
            var root = InstallationRoot(home, profileName);
            var release = Path.GetFullPath(Path.Combine(executableDirectory, ".."));
            if (!PostgreSqlMountedCredential.ValidDirectory(root))
                throw new LocalSetupException("Local setup requires a supported private home directory.");
            var installation = new MacLocalInstallation(root, release, user, profileName);
            using var interrupted = new CancellationTokenSource();
            Console.CancelKeyPress += Cancel;
            try
            {
                await installation.Run(arguments, interrupted.Token);
                string[]? practiceStart = null;
                Func<CancellationToken, Task>? afterStart = null;
                installation.TakePracticeRestart(ref practiceStart, ref afterStart);
                if (practiceStart is not null && afterStart is not null)
                {
                    // The window has closed, so the installation lock is free for an ordinary restart.
                    Console.WriteLine("Restarting with the practice setup. If it does not start, run local start --engineering-setup.");
                    await installation.Run(["stop"], interrupted.Token);
                    await installation.Run(practiceStart, interrupted.Token);
                    await afterStart(interrupted.Token);
                    await installation.Run(["portal"], interrupted.Token);
                }
                Task? restart = null;
                installation.RestartForProjectSetup(command => installation.Run(command, interrupted.Token), ref restart);
                if (restart is not null) await restart;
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
        if (arguments is not (["prepare"] or ["prepare", "--postgres-bin", _] or
            ["prepare", "--rehearsal"] or ["prepare", "--postgres-bin", _, "--rehearsal"] or
            ["start", "--engineering-setup"] or ["start", "--engineering-profile", _, "--sha256", _] or ["start", "--identity-file", _]
            or ["start", "--identity-file", _, "--cli-template", _] or ["start"] or ["start", "--diagnostics"]
            or ["diagnostic"] or ["portal"] or ["status"] or ["stop"]
            or ["switch-personal-build", _, "--sha256", _]
            or ["enroll-personal-receiver", _, _, "--closed-sha256", _]
            or ["narrow-personal-subscription-output" or "restore-personal-subscription-output", _, _, "--closed-sha256", _]
            or ["rebind-disabled-subscription-sender", _, _, _, _, _, _, _, "--closed-sha256", _]
            or ["rebind-disabled-subscription-sender", _, _, _, _, _, _, _, "--closed-sha256", _, "--accepted-author-sha256", _]
            or ["enroll-subscription-sender" or "prepare-subscription-login" or "enable-subscription-authority" or
                "withdraw-subscription-authority", _, _, _, _, _, "--closed-sha256", _]))
            throw new LocalSetupException("Invalid local setup arguments. Run ConfluxorHost local --help.");

        var rehearsalRequested = arguments[0] == "prepare" && arguments[^1] == "--rehearsal";
        if (rehearsalRequested && profileName is null)
            throw new LocalSetupException("Prepare a rehearsal database only in an explicitly named profile.");
        if (arguments[0] == "status")
        {
            // Status only reads. It must work while the portal or another command holds the installation.
            await WriteStatus(token);
            return;
        }
        if (profileName is not null)
            await ValidateNamedDirectories(createContainer: arguments[0] == "prepare", token);
        if (arguments[0] == "prepare" && !Directory.Exists(root))
        {
            RequireDirectoryParent();
            Directory.CreateDirectory(root, PrivateDirectory);
            var markerPath = Path.Combine(root, "installation");
            WritePrivate(markerPath, InstallationMarker(Guid.NewGuid(), profileName));
        }
        if (!Directory.Exists(root))
            throw new LocalSetupException("No local installation exists. Run local prepare first.");
        string marker;
        try { marker = PostgreSqlMountedCredential.Read(root, "installation", token); }
        catch (InvalidOperationException) { throw new LocalSetupException("The local directory lacks the verified private installation marker."); }
        if (ReadInstallationMarker(marker, profileName) is not { } deployment)
            throw new LocalSetupException("The local installation marker does not match the selected profile.");
        using var owned = HoldInstallation();

        var configuration = ReadConfiguration();
        if (arguments[0] == "prepare")
        {
            if (configuration is null)
                configuration = await Prepare(arguments.Length >= 3 ? arguments[2] : null, token, rehearsalRequested);
            if (configuration.Value.Rehearsal != rehearsalRequested)
                throw new LocalSetupException("The prepared profile has a different database purpose. Use the original prepare mode or a new profile.");
            Console.WriteLine($"The isolated PostgreSQL database is prepared in {Profile}.");
            if (profileName is not null)
                Console.WriteLine($"Engineering configuration installation identifier: {deployment:D}");
            Console.WriteLine("Run local start to start Confluxor under the current macOS account. Admission, inference and publication start disabled.");
            return;
        }
        if (configuration is null)
            throw new LocalSetupException($"Local preparation is incomplete. Run local prepare again. Any earlier attempt is retained in {root}.");

        var (bin, postgresPort, workerPort, rehearsal) = configuration.Value;
        if (arguments is ["enroll-personal-receiver", var receiverPin, var inventoryPin, "--closed-sha256", var selectionPin])
        {
            if (profileName is null || rehearsal || WorkerOwnsState() || MacLocalPostgreSql.HasPostmasterFile(Database) ||
                await JobLoaded(WorkerLabel, token) || await JobLoaded(DatabaseLabel, token) ||
                await JobLoaded(MeteredSenderLabel, token) || await JobLoaded(SubscriptionSenderLabel, token))
                throw new LocalSetupException("Personal receiver enrollment requires a stopped named installation.");
            var selected = ReadEngineeringSettings(FilePath("engineering/selection.json"), selectionPin, deployment, out var receiverJobs);
            if (receiverJobs.Length != 0 || selected.ContainsKey("LOCAL_PROVIDER_EPOCH_FILE") ||
                selected.Any(pair => pair.Value == "enabled" &&
                    pair.Key is "ADMISSION" or "DISPATCH" or "LOCAL_ENGINEERING_APPLY" or "PUBLICATION"))
                throw new LocalSetupException("Initial receiver enrollment requires an unselected and closed profile.");
            var enrolled = await Process(Worker, ["provider-enroll-personal-receiver", FilePath("engineering/senders/subscription"),
                receiverPin, inventoryPin, selectionPin], token);
            var digest = enrolled.Output.Trim();
            if (enrolled.Code != 0 || digest.Length != 64 || !digest.All(char.IsAsciiHexDigitLower))
                throw new LocalSetupException("Personal receiver enrollment was refused. The profile remains stopped.");
            Console.WriteLine($"Personal receiver epoch SHA-256: {digest}");
            return;
        }

        if (arguments is [("narrow-personal-subscription-output" or "restore-personal-subscription-output") and var outputCommand,
            var configurationPin, var outputLimit, "--closed-sha256", var narrowClosedPin])
        {
            if (profileName is null || rehearsal || configurationPin.Length != 64 || !configurationPin.All(char.IsAsciiHexDigitLower) ||
                !int.TryParse(outputLimit, NumberStyles.None, CultureInfo.InvariantCulture, out var tokens) || tokens < 1 ||
                WorkerOwnsState() || MacLocalPostgreSql.HasPostmasterFile(Database) ||
                await JobLoaded(WorkerLabel, token) || await JobLoaded(DatabaseLabel, token) ||
                await JobLoaded(MeteredSenderLabel, token) || await JobLoaded(SubscriptionSenderLabel, token))
                throw new LocalSetupException("Output narrowing requires a stopped named personal installation.");
            var selected = ReadEngineeringSettings(FilePath("engineering/selection.json"), narrowClosedPin, deployment, out var receivers);
            if (receivers is not [{ Kind: "subscription", TransportPin: not null } receiver] ||
                selected.ContainsKey("LOCAL_QUALIFICATION_FILE") || selected.Any(pair => pair.Value == "enabled" &&
                    pair.Key is "ADMISSION" or "DISPATCH" or "LOCAL_ENGINEERING_APPLY" or "PUBLICATION"))
                throw new LocalSetupException("Output narrowing requires a closed pinned subscription receiver.");
            var grant = FilePath("chatgpt-registration");
            var currentPin = configurationPin.ToUpperInvariant();
            string[] change;
            if (outputCommand == "restore-personal-subscription-output")
            {
                if (!selected.TryGetValue("LOCAL_PERSONAL_OUTPUT_FILE", out var policyPath))
                    throw new LocalSetupException("Output restore requires the exact pinned personal output policy.");
                change = ["provider-restore-personal-subscription-output", receiver.Directory, grant, currentPin,
                    policyPath, selected["LOCAL_PERSONAL_OUTPUT_SHA256"], outputLimit];
            }
            else
                change = ["provider-narrow-personal-subscription-output", receiver.Directory, grant, currentPin, outputLimit];
            var changed = await Process(Worker, change, token);
            if (changed.Code != 0 || changed.Output.Trim() is not { Length: 64 } digest || !digest.All(char.IsAsciiHexDigitUpper))
                throw new LocalSetupException("The personal subscription output limit change was refused. The profile remains stopped.");
            Console.WriteLine($"Subscription sender configuration SHA-256: {digest.ToLowerInvariant()}");
            return;
        }

        if (arguments is ["rebind-disabled-subscription-sender", var rebindBackup, var rebindWorkspace, var rebindProvider,
            var previousQualification, var nextQualification, var rebindEpoch, var rebindReceiverPin, "--closed-sha256", var rebindClosedPin, .. var acceptedAuthorArgs])
        {
            if (profileName is null || rehearsal || !Guid.TryParseExact(rebindWorkspace, "D", out var rebindWorkspaceId) ||
                !Guid.TryParseExact(rebindEpoch, "D", out var authority) ||
                WorkerOwnsState() || MacLocalPostgreSql.HasPostmasterFile(Database) ||
                await JobLoaded(WorkerLabel, token) || await JobLoaded(DatabaseLabel, token) ||
                await JobLoaded(MeteredSenderLabel, token) || await JobLoaded(SubscriptionSenderLabel, token))
                throw new LocalSetupException("Subscription rebinding requires a stopped named personal installation.");
            var closed = ReadEngineeringSettings(FilePath("engineering/selection.json"), rebindClosedPin, deployment, out var rebindSenders);
            var quarantined = rebindSenders is [{ Kind: "subscription", TransportPin: not null }] &&
                closed.ContainsKey("LOCAL_ADDITIONAL_QUALIFICATION_QUARANTINE_FILE");
            if ((!quarantined && rebindSenders.Length != 0) || closed.ContainsKey("LOCAL_QUALIFICATION_FILE") ||
                closed.Any(pair => pair.Value == "enabled" &&
                pair.Key is "ADMISSION" or "DISPATCH" or "LOCAL_ENGINEERING_APPLY" or "PUBLICATION"))
                throw new LocalSetupException("Subscription rebinding requires an unselected and closed profile.");
            if (rebindReceiverPin.Length != 64 || !rebindReceiverPin.All(char.IsAsciiHexDigitLower))
                throw new LocalSetupException("Subscription rebinding requires an exact lowercase receiver pin.");

            var receiver = FilePath("engineering/senders/subscription");
            var expected = $"Personal subscription authority {rebindProvider} {nextQualification} {authority:D}";
            if (quarantined && !rebindSenders[0].Pin.Equals(rebindReceiverPin, StringComparison.OrdinalIgnoreCase))
                throw new LocalSetupException("The replacement receiver does not match the closed selection.");
            var check = await Process(Worker, quarantined ? rebindSenders[0].Arguments("check") :
                ["provider-check-personal-subscription", receiver, rebindReceiverPin.ToUpperInvariant()], token);
            if (check.Code != 0 || !check.Output.Split('\n', StringSplitOptions.TrimEntries).Contains(expected, StringComparer.Ordinal))
                throw new LocalSetupException("The current receiver evidence does not match the replacement qualification.");
            MacLocalPostgreSql.AcceptedAuthorRebind? accepted = null;
            if (acceptedAuthorArgs is ["--accepted-author-sha256", var acceptedPin])
            {
                if (!quarantined || !closed.ContainsKey("LOCAL_FIFTH_QUALIFICATION_QUARANTINE_FILE"))
                    throw new LocalSetupException("Accepted author rebinding requires all five qualification plans.");
                accepted = JsonSerializer.Deserialize<MacLocalPostgreSql.AcceptedAuthorRebind>(
                    ReadPinnedEngineeringFile(FilePath("engineering/accepted-author-rebind.json"), acceptedPin, 4096),
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)
                    { AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow });
                if (accepted is not { Valid: true } || accepted.Author.PreviousQualification == nextQualification)
                    throw new LocalSetupException("Invalid accepted author rebind proof.");
                var permit = await Process(Worker,
                    ["provider-check-consumed-personal-author", receiver, rebindReceiverPin.ToUpperInvariant(),
                        accepted.Author.Job.ToString("D"), accepted.Author.Dispatch.ToString("D"), accepted.Author.PermitSha256], token);
                if (permit.Code != 0)
                    throw new LocalSetupException("The original personal author permit could not be verified.");
            }
            PersonalOutputAdmission? mixed = null;
            if (quarantined && accepted is null && closed.TryGetValue("LOCAL_PERSONAL_OUTPUT_FILE", out var outputFile))
            {
                var output = JsonSerializer.Deserialize<PersonalOutputAdmission>(
                    ReadPinnedEngineeringFile(outputFile, closed["LOCAL_PERSONAL_OUTPUT_SHA256"], PersonalOutputAdmission.MaximumDocumentBytes),
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)
                    { AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow });
                if (output is { Version: 2 })
                    mixed = output;
            }
            if (quarantined)
            {
                await MacLocalPostgreSql.RebindQuarantinedSubscriptionSender(bin, Database, rebindBackup, deployment,
                    rebindWorkspaceId, rebindProvider, previousQualification, nextQualification, authority,
                    closed.ContainsKey("LOCAL_FIFTH_QUALIFICATION_QUARANTINE_FILE")
                        ? [ReadPlan("LOCAL_QUALIFICATION_QUARANTINE"), ReadPlan("LOCAL_ADDITIONAL_QUALIFICATION_QUARANTINE"), ReadPlan("LOCAL_THIRD_QUALIFICATION_QUARANTINE"), ReadPlan("LOCAL_FOURTH_QUALIFICATION_QUARANTINE"), ReadPlan("LOCAL_FIFTH_QUALIFICATION_QUARANTINE")]
                        : closed.ContainsKey("LOCAL_FOURTH_QUALIFICATION_QUARANTINE_FILE")
                        ? [ReadPlan("LOCAL_QUALIFICATION_QUARANTINE"), ReadPlan("LOCAL_ADDITIONAL_QUALIFICATION_QUARANTINE"), ReadPlan("LOCAL_THIRD_QUALIFICATION_QUARANTINE"), ReadPlan("LOCAL_FOURTH_QUALIFICATION_QUARANTINE")]
                        : closed.ContainsKey("LOCAL_THIRD_QUALIFICATION_QUARANTINE_FILE")
                        ? [ReadPlan("LOCAL_QUALIFICATION_QUARANTINE"), ReadPlan("LOCAL_ADDITIONAL_QUALIFICATION_QUARANTINE"), ReadPlan("LOCAL_THIRD_QUALIFICATION_QUARANTINE")]
                        : [ReadPlan("LOCAL_QUALIFICATION_QUARANTINE"), ReadPlan("LOCAL_ADDITIONAL_QUALIFICATION_QUARANTINE")], token, accepted, mixed);
            }
            else
                await MacLocalPostgreSql.RebindDisabledSubscriptionSender(bin, Database, rebindBackup, deployment, rebindWorkspaceId,
                    rebindProvider, previousQualification, nextQualification, authority, token);

            PersonalQualificationQuarantine ReadPlan(string prefix) =>
                JsonSerializer.Deserialize<PersonalQualificationQuarantine>(
                    ReadPinnedEngineeringFile(closed[prefix + "_FILE"], closed[prefix + "_SHA256"], 4096),
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)
                    { AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow })
                ?? throw new LocalSetupException("Invalid selected qualification quarantine.");
            Console.WriteLine("Verified replacement subscription qualification. Dispatch authority remains disabled.");
            return;
        }

        if (arguments is ["enroll-subscription-sender" or "prepare-subscription-login" or "enable-subscription-authority" or
            "withdraw-subscription-authority", var backup, var workspace, var provider, var qualification,
            var epoch, "--closed-sha256", var closedPin])
        {
            if (profileName is null || !Guid.TryParseExact(workspace, "D", out var workspaceId) ||
                !Guid.TryParseExact(epoch, "D", out var authorityEpoch) ||
                WorkerOwnsState() || MacLocalPostgreSql.HasPostmasterFile(Database) ||
                await JobLoaded(WorkerLabel, token) || await JobLoaded(DatabaseLabel, token) ||
                await JobLoaded(MeteredSenderLabel, token) || await JobLoaded(SubscriptionSenderLabel, token))
                throw new LocalSetupException("Subscription enrollment requires a stopped named personal installation.");
            var closedSettings = ReadEngineeringSettings(FilePath("engineering/selection.json"), closedPin, deployment, out var closedSenders);
            if (closedSettings.Any(pair => pair.Value == "enabled" &&
                    pair.Key is "ADMISSION" or "DISPATCH" or "LOCAL_ENGINEERING_APPLY" or "PUBLICATION"))
                throw new LocalSetupException("Subscription authority changes require a closed selection.");
            if (arguments[0] is "enable-subscription-authority" or "withdraw-subscription-authority")
            {
                var enable = arguments[0] == "enable-subscription-authority";
                if (enable)
                {
                    if (closedSenders is not [{ Kind: "subscription" } sender])
                        throw new LocalSetupException("Select only the pinned personal subscription receiver before enabling its database authority.");
                    var check = await Process(Worker, sender.Arguments("check"), token);
                    var authored = $"Personal subscription authority {provider} {qualification} {authorityEpoch:D}";
                    if (check.Code != 0 || !check.Output.Split('\n', StringSplitOptions.TrimEntries).Contains(authored, StringComparer.Ordinal))
                        throw new LocalSetupException("The current receiver evidence does not match the requested subscription authority.");
                }
                await MacLocalPostgreSql.SetSubscriptionAuthority(bin, Database, backup, deployment, workspaceId,
                    provider, qualification, authorityEpoch, rehearsal, enable, token);
                Console.WriteLine(enable ? "Verified exact subscription database authority. Profile remains stopped and closed." :
                    "Verified exact subscription authority withdrawal. Profile remains stopped and closed.");
                return;
            }
            if (closedSenders.Length != 0)
                throw new LocalSetupException("Prepare the subscription role and login before selecting the receiver.");
            if (arguments[0] == "prepare-subscription-login")
            {
                var path = Profile;
                foreach (var component in new[] { "engineering", "senders", "subscription" })
                {
                    path = Path.Combine(path, component);
                    if (!Directory.Exists(path) && new DirectoryInfo(path).LinkTarget is null)
                        Directory.CreateDirectory(path, PrivateDirectory);
                    RequirePrivateParent(new DirectoryInfo(path));
                    var ownership = await Process("/usr/bin/stat", ["-f", "%u:%Lp", path], token);
                    if (ownership.Code != 0 || ownership.Output.TrimEnd() != FormattableString.Invariant($"{user}:700"))
                        throw new LocalSetupException("The sender directory must be private to the local owner.");
                }
                await MacLocalPostgreSql.PrepareSubscriptionLogin(bin, Database, backup, deployment, workspaceId,
                    provider, qualification, authorityEpoch, rehearsal, path, token);
                Console.WriteLine("Verified scoped subscription TLS login. Dispatch authority remains disabled.");
            }
            else
            {
                await MacLocalPostgreSql.EnrollDisabledSubscriptionSender(bin, Database, backup, deployment,
                    workspaceId, provider, qualification, authorityEpoch, rehearsal, token);
                Console.WriteLine("Verified disabled subscription enrollment. Login and ingress remain closed.");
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
            // The window can stay open for hours, so stop must stay available. A practice setup
            // requested from the window therefore runs without this lock.
            owned.Dispose();
            while (true)
            {
                await OpenLocalPortal(workerPort, configuration?.Rehearsal == true, token);
                Task<bool>? setup = null;
                ComposeRequestedPractice(deployment, token, ref setup);
                // A setup that failed reopens the window, which shows the reason.
                if (setup is null || !await setup) break;
            }
            return;
        }
        if (arguments[0] == "stop")
        {
            await StopOwnedServices(bin, postgresPort, token);
            Console.WriteLine("Confluxor is stopped. The local database and private state are preserved.");
            return;
        }

        var switchBuild = arguments[0] == "switch-personal-build";
        var diagnostics = arguments is ["start", "--diagnostics"];
        var engineeringSetup = arguments is ["start", "--engineering-setup"];
        PersonalSender[]? senders = null;
        var engineering = arguments switch
        {
            ["start", "--engineering-profile", var selection, "--sha256", var pin] =>
                ReadEngineeringSettings(selection, pin, deployment, out senders),
            ["switch-personal-build", var selection, "--sha256", var pin] =>
                ReadEngineeringSettings(selection, pin, deployment, out senders),
            _ => null
        };
        var personalSenders = senders ?? [];
        if (rehearsal && !engineeringSetup && engineering is null)
            throw new LocalSetupException("The dedicated rehearsal database requires an explicit engineering setup or engineering profile.");
        var identity = arguments.Length >= 3 && arguments[1] == "--identity-file" ? arguments[2] : null;
        if (identity is not null && (!Path.IsPathFullyQualified(identity) ||
            new FileInfo(identity) is not { Exists: true, LinkTarget: null, Length: > 0 and <= 262144 }))
            throw new LocalSetupException("Select a readable absolute path to an approved identity profile.");
        if (!File.Exists(Worker) || new FileInfo(Worker).LinkTarget is not null)
            throw new LocalSetupException("The installed runtime Worker is missing.");

        var registration = identity is not null && arguments.Length == 5 ? ReadLocalRegistration(arguments[4], workerPort) : null;
        if (switchBuild && (profileName is null || personalSenders is not [{ Kind: "subscription", TransportPin: not null }]))
            throw new LocalSetupException("Switching to Build requires a named personal installation with one pinned subscription receiver.");
        if (!switchBuild && await JobLoaded(WorkerLabel, token))
            throw new LocalSetupException("Confluxor is already loaded. Run local status, or stop before making a configuration change.");
        if (!switchBuild && (WorkerOwnsState() || await JobLoaded(DatabaseLabel, token) || MacLocalPostgreSql.HasPostmasterFile(Database) ||
                    await JobLoaded(MeteredSenderLabel, token) || await JobLoaded(SubscriptionSenderLabel, token)))
            throw new LocalSetupException("An existing local process has not stopped. Run local stop before starting again.");

        // A closed start (no admission or dispatch) reaches only authenticated local recovery and
        // publication, so an expired provider grant must not block it. Opening inference re-checks strictly.
        var closedStart = !switchBuild && engineering is not null &&
            engineering.GetValueOrDefault("ADMISSION") == "disabled" && engineering.GetValueOrDefault("DISPATCH") == "disabled";
        foreach (var sender in personalSenders)
            if ((await Process(Worker, sender.Arguments(closedStart && sender.Kind == "subscription" ? "check-recovery" : "check"), token)).Code != 0)
                throw new LocalSetupException("The selected personal sender configuration is unavailable. Check its installation, qualification and credential bindings.");

        await MacLocalPostgreSql.Find(bin, token);
        if (diagnostics)
            ConfirmDiagnostics();
        if (identity is null)
            EnsureLocalAccount();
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
            ["CLARIFICATION_DB"] = rehearsal ? "portable-test-tls" : "portable",
            ["DB_HOST"] = Host,
            ["DB_PORT"] = postgresPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["DB_SECRET_DIRECTORY"] = FilePath("runtime"),
            ["DB_CA_FILE"] = FilePath("postgres-ca.pem"),
            ["GOVERNANCE_DEPLOYMENT_ID"] = deployment.ToString("D"),
            ["ADMISSION"] = diagnostics ? "enabled" : "disabled",
            ["DISPATCH"] = diagnostics ? "enabled" : "disabled",
            ["PUBLICATION"] = "disabled",
        };
        if (engineeringSetup || engineering is not null)
            settings["ENGINEERING_PROJECTS"] = "personal-and-shared";
        if (engineering is not null)
            foreach (var (key, value) in engineering)
                settings[key] = value;
        if (diagnostics)
            settings["LOCAL_DIAGNOSTICS"] = "enabled";
        if (identity is null)
        {
            settings["LOCAL_IDENTITY_DIRECTORY"] = Profile;
            settings["LOCAL_IDENTITY_MODE"] = "account";
        }
        else
            settings["IDENTITY_FILE"] = identity;
        if (settings["PORTAL"] != "disabled")
            settings["CONSOLE_ASSETS"] = Path.Combine(release, "console");
        var environment = settings.ToDictionary(item => item.Key == "ENGINEERING_GATEWAY_TRUST_KEY" ? "CONFLUXOR_" + item.Key :
            "CONFLUXOR_MANAGEMENT_" + item.Key, item => item.Value);
        if (switchBuild)
        {
            await SwitchPersonalBuild(bin, postgresPort, workerPort, personalSenders[0], environment, token);
            Console.WriteLine($"Confluxor Build is ready at https://{Host}:{workerPort}.");
            return;
        }

        var databaseProfile = WriteAgent(DatabaseLabel, [Path.Combine(bin, "postgres"), "-D", Database]);
        var workerProfile = WriteAgent(WorkerLabel, [Worker, "manage"], environment, FilePath("management.frames"));
        try
        {
            await Bootstrap(databaseProfile, "PostgreSQL", token);
            await MacLocalPostgreSql.WaitForPostmasterReady(Database, postgresPort, token);
            await MacLocalPostgreSql.VerifyRuntime(Profile, postgresPort, token, wait: true, rehearsal: rehearsal);
            foreach (var sender in personalSenders)
            {
                var senderProfile = WriteAgent(sender.Label, [Worker, .. sender.Arguments("serve")]);
                await Bootstrap(senderProfile, sender.Label, token);
                if (!(await InspectJob(sender.Label, token)).Loaded)
                    throw new LocalSetupException("The selected personal sender launchd job is unavailable.");
            }
            await Bootstrap(workerProfile, "Confluxor", token);
            await WaitForWorker(workerPort, token, engineering?.ContainsKey("LOCAL_PROVISIONING_FILE") == true);
            foreach (var sender in personalSenders)
                if ((await InspectJob(sender.Label, token)).Process?.IsRunning() != true)
                    throw new LocalSetupException("The selected personal sender did not stay running. Inspect its private log.");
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
            var selector = profileName is null ? "" : " --profile " + profileName;
            Console.WriteLine($"Open the local CLI with confluxor local{selector}.");
            if (settings["PORTAL"] != "disabled")
                Console.WriteLine("To use the guided portal, choose Open the personal portal in local-setup.command.");
            Console.WriteLine("For the first personal-workspace claim, add --owner bootstrap to the local command.");
            Console.WriteLine("Run bootstrap status, then bootstrap personal-workspace OPERATION OWNER DISPLAY_NAME in the CLI.");
        }
        else
        {
            Console.WriteLine("Sign in through your configured issuer, then claim the personal workspace.");
        }
        if (diagnostics)
            Console.WriteLine("Diagnostic queue available through local diagnostic. Funding and publication are closed.");
        if (engineering is null)
            Console.WriteLine("Inference remains disabled.");
    }

    private FileStream HoldInstallation()
    {
        try { return new FileStream(Path.Combine(root, "installation"), FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) when (error.GetType() == typeof(IOException))
        {
            throw new LocalSetupException("Another local setup command is using this profile. Wait for it to finish, then try again.");
        }
    }

    private enum StatusState { Ok, Stopped, Info, Problem }

    private sealed record StatusLine(string Component, StatusState State, string Detail, string? Code = null, string? Next = null, string? Cause = null);

    // Codes are stable. Details name files and services, never their content.
    [SupportedOSPlatform("macos")]
    private async Task WriteStatus(CancellationToken token)
    {
        var lines = new List<StatusLine>();
        var profile = await ReadStatusProfile(lines, token);
        if (profile is { Prepared: true })
            await ReadStatusServices(lines, profile.Value.Configuration, token);

        Console.WriteLine($"Local status for {(profileName is null ? "the default profile" : "profile " + profileName)}");
        foreach (var line in lines)
        {
            Console.WriteLine($"[{line.State.ToString().ToLowerInvariant()}] {line.Component}: {line.Detail}" +
                (line.Code is null ? "" : $" ({line.Code})"));
            if (line.Cause is not null) Console.WriteLine($"    Cause: {line.Cause}");
            if (line.Next is not null) Console.WriteLine($"    Next: {line.Next}");
        }

        var problems = lines.Where(line => line.State == StatusState.Problem).ToArray();
        // A damaged file must not hide that the services are cleanly stopped, nor the reverse.
        var stopped = lines.Count(line => line is { Component: "Worker" or "PostgreSQL", State: StatusState.Stopped }) == 2 &&
            !lines.Any(line => line.Component.EndsWith("sender", StringComparison.Ordinal));
        if (problems.Length != 0)
            throw new LocalSetupException($"Local status found {problems.Length} problem{(problems.Length == 1 ? "" : "s")}, starting with {problems[0].Code}. " +
                (stopped ? "The services are stopped." : "The services are not confirmed stopped, so do not take a backup yet."));
        Console.WriteLine(lines.Any(line => line is { Component: "Worker", State: StatusState.Ok })
            ? $"Confluxor is ready at https://{Host}:{profile!.Value.Configuration!.Value.WorkerPort}."
            : $"Local installation prepared and stopped. State is in {root}.");
    }

    [SupportedOSPlatform("macos")]
    private async Task<(bool Prepared, (string Bin, int PostgresPort, int WorkerPort, bool Rehearsal)? Configuration)?> ReadStatusProfile(
        List<StatusLine> lines, CancellationToken token)
    {
        void Problem(string component, string code, string detail, string next, Exception? error = null) =>
            lines.Add(new(component, StatusState.Problem, detail, code, next, StatusCause(error)));

        try
        {
            if (profileName is not null) await ValidateNamedDirectories(createContainer: false, token);
        }
        catch (Exception error) when (StatusFailure(error))
        {
            Problem("Profile", "PROFILE_PERMISSIONS", error is LocalSetupException ? error.Message : "The profile directories could not be checked.",
                "Restore your ownership and mode 0700 on the profile directories.", error);
            return null;
        }
        if (!Directory.Exists(root))
        {
            Problem("Profile", "PROFILE_NOT_FOUND", "No local installation exists for this profile.",
                "Check the profile name. To create this profile, run local prepare.");
            return null;
        }
        try
        {
            if (ReadInstallationMarker(PostgreSqlMountedCredential.Read(root, "installation", token), profileName) is null)
            {
                Problem("Profile", "PROFILE_MISMATCH", "The installation marker does not match the selected profile.",
                    "Select the profile this directory was prepared for. Do not edit the marker.");
                return null;
            }
        }
        catch (Exception error) when (StatusFailure(error))
        {
            Problem("Profile", "PROFILE_MARKER_UNREADABLE", "The private installation marker is missing or its permissions are not owner-only.",
                "Restore the installation file in the profile directory with mode 0600.", error);
            return null;
        }
        lines.Add(new("Profile", StatusState.Ok, "The installation marker matches."));

        try
        {
            if (ReadConfiguration() is { } configuration)
            {
                lines.Add(new("Configuration", StatusState.Ok, "The prepared settings are valid."));
                return (true, configuration);
            }
            var interrupted = Directory.Exists(Profile) || File.Exists(Profile);
            Problem("Configuration", "CONFIGURATION_INCOMPLETE", "Preparation did not finish.", interrupted
                ? "Keep this profile as it is and prepare a new profile under another name."
                : "Run local prepare again. Earlier attempts are kept.");
            return (interrupted, null);
        }
        catch (Exception error) when (StatusFailure(error))
        {
            Problem("Configuration", "CONFIGURATION_INVALID", "The local-settings file is damaged, unreadable or does not match the database directory.",
                "Restore local-settings from a backup of this profile with mode 0600.", error);
            return (true, null);
        }
    }

    [SupportedOSPlatform("macos")]
    private async Task ReadStatusServices(List<StatusLine> lines,
        (string Bin, int PostgresPort, int WorkerPort, bool Rehearsal)? configuration, CancellationToken token)
    {
        void Problem(string component, string code, string detail, string next, Exception? error = null) =>
            lines.Add(new(component, StatusState.Problem, detail, code, next, StatusCause(error)));

        string[] credentials = ["management.frames", "runtime/" + MacLocalPostgreSql.RuntimeCredential(configuration?.Rehearsal == true)];
        string[] certificates = ["management.pem", "management.key", "management-ca.pem", "postgres-ca.pem"];
        var privateFiles = StatusFiles("Files", "FILES", configuration is null ? credentials[..1] : credentials);
        if (privateFiles) lines.Add(new("Files", StatusState.Ok, "The private files have owner-only access."));
        var trust = StatusFiles("TLS files", "TLS_FILE", certificates) && StatusCertificate();
        if (!Executable(Worker))
            Problem("Runtime", "RUNTIME_MISSING", "The installed runtime Worker is missing or cannot run.", "Reinstall the Confluxor runtime. The profile data stays in place.");

        // Without the desktop session launchd reports every job as absent, which must not look like stopped.
        if ((await Process(Launchctl, ["print", Domain], token)).Code != 0)
        {
            Problem("Services", "SESSION_UNAVAILABLE", "The services could not be checked without a macOS desktop session.",
                "Sign in to the macOS desktop with this account, then check again.");
            return;
        }

        var worker = await StatusJob("Worker", "WORKER", WorkerLabel);
        var workerRunning = worker?.Process?.IsRunning() == true;
        var workerLoaded = worker?.Loaded == true;
        if (worker is not null)
        {
            bool? holdsState = null;
            try { holdsState = WorkerOwnsState(); }
            catch (Exception error) when (StatusFailure(error))
            {
                Problem("Worker", "WORKER_STATE_UNREADABLE", "The Worker state lock could not be checked.", "Restore your ownership and mode 0700 on the profile's state directory.", error);
            }
            if (workerRunning)
                lines.Add(new("Worker", StatusState.Ok, "The process is running."));
            else if (holdsState == true)
                Problem("Worker", "WORKER_LINGERING", "A process outside launchd still holds this profile's Worker state.",
                    $"Find it with: /usr/sbin/lsof {ShellQuote(FilePath("state/management.lock"))}. If it is this profile's Confluxor.Worker, ask it to quit with kill -TERM and its process ID, then run local stop.");
            else if (workerLoaded)
                Problem("Worker", "WORKER_NOT_RUNNING", "The launchd job is loaded but has no running process.",
                    $"Read {WorkerLabel}.log in the profile directory for the cause, then run local stop and local start.");
            else if (holdsState == false)
                lines.Add(new("Worker", StatusState.Stopped, "Not running."));
        }

        var databaseRunning = await StatusDatabase(workerRunning);
        foreach (var (name, label) in new[] { ("Metered sender", MeteredSenderLabel), ("Subscription sender", SubscriptionSenderLabel) })
        {
            if (await StatusJob(name, "SENDER", label) is not { Loaded: true } sender) continue;
            if (sender.Process?.IsRunning() != true)
                Problem(name, "SENDER_NOT_RUNNING", "The launchd job is loaded but has no running process.",
                    $"Read {label}.log in the profile directory for the cause, then run local stop and start again.");
            else if (!workerLoaded && worker is not null)
                Problem(name, "SENDER_WITHOUT_WORKER", "The sender is running without the Worker.", "Run local stop, then start again.");
            else lines.Add(new(name, StatusState.Ok, "The process is running."));
        }

        if (databaseRunning && worker is { Loaded: false } && lines.All(line => line.Code != "WORKER_LINGERING"))
            Problem("Worker", "WORKER_MISSING", "PostgreSQL is running without the Worker.", "Run local stop, then local start.");
        if (!workerRunning)
        {
            lines.Add(new("HTTPS", StatusState.Info, "Not checked because the Worker is not running."));
            return;
        }
        if (configuration is { } selected && trust && Executable(Worker))
            await StatusHttps(selected.WorkerPort);
        else
            lines.Add(new("HTTPS", StatusState.Info, "Not checked because of the problems above."));
        try
        {
            var account = ProfileSetting("LOCAL_IDENTITY_DIRECTORY", Profile);
            lines.Add(new("Identity", StatusState.Info, account ? "Uses your macOS account." : "Uses a configured identity issuer."));
            lines.Add(new("Portal", StatusState.Info, account && Executable(Portal) && Directory.Exists(Path.Combine(release, "console"))
                ? "Available from local setup." : "Not available for this start."));
            lines.Add(new("Engineering", StatusState.Info, ProfileSetting("ADMISSION", "enabled") && ProfileSetting("DISPATCH", "enabled")
                ? "New runs are allowed. Provider and funding readiness are not checked here."
                : "Closed. New runs cannot start until an approved engineering selection is started."));
        }
        catch (Exception error) when (StatusFailure(error))
        {
            Problem("Identity", "SERVICE_SETTINGS_UNREADABLE", "The settings of the running Worker could not be read.",
                "Run local stop and start again to write them again.", error);
        }

        bool StatusFiles(string component, string code, string[] names)
        {
            var valid = true;
            foreach (var name in names)
            {
                var path = FilePath(name);
                if (!File.Exists(path))
                    Problem(component, code + "_MISSING", $"{name} is missing from the profile directory.", $"Restore {name} from a backup of this profile with mode 0600.");
                else if (!Private(path))
                    Problem(component, code + "_PERMISSIONS", $"{name} is empty, unreadable or not limited to your account.", $"Restore your ownership and mode 0600 on {name}, and mode 0700 on its directory.");
                else continue;
                valid = false;
            }
            return valid;
        }

        static bool Private(string path)
        {
            try { VerifyPrivateFile(path, 32768, text: false); return true; }
            catch (Exception error) when (StatusFailure(error)) { return false; }
        }

        bool StatusCertificate()
        {
            try
            {
                using var certificate = X509Certificate2.CreateFromPem(VerifyPrivateFile(FilePath("management.pem"), 32768));
                using var anchor = X509Certificate2.CreateFromPem(VerifyPrivateFile(FilePath("management-ca.pem"), 32768));
                using var key = RSA.Create();
                key.ImportFromPem(VerifyPrivateFile(FilePath("management.key"), 32768));
                using var chain = new X509Chain { ChainPolicy = StatusTrust(anchor) };
                using var certified = certificate.GetRSAPublicKey();
                var now = DateTime.Now;
                if (now < certificate.NotBefore || now > certificate.NotAfter || now > anchor.NotAfter)
                    Problem("TLS files", "TLS_EXPIRED", string.Create(CultureInfo.InvariantCulture,
                        $"The management certificate is valid only from {certificate.NotBefore:yyyy-MM-dd} to {certificate.NotAfter:yyyy-MM-dd}."),
                        "Check the date on this Mac. If the certificate has expired, keep the profile and ask the maintainer. This version has no renewal command.");
                else if (certified is null || !certified.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(key.ExportSubjectPublicKeyInfo()) || !chain.Build(certificate))
                    Invalid();
                else
                {
                    lines.Add(new("TLS files", StatusState.Ok, string.Create(CultureInfo.InvariantCulture,
                        $"The management certificate is valid until {certificate.NotAfter:yyyy-MM-dd}.")));
                    return true;
                }
            }
            catch (Exception error) when (StatusFailure(error)) { Invalid(error); }
            return false;

            void Invalid(Exception? error = null) => Problem("TLS files", "TLS_INVALID", "The management certificate, key and trust anchor do not belong together.",
                "Restore management.pem, management.key and management-ca.pem together from one backup of this profile.", error);
        }

        async Task<(bool Loaded, ProcessIdentity? Process)?> StatusJob(string component, string code, string label)
        {
            try { return await InspectJob(label, token); }
            catch (Exception error) when (StatusFailure(error))
            {
                Problem(component, code + "_FOREIGN", error is LocalSetupException ? error.Message : "The launchd job could not be inspected.",
                    $"Review it with: launchctl print {Domain}/{label}. Do not start or stop this profile until its origin is clear.", error);
                return null;
            }
        }

        async Task<bool> StatusDatabase(bool required)
        {
            const string component = "PostgreSQL";
            if (await StatusJob(component, "POSTGRESQL", DatabaseLabel) is not { } job) return false;
            ProcessIdentity? postmaster = null;
            var recorded = false;
            try
            {
                recorded = MacLocalPostgreSql.HasPostmasterFile(Database);
                if (recorded && configuration is { } selected && MacLocalPostgreSql.ReadPostmasterFile(Database) is { } record)
                {
                    var pid = MacLocalPostgreSql.ParsePostmasterPid(record, Database, selected.PostgresPort);
                    // PostgreSQL records its start time. A later process can reuse the same ID.
                    if (ProcessIdentity.Observe(pid) is { } live && long.TryParse(record.Split('\n')[2], NumberStyles.None, CultureInfo.InvariantCulture, out var started) &&
                        Math.Abs(new DateTimeOffset(live.Started).ToUnixTimeSeconds() - started) <= 5)
                        postmaster = live;
                }
            }
            catch (Exception error) when (StatusFailure(error))
            {
                Problem(component, "POSTGRESQL_UNVERIFIED", "The PostgreSQL PID file does not identify this profile's database.",
                    "Keep the database directory unchanged and restore the matching local-settings and postgres directory from one backup.", error);
                return false;
            }

            if (recorded && configuration is null)
            {
                Problem(component, "POSTGRESQL_UNVERIFIED", "PostgreSQL may be running. It cannot be identified without valid settings.",
                    "Repair the configuration first.");
                return false;
            }
            if (job.Process is { } managed && managed.IsRunning())
            {
                if (postmaster != managed)
                {
                    Problem(component, "POSTGRESQL_UNVERIFIED", "The launchd process and the database PID file do not match.",
                        $"Read {DatabaseLabel}.log in the profile directory. If PostgreSQL has only just started, wait a few seconds first.");
                    return false;
                }
                try
                {
                    await MacLocalPostgreSql.VerifyRuntime(Profile, configuration!.Value.PostgresPort, token, wait: false, rehearsal: configuration.Value.Rehearsal);
                    lines.Add(new(component, StatusState.Ok, "Running. The TLS connection and runtime access were verified."));
                }
                catch (Exception error) when (StatusFailure(error))
                {
                    Problem(component, "POSTGRESQL_CHECK_FAILED", error is LocalSetupException ? error.Message : "The runtime connection could not be verified.",
                        $"Read {DatabaseLabel}.log in the profile directory for the matching error.", error);
                }
                return true;
            }
            var tool = configuration is { } prepared ? $"LC_ALL=C {ShellQuote(Path.Combine(prepared.Bin, "pg_ctl"))} -D {ShellQuote(Database)}" : "";
            if (postmaster is not null)
            {
                Problem(component, "POSTGRESQL_LINGERING", "PostgreSQL is running outside launchd.",
                    $"Close the Worker first if it is still running. Then run: {tool} -m smart -w stop");
                return false;
            }
            if (recorded)
                Problem(component, "POSTGRESQL_STALE_PID", "PostgreSQL is not running but its PID file remains, for example after a crash or power loss.",
                    $"Do not delete the file. Let PostgreSQL recover and close cleanly. Run: {tool} -w start && {tool} -m smart -w stop");
            else if (job.Loaded || required)
                Problem(component, "POSTGRESQL_NOT_RUNNING", required ? "The Worker needs PostgreSQL, but it is not running." : "The launchd job is loaded but has no running process.",
                    $"Read {DatabaseLabel}.log in the profile directory for the cause, then run local stop and local start.");
            else lines.Add(new(component, StatusState.Stopped, "Not running."));
            return false;
        }

        async Task StatusHttps(int port)
        {
            const string component = "HTTPS";
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(3));
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port, deadline.Token);
            }
            catch (Exception error) when (error is SocketException or OperationCanceledException && !token.IsCancellationRequested)
            {
                Problem(component, "HTTPS_UNREACHABLE", $"Nothing accepts connections on {Host}:{port}.",
                    $"If Confluxor has only just started, wait a few seconds. Otherwise read {WorkerLabel}.log in the profile directory.", error);
                return;
            }
            var ready = await Process(Worker, ["ready"], token, environment: ReadinessEnvironment(port));
            if (ready.Code == 0)
                lines.Add(new(component, StatusState.Ok, "The listener is trusted and ready."));
            else if (await ProbeListener(port) is var (untrusted, failure) && untrusted)
                Problem(component, "HTTPS_UNTRUSTED", "The listener does not present this profile's certificate.",
                    $"Another program may be using the port. Find it with: /usr/sbin/lsof -nP -iTCP:{port} -sTCP:LISTEN", failure);
            else
                Problem(component, "HTTPS_NOT_READY", "The Worker is running but does not report ready.",
                    $"Correct any PostgreSQL problem above first. Otherwise read {WorkerLabel}.log in the profile directory.", failure);
        }

        async Task<(bool Untrusted, Exception? Failure)> ProbeListener(int port)
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(3));
                using var anchor = X509Certificate2.CreateFromPem(VerifyPrivateFile(FilePath("management-ca.pem"), 32768));
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port, deadline.Token);
                await using var secure = new SslStream(client.GetStream());
                await secure.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = Host, CertificateChainPolicy = StatusTrust(anchor)
                }, deadline.Token);
                return (false, null);
            }
            catch (AuthenticationException error) { return (true, error); }
            catch (Exception error) when (StatusFailure(error) || error is OperationCanceledException && !token.IsCancellationRequested) { return (false, error); }
        }
    }

    private static X509ChainPolicy StatusTrust(X509Certificate2 anchor) => new()
    {
        TrustMode = X509ChainTrustMode.CustomRootTrust, CustomTrustStore = { anchor },
        RevocationMode = X509RevocationMode.NoCheck, DisableCertificateDownloads = true
    };

    // Type and code only. An exception message can hold paths or file content.
    private static string? StatusCause(Exception? error)
    {
        // The text of a local setup exception is our own. Only an exception behind it adds a cause.
        if (error is LocalSetupException) error = error.InnerException;
        if (error is null) return null;
        for (var cause = error; ; cause = cause.InnerException)
        {
            if (MacLocalPostgreSql.ServerErrorCode(cause) is { } state) return $"{cause.GetType().Name}, {state}";
            if (cause is SocketException socket) return $"{nameof(SocketException)}, {socket.SocketErrorCode}";
            if (cause is Win32Exception system) return string.Create(CultureInfo.InvariantCulture, $"{system.GetType().Name}, {system.NativeErrorCode}");
            if (cause.InnerException is null) return string.Create(CultureInfo.InvariantCulture, $"{cause.GetType().Name}, 0x{cause.HResult:X8}");
        }
    }

    private static bool StatusFailure(Exception error) => error is LocalSetupException or IOException or UnauthorizedAccessException or
        InvalidOperationException or CryptographicException or SocketException or Win32Exception or JsonException or
        System.Xml.XmlException or ArgumentException;

    private bool ProfileSetting(string key, string expected)
    {
        var path = FilePath(WorkerLabel + ".plist");
        // A managed personal selection adds pinned settings to the persisted job.
        var bytes = new byte[65537];
        var size = PostgreSqlMountedCredential.ReadListenerKey(path, bytes);
        var settings = Value(XDocument.Parse(Utf8.GetString(bytes, 0, size)).Root?.Element("dict"), "EnvironmentVariables");
        return Value(settings, "CONFLUXOR_MANAGEMENT_" + key) is { } value && value.Name == "string" && value.Value == expected;

        static XElement? Value(XElement? dictionary, string name) =>
            dictionary?.Elements("key").SingleOrDefault(item => item.Value == name)?.ElementsAfterSelf().FirstOrDefault();
    }

    [SupportedOSPlatform("macos")]
    private async Task SwitchPersonalBuild(string bin, int postgresPort, int workerPort, PersonalSender sender,
        Dictionary<string, string> environment, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(70));
        var stop = deadline.Token;
        var worker = await Observe(WorkerLabel, Worker, [Worker, "manage"]);
        var database = await Observe(DatabaseLabel, Path.Combine(bin, "postgres"), [Path.Combine(bin, "postgres"), "-D", Database]);
        var receiver = await Observe(sender.Label, Worker, [Worker, .. sender.Arguments("serve")]);
        var current = JobBlock(worker.Description, "environment").Select(line => line.Split(" => ", 2, StringSplitOptions.None))
            .Where(pair => pair[0].StartsWith("CONFLUXOR_", StringComparison.Ordinal))
            .ToDictionary(pair => pair[0], pair => pair.Length == 2 ? pair[1] : "", StringComparer.Ordinal);
        if (!PersonalBuildTransitionAllowed(current, environment) ||
            await JobLoaded(MeteredSenderLabel, stop) ||
            MacLocalPostgreSql.ReadPostmasterPid(Database, postgresPort) != database.Identity.Id ||
            new[] { worker.Identity.Id, database.Identity.Id, receiver.Identity.Id }.Distinct().Count() != 3)
            throw new LocalSetupException("The running closed pre-submit installation does not match the selected personal Build.");

        await Bootout(WorkerLabel, stop);
        try
        {
            await WaitUntilStopped(() => worker.Identity.IsRunning() || WorkerOwnsState(), stop);
            if (await JobLoaded(WorkerLabel, stop))
                throw new LocalSetupException("The previous private management job remains loaded.");
            await RequireUnchangedServices(stop);
            var profile = WriteAgent(WorkerLabel, [Worker, "manage"], environment, FilePath("management.frames"));
            await Bootstrap(profile, "Confluxor", stop);
            // Build startup can await durable provisioning and executor reconciliation before binding HTTPS.
            await WaitForWorker(workerPort, stop, provisioningSelected: true, buildStartup: true);
            await RequireUnchangedServices(stop);
        }
        catch
        {
            // Leave the unchanged receiver and database in place for original-operation readback.
            await Bootout(WorkerLabel, CancellationToken.None);
            throw;
        }

        async Task RequireUnchangedServices(CancellationToken cancellation)
        {
            if ((await InspectJob(sender.Label, cancellation)).Process != receiver.Identity ||
                (await InspectJob(DatabaseLabel, cancellation)).Process != database.Identity ||
                MacLocalPostgreSql.ReadPostmasterPid(Database, postgresPort) != database.Identity.Id ||
                await JobLoaded(MeteredSenderLabel, cancellation))
                throw new LocalSetupException("A retained personal service changed during the Build transition.");
        }

        async Task<(ProcessIdentity Identity, string Description)> Observe(string label, string executable, string[] arguments)
        {
            var view = await Process(Launchctl, ["print", $"{Domain}/{label}"], stop);
            if (view.Code != 0 || OwnedJobPid(view.Output, FilePath(label + ".plist")) is not { } pid ||
                ProcessIdentity.Observe(pid) is not { } identity ||
                !JobBlock(view.Output, "arguments").SequenceEqual(arguments, StringComparer.Ordinal))
                throw new LocalSetupException("A required personal job is missing or its loaded arguments differ.");
            var process = await Process("/bin/ps", ["-p", pid.ToString(CultureInfo.InvariantCulture), "-o", "uid=", "-o", "comm="], stop);
            var fields = process.Output.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (process.Code != 0 || fields is not [var uid, var image] ||
                uid != user.ToString(CultureInfo.InvariantCulture) || image.TrimStart() != executable ||
                !identity.IsRunning())
                throw new LocalSetupException("A required personal job has an unexpected owner or executable.");
            return (identity, view.Output);
        }
    }

    private static IEnumerable<string> JobBlock(string output, string name) =>
        output.Split('\n').Select(line => line.Trim())
            .SkipWhile(line => line != name + " = {").Skip(1).TakeWhile(line => line != "}");

    internal static bool PersonalBuildTransitionAllowed(IReadOnlyDictionary<string, string> current,
        IReadOnlyDictionary<string, string> next)
    {
        const string prefix = "CONFLUXOR_MANAGEMENT_";
        var changes = new HashSet<string>(new[]
        {
            "LOCAL_ENGINEERING_PRE_SUBMIT", "LOCAL_QUALIFICATION_FILE", "LOCAL_QUALIFICATION_SHA256",
            "LOCAL_BUILD_FILE", "LOCAL_BUILD_SHA256", "LOCAL_SOURCE_POLICY_DIR", "PROFILE_POLICY_SHA256",
            "ADMISSION", "DISPATCH"
        }.Select(key => prefix + key), StringComparer.Ordinal);
        return current.GetValueOrDefault(prefix + "LOCAL_ENGINEERING_PRE_SUBMIT") == "enabled" &&
            current.GetValueOrDefault(prefix + "LOCAL_IDENTITY_MODE") == "account" &&
            current.ContainsKey(prefix + "LOCAL_PERSONAL_CATALOGUE_SETTINGS_SHA256") &&
            current.GetValueOrDefault(prefix + "ADMISSION") == "disabled" &&
            current.GetValueOrDefault(prefix + "DISPATCH") == "disabled" &&
            current.GetValueOrDefault(prefix + "PUBLICATION") == "disabled" &&
            !current.ContainsKey(prefix + "LOCAL_BUILD_FILE") &&
            !next.ContainsKey(prefix + "LOCAL_ENGINEERING_PRE_SUBMIT") &&
            !next.ContainsKey(prefix + "LOCAL_QUALIFICATION_FILE") &&
            next.ContainsKey(prefix + "LOCAL_BUILD_FILE") &&
            next.GetValueOrDefault(prefix + "ADMISSION") == next.GetValueOrDefault(prefix + "DISPATCH") &&
            current.Where(pair => !changes.Contains(pair.Key)).OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .SequenceEqual(next.Where(pair => !changes.Contains(pair.Key)).OrderBy(pair => pair.Key, StringComparer.Ordinal));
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

    private async Task OpenLocalPortal(int port, bool rehearsal, CancellationToken token)
    {
        var start = new ProcessStartInfo(Portal) { UseShellExecute = false };
        start.Environment.Clear();
        start.Environment["PATH"] = "/usr/bin:/bin";
        start.ArgumentList.Add(FormattableString.Invariant($"https://{Host}:{port}/"));
        start.ArgumentList.Add(FilePath("management-ca.pem"));
        if (profileName is not null)
            start.ArgumentList.Add(profileName);
        var answers = false;
        AddPracticeArguments(rehearsal, start.ArgumentList, ref answers);
        AddProjectSetupArguments(rehearsal, start.ArgumentList, ref answers);
        start.RedirectStandardOutput = answers;
        using var process = System.Diagnostics.Process.Start(start)
            ?? throw new LocalSetupException("The Confluxor local portal could not open.");
        var output = answers ? process.StandardOutput.ReadToEndAsync(token) : null;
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
        if (output is null) return;
        var answer = await output;
        TakePracticeAnswer(answer);
        TakeProjectSetupAnswer(answer);
    }

    // MacLocalPractice.cs implements these. A build without that file offers no practice run.
    partial void AddPracticeArguments(bool rehearsal, Collection<string> arguments, ref bool answers);
    partial void TakePracticeAnswer(string output);
    partial void ComposeRequestedPractice(Guid deployment, CancellationToken token, ref Task<bool>? setup);
    partial void TakePracticeRestart(ref string[]? start, ref Func<CancellationToken, Task>? afterStart);
    // MacLocalProjectSetup.cs implements these.
    partial void AddProjectSetupArguments(bool rehearsal, Collection<string> arguments, ref bool answers);
    partial void TakeProjectSetupAnswer(string output);
    partial void RestartForProjectSetup(Func<string[], Task> run, ref Task? restart);

    [SupportedOSPlatform("macos")]
    private void EnsureLocalAccount()
    {
        if (Present(FilePath("identity-enrolled")) || Present(FilePath("identity-key")) || Present(FilePath("identity-public")))
            throw new LocalSetupException("This profile retains a prior owner enrollment. Preserve it and select a fresh personal profile.");
        var credential = FilePath(".confluxor-account-proof");
        var enrolled = FilePath("local-account-enrolled");
        if (!Present(credential) && !Present(enrolled))
        {
            var secret = RandomSecret();
            WritePrivate(enrolled, Fingerprint(secret));
            WritePrivate(credential, secret);
            return;
        }
        if (!Present(enrolled) || !Present(credential))
            throw new LocalSetupException("The local account enrollment is incomplete. Preserve the profile for recovery.");
        var current = VerifyPrivateFile(credential, 64);
        if (current.Length != 64 || !current.All(char.IsAsciiHexDigitLower) ||
            VerifyPrivateFile(enrolled, 64) != Fingerprint(current))
            throw new LocalSetupException("The local account enrollment was withdrawn or changed. Preserve the profile for recovery.");

        static bool Present(string path) => File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null;
        static string Fingerprint(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(secret)));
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

    private sealed record PersonalSender(string Label, string Kind, string Directory, string Pin, string? TransportPin)
    {
        internal string[] Arguments(string action) => TransportPin is null
            ? [$"provider-{action}-personal-{Kind}", Directory, Pin]
            : [$"provider-{action}-personal-{Kind}", Directory, Pin, "--transport-sha256", TransportPin];
    }

    private Dictionary<string, string> ReadEngineeringSettings(string path, string pin, Guid deployment,
        out PersonalSender[] personalSenders)
    {
        var directory = FilePath("engineering");
        var selection = Path.Combine(directory, "selection.json");
        if (path != selection)
            throw new LocalSetupException("Select engineering/selection.json from the active Confluxor profile.");
        using var document = JsonDocument.Parse(ReadPinnedEngineeringFile(path, pin, 8192),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        var configuration = document.RootElement;
        if (configuration.ValueKind != JsonValueKind.Object ||
            configuration.EnumerateObject().Any(property => property.Name is not
                ("version" or "installation" or "admission" or "dispatch" or "guardedApply" or "preSubmit" or
                "catalogSha256" or "profilePolicySha256" or "localBuildSha256" or "gatewayTrustKeySha256" or "provisioningSha256" or
                "qualificationSha256" or "qualificationQuarantineSha256" or "additionalQualificationQuarantineSha256" or "thirdQualificationQuarantineSha256" or "fourthQualificationQuarantineSha256" or "fifthQualificationQuarantineSha256" or "personalOutputSha256" or "subscriptionTransportSha256" or
                "managedSha256" or "personalSenders" or "subscriptionIngressPredecessorSha256")) ||
            !configuration.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var actualVersion) || actualVersion != 1 ||
            String("installation") != deployment.ToString("D"))
            throw new LocalSetupException("The pinned engineering selection does not match this installation.");

        var settings = new Dictionary<string, string>
        {
            ["LOCAL_ENGINEERING"] = "enabled",
            ["ADMISSION"] = Flag("admission") ? "enabled" : "disabled",
            ["DISPATCH"] = Flag("dispatch") ? "enabled" : "disabled",
            ["ENGINEERING_FILE"] = Path.Combine(directory, "catalog.json"),
            ["LOCAL_ENGINEERING_CATALOG_SHA256"] = RequiredPin("catalogSha256"),
            ["PROFILE_POLICY_FILE"] = Path.Combine(directory, "profiles.json"),
            ["PROFILE_POLICY_SHA256"] = RequiredPin("profilePolicySha256"),
        };
        if (String("provisioningSha256") is { } provisioningPin)
        {
            var provisioning = Path.Combine(directory, "provisioning.json");
            _ = ReadPinnedEngineeringFile(provisioning, provisioningPin, 32768);
            settings["LOCAL_PROVISIONING_FILE"] = provisioning;
            settings["LOCAL_PROVISIONING_SHA256"] = provisioningPin;
        }
        else if (settings["ADMISSION"] == "enabled" || settings["DISPATCH"] == "enabled")
            throw new LocalSetupException("Before opening engineering effects, supply a pinned engineering/provisioning.json with an explicit member allowance and bounded compute limits.");
        if (String("localBuildSha256") is { } buildPin)
        {
            settings["LOCAL_SOURCE_POLICY_DIR"] = Path.Combine(directory, "sources");
            settings["LOCAL_SOURCE_ARTIFACT_DIR"] = Path.Combine(directory, "artifacts");
            settings["LOCAL_BUILD_FILE"] = Path.Combine(directory, "build.json");
            settings["LOCAL_BUILD_SHA256"] = buildPin;
            _ = ReadPinnedEngineeringFile(settings["LOCAL_BUILD_FILE"], buildPin, 65536);
        }
        if (Flag("guardedApply"))
        {
            if (!settings.ContainsKey("LOCAL_BUILD_FILE"))
                throw new LocalSetupException("Guarded apply requires a pinned local Build policy.");
            settings["LOCAL_ENGINEERING_APPLY"] = "enabled";
        }
        if (String("gatewayTrustKeySha256") is { } trustPin)
        {
            settings["ENGINEERING_GATEWAY_TRUST_KEY"] = Path.Combine(directory, "gateway-public.der");
            _ = ReadPinnedEngineeringFile(settings["ENGINEERING_GATEWAY_TRUST_KEY"], trustPin, 4096);
            settings["LOCAL_ENGINEERING_GATEWAY_KEY_SHA256"] = trustPin;
        }
        if (String("managedSha256") is { } managedPin)
            AddManagedEngineeringSettings(directory, managedPin, settings);
        personalSenders = ReadPersonalSenders();
        if (configuration.TryGetProperty("subscriptionTransportSha256", out _) &&
            personalSenders is not [{ Kind: "subscription", TransportPin: not null }])
            throw new LocalSetupException("Pinned subscription transport requires the single personal catalogue receiver.");
        if (configuration.TryGetProperty("subscriptionIngressPredecessorSha256", out _))
        {
            if (personalSenders is not [{ Kind: "subscription", TransportPin: not null } sender])
                throw new LocalSetupException("An ingress transition requires the single pinned personal catalogue receiver.");
            var predecessor = RequiredPin("subscriptionIngressPredecessorSha256");
            if (predecessor == sender.Pin)
                throw new LocalSetupException("The previous receiver settings must differ from the selected settings.");
            _ = ReadPinnedEngineeringFile(Path.Combine(sender.Directory, "native-receiver.ingress-predecessor.json"), predecessor, 8192);
            settings["LOCAL_PERSONAL_CATALOGUE_INGRESS_PREDECESSOR_SHA256"] = predecessor.ToUpperInvariant();
        }
        if (configuration.TryGetProperty("qualificationQuarantineSha256", out _))
        {
            if (profileName is null || personalSenders is not [{ Kind: "subscription", TransportPin: not null }])
                throw new LocalSetupException("Qualification quarantine requires a named personal subscription receiver and pinned transport.");
            var quarantine = Path.Combine(directory, "qualification-quarantine.json");
            var quarantinePin = RequiredPin("qualificationQuarantineSha256");
            _ = ReadPinnedEngineeringFile(quarantine, quarantinePin, 4096);
            settings["LOCAL_QUALIFICATION_QUARANTINE_FILE"] = quarantine;
            settings["LOCAL_QUALIFICATION_QUARANTINE_SHA256"] = quarantinePin;
        }
        if (configuration.TryGetProperty("additionalQualificationQuarantineSha256", out _))
        {
            if (!settings.ContainsKey("LOCAL_QUALIFICATION_QUARANTINE_FILE"))
                throw new LocalSetupException("Additional qualification quarantine requires the original selected quarantine.");
            var additionalQuarantine = Path.Combine(directory, "qualification-quarantine-081.json");
            var additionalPin = RequiredPin("additionalQualificationQuarantineSha256");
            _ = ReadPinnedEngineeringFile(additionalQuarantine, additionalPin, 4096);
            settings["LOCAL_ADDITIONAL_QUALIFICATION_QUARANTINE_FILE"] = additionalQuarantine;
            settings["LOCAL_ADDITIONAL_QUALIFICATION_QUARANTINE_SHA256"] = additionalPin;
        }
        if (configuration.TryGetProperty("thirdQualificationQuarantineSha256", out _))
        {
            if (!settings.ContainsKey("LOCAL_ADDITIONAL_QUALIFICATION_QUARANTINE_FILE"))
                throw new LocalSetupException("The third qualification quarantine requires both earlier selections.");
            var file = Path.Combine(directory, "qualification-quarantine-086.json");
            var thirdPin = RequiredPin("thirdQualificationQuarantineSha256");
            _ = ReadPinnedEngineeringFile(file, thirdPin, 4096);
            settings["LOCAL_THIRD_QUALIFICATION_QUARANTINE_FILE"] = file;
            settings["LOCAL_THIRD_QUALIFICATION_QUARANTINE_SHA256"] = thirdPin;
        }
        if (configuration.TryGetProperty("fourthQualificationQuarantineSha256", out _))
        {
            if (!settings.ContainsKey("LOCAL_THIRD_QUALIFICATION_QUARANTINE_FILE"))
                throw new LocalSetupException("The fourth qualification quarantine requires all earlier selections.");
            var file = Path.Combine(directory, "qualification-quarantine-088.json");
            var fourthPin = RequiredPin("fourthQualificationQuarantineSha256");
            _ = ReadPinnedEngineeringFile(file, fourthPin, 4096);
            settings["LOCAL_FOURTH_QUALIFICATION_QUARANTINE_FILE"] = file;
            settings["LOCAL_FOURTH_QUALIFICATION_QUARANTINE_SHA256"] = fourthPin;
        }
        if (configuration.TryGetProperty("fifthQualificationQuarantineSha256", out _))
        {
            if (!settings.ContainsKey("LOCAL_FOURTH_QUALIFICATION_QUARANTINE_FILE"))
                throw new LocalSetupException("The fifth qualification quarantine requires all earlier selections.");
            var file = Path.Combine(directory, "qualification-quarantine-090.json");
            var fifthPin = RequiredPin("fifthQualificationQuarantineSha256");
            _ = ReadPinnedEngineeringFile(file, fifthPin, 4096);
            settings["LOCAL_FIFTH_QUALIFICATION_QUARANTINE_FILE"] = file;
            settings["LOCAL_FIFTH_QUALIFICATION_QUARANTINE_SHA256"] = fifthPin;
        }
        if (configuration.TryGetProperty("personalOutputSha256", out _))
        {
            if (!settings.ContainsKey("LOCAL_QUALIFICATION_QUARANTINE_FILE") ||
                !settings.ContainsKey("LOCAL_ENGINEERING_MANAGED"))
                throw new LocalSetupException("Personal output admission requires a pinned local quarantine.");
            var policyPath = Path.Combine(directory, "personal-output.json");
            var policyPin = RequiredPin("personalOutputSha256");
            _ = ReadPinnedEngineeringFile(policyPath, policyPin, PersonalOutputAdmission.MaximumDocumentBytes);
            settings["LOCAL_PERSONAL_OUTPUT_FILE"] = policyPath;
            settings["LOCAL_PERSONAL_OUTPUT_SHA256"] = policyPin;
        }
        var preSubmit = Flag("preSubmit");
        if (preSubmit)
        {
            if (profileName is null || personalSenders is not [{ Kind: "subscription" }] ||
                !settings.ContainsKey("LOCAL_PERSONAL_CATALOGUE_DIRECTORY") ||
                !settings.ContainsKey("REMOTE_SOURCE_POLICY_DIR") || !settings.ContainsKey("GITHUB_PUBLICATION_FILE") ||
                !settings.ContainsKey("LOCAL_PROVISIONING_FILE") || settings.ContainsKey("LOCAL_BUILD_FILE") ||
                settings["ADMISSION"] != "disabled" || settings["DISPATCH"] != "disabled" ||
                settings.GetValueOrDefault("PUBLICATION") != "disabled" || settings.ContainsKey("LOCAL_ENGINEERING_APPLY"))
                throw new LocalSetupException("Personal pre-submit requires a closed named subscription profile without a Build policy.");
            settings["LOCAL_ENGINEERING_PRE_SUBMIT"] = "enabled";
            settings["LOCAL_SOURCE_ARTIFACT_DIR"] = Path.Combine(directory, "artifacts");
        }
        if (configuration.TryGetProperty("qualificationSha256", out _))
        {
            if (!preSubmit) throw new LocalSetupException("Qualification requires closed personal pre-submit.");
            var qualification = Path.Combine(directory, "qualification.json");
            var qualificationPin = RequiredPin("qualificationSha256");
            _ = ReadPinnedEngineeringFile(qualification, qualificationPin, 4096);
            settings["LOCAL_QUALIFICATION_FILE"] = qualification;
            settings["LOCAL_QUALIFICATION_SHA256"] = qualificationPin;
        }
        return settings;

        PersonalSender[] ReadPersonalSenders()
        {
            if (!configuration.TryGetProperty("personalSenders", out var declarations))
                return [];
            if (declarations.ValueKind != JsonValueKind.Object || !declarations.EnumerateObject().Any())
                throw new LocalSetupException("Select at least one personal sender and its exact settings pin.");
            var selected = new List<PersonalSender>();
            foreach (var declaration in declarations.EnumerateObject())
            {
                var (kind, label) = declaration.Name switch
                {
                    "metered" => ("metered", MeteredSenderLabel),
                    "subscription" => ("subscription", SubscriptionSenderLabel),
                    _ => throw new LocalSetupException("Unsupported personal sender.")
                };
                if (declaration.Value.ValueKind != JsonValueKind.String || declaration.Value.GetString() is not { } senderPin)
                    throw new LocalSetupException("A personal sender requires a settings pin.");
                var receiver = Path.Combine(directory, "senders", kind);
                using var receiverSettings = JsonDocument.Parse(
                    ReadPinnedEngineeringFile(Path.Combine(receiver, "native-receiver.json"), senderPin, 8192),
                    new JsonDocumentOptions { AllowDuplicateProperties = false });
                string? transportPin = null;
                if (receiverSettings.RootElement.TryGetProperty("qualificationMode", out var qualification) &&
                    qualification.GetString() == "personal-installed-subscription-catalogue-v1")
                {
                    if (kind != "subscription" || !settings.ContainsKey("LOCAL_ENGINEERING_MANAGED"))
                        throw new LocalSetupException("Personal catalogue qualification requires the selected personal subscription sender.");
                    settings["LOCAL_PERSONAL_CATALOGUE_DIRECTORY"] = receiver;
                    settings["LOCAL_PERSONAL_CATALOGUE_SETTINGS_SHA256"] = senderPin.ToUpperInvariant();
                    if (configuration.TryGetProperty("subscriptionTransportSha256", out _))
                    {
                        transportPin = RequiredPin("subscriptionTransportSha256");
                        _ = ReadPinnedEngineeringFile(Path.Combine(receiver, "transport", "selection.json"), transportPin, 4096);
                    }
                }
                selected.Add(new(label, kind, receiver, senderPin, transportPin));
            }
            return selected.ToArray();
        }

        string? String(string field)
        {
            if (!configuration.TryGetProperty(field, out var value)) return null;
            if (value.ValueKind != JsonValueKind.String)
                throw new LocalSetupException("Engineering selection field must be a string: " + field);
            return value.GetString();
        }

        string RequiredPin(string field) => String(field) ??
            throw new LocalSetupException("Engineering selection is missing a required pin: " + field);

        bool Flag(string field)
        {
            if (!configuration.TryGetProperty(field, out var value)) return false;
            if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new LocalSetupException("Engineering selection field must be a boolean: " + field);
            return value.GetBoolean();
        }
    }

    private static void AddManagedEngineeringSettings(string directory, string pin, Dictionary<string, string> settings)
    {
        using var document = JsonDocument.Parse(ReadPinnedEngineeringFile(Path.Combine(directory, "managed.json"), pin, 32768),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new LocalSetupException("The personal managed configuration must be a JSON object.");

        foreach (var field in document.RootElement.EnumerateObject())
        {
            settings[field.Name] = field.Name switch
            {
                "WORK_SOURCES" when field.Value.ValueKind == JsonValueKind.Array => CompactWorkSources(field.Value),
                "WORK_SOURCE_TLS_BACKEND" when field.Value.ValueKind == JsonValueKind.String &&
                    field.Value.GetString() == "platform" &&
                    document.RootElement.TryGetProperty("WORK_SOURCES", out var sources) &&
                    sources.ValueKind == JsonValueKind.Array && sources.GetArrayLength() > 0 => "platform",
                "PUBLICATION" when field.Value.ValueKind == JsonValueKind.String &&
                    field.Value.GetString() is "enabled" or "disabled" => field.Value.GetString()!,
                "FUNDING_CEILINGS" when field.Value.ValueKind == JsonValueKind.String &&
                    field.Value.GetString() is "managed" or "deployment" => field.Value.GetString()!,
                "ENGINEERING_GENERATIONS_SHA256" or "GITHUB_PUBLICATION_SHA256" or "FUNDING_ALLOCATIONS_SHA256" or
                    "MODEL_CATALOGUE_SHA256" or "MODEL_QUALIFICATIONS_SHA256" or "LOCAL_PROVIDER_EPOCH_SHA256" =>
                    RequireDigest(field.Value),
                "INSTALLATION_GRANTS_FILE" or "ENGINEERING_FILE" or "ENGINEERING_GENERATIONS_FILE" or "GITHUB_PUBLICATION_FILE" or
                    "FUNDING_ALLOCATIONS_FILE" or "REPORTING_FILE" or "MODEL_CATALOGUE_FILE" or "MODEL_QUALIFICATIONS_FILE" or
                    "REMOTE_SOURCE_POLICY_DIR" or "WORK_SOURCE_CREDENTIAL_DIRECTORY" or "LOCAL_PROVIDER_EPOCH_FILE" or
                    "PROVIDER_CREDENTIAL_VERSIONS" or "PROVIDER_CREDENTIAL_DIRECTORY" => ContainedPath(field.Value),
                _ => throw new LocalSetupException("Unsupported personal managed setting.")
            };
        }
        if (!settings.ContainsKey("INSTALLATION_GRANTS_FILE"))
            throw new LocalSetupException("Personal managed engineering requires an activated installation grant declaration.");
        _ = ReadPinnedEngineeringFile(settings["ENGINEERING_FILE"], settings["LOCAL_ENGINEERING_CATALOG_SHA256"], 65536);
        settings["LOCAL_ENGINEERING_MANAGED"] = "enabled";

        string ContainedPath(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } relative ||
                relative.Split('/').Any(part => part.Length == 0 || part is "." or ".." ||
                    part.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_' or '.'))))
                throw new LocalSetupException("Personal managed paths must be relative to the private engineering directory.");
            return Path.Combine(directory, relative);
        }

        static string RequireDigest(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: 64 } digest ||
                !digest.All(char.IsAsciiHexDigitLower))
                throw new LocalSetupException("Personal managed settings require exact lowercase SHA-256 pins.");
            return digest;
        }
    }

    private static string CompactWorkSources(JsonElement sources)
    {
        // launchctl prints environment values verbatim. Keep JSON on one line
        // so nested object delimiters cannot terminate the job readback.
        using var bytes = new MemoryStream();
        using (var writer = new Utf8JsonWriter(bytes))
            sources.WriteTo(writer);
        return Utf8.GetString(bytes.ToArray());
    }

    private static byte[] ReadPinnedEngineeringFile(string path, string digest, int maximumBytes)
    {
        if (digest.Length != 64 || !digest.All(char.IsAsciiHexDigitLower))
            throw new LocalSetupException("An exact lowercase SHA-256 is required for the engineering selection.");
        var bytes = new byte[maximumBytes + 1];
        var length = PostgreSqlMountedCredential.ReadListenerKey(path, bytes);
        if (length is <= 0 || length > maximumBytes ||
            Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan(0, length))) != digest)
            throw new LocalSetupException("Engineering selection input does not match its approved SHA-256.");
        return bytes[..length];
    }

    private static string ShellQuote(string value) => "'" + value.Replace("'", "'\"'\"'") + "'";

    internal static bool ValidProfileName(string name) =>
        name is { Length: >= 1 and <= 32 } && char.IsAsciiLetterLower(name[0]) &&
        char.IsAsciiLetterOrDigit(name[^1]) && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-') &&
        !name.Contains("--", StringComparison.Ordinal) && name != "default";

    internal static string InstallationRoot(string home, string? name) => name is null
        ? Path.Combine(home, ".confluxor-local")
        : Path.Combine(home, ".confluxor-local-profiles", name);

    internal static string ServiceLabel(string service, string? name) => name is null
        ? $"org.confluxor.local.{service}"
        : $"org.confluxor.local.named.{name}.{service}";

    internal static string InstallationMarker(Guid deployment, string? name) => name is null
        ? deployment.ToString("D")
        : $"named-v1:{name}:{deployment:D}";

    internal static Guid? ReadInstallationMarker(string marker, string? name)
    {
        var prefix = name is null ? "" : $"named-v1:{name}:";
        return marker.StartsWith(prefix, StringComparison.Ordinal) &&
            Guid.TryParseExact(marker.AsSpan(prefix.Length), "D", out var deployment) && deployment != Guid.Empty
            ? deployment : null;
    }

    [SupportedOSPlatform("macos")]
    private async Task ValidateNamedDirectories(bool createContainer, CancellationToken token)
    {
        var container = new DirectoryInfo(Path.GetDirectoryName(root)!);
        RequirePrivateParent(container.Parent!);
        if (createContainer && !container.Exists && container.LinkTarget is null)
            Directory.CreateDirectory(container.FullName, PrivateDirectory);
        container.Refresh();
        foreach (var directory in new[] { container, new DirectoryInfo(root), new DirectoryInfo(Profile) })
        {
            if (!directory.Exists && directory.LinkTarget is null) continue;
            RequirePrivateParent(directory);
            var ownership = await Process("/usr/bin/stat", ["-f", "%u:%Lp", directory.FullName], token);
            if (ownership.Code != 0 || ownership.Output.TrimEnd() != FormattableString.Invariant($"{user}:700"))
                throw new LocalSetupException("Named installation directories must belong to the current macOS account and have mode 0700.");
        }
    }

    [SupportedOSPlatform("macos")]
    private static void RequirePrivateParent(DirectoryInfo parent)
    {
        if (!parent.Exists || parent.LinkTarget is not null ||
            (File.GetUnixFileMode(parent.FullName) & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
            throw new LocalSetupException("Local setup requires a real parent directory without shared write permissions.");
    }

    [SupportedOSPlatform("macos")]
    private void RequireDirectoryParent() => RequirePrivateParent(new DirectoryInfo(Path.GetDirectoryName(root)!));

    [SupportedOSPlatform("macos")]
    private async Task<(string Bin, int PostgresPort, int WorkerPort, bool Rehearsal)> Prepare(string? postgresBin, CancellationToken token, bool rehearsal)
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
            await MacLocalPostgreSql.Prepare(staging, bin, pg, token, rehearsal);

            WritePrivate(Path.Combine(staging, "local-settings"), JsonSerializer.Serialize(rehearsal
                ? new[] { bin, FormattableString.Invariant($"{pg}"), FormattableString.Invariant($"{web}"), "rehearsal" }
                : new[] { bin, FormattableString.Invariant($"{pg}"), FormattableString.Invariant($"{web}") }));
            Directory.Move(staging, Profile);
            return (bin, pg, web, rehearsal);
        }
        finally
        {
            databasePort.Stop();
            workerPort.Stop();
        }
    }

    private (string Bin, int PostgresPort, int WorkerPort, bool Rehearsal)? ReadConfiguration()
    {
        if (!File.Exists(FilePath("local-settings"))) return null;
        var lines = JsonSerializer.Deserialize<string[]>(PostgreSqlMountedCredential.Read(Profile, "local-settings"));
        var rehearsal = lines is [_, _, _, "rehearsal"] && profileName is not null;
        if ((lines is not [_, _, _] && !rehearsal) || !Path.IsPathFullyQualified(lines![0]) ||
            !ushort.TryParse(lines[1], out var postgresPort) || !ushort.TryParse(lines[2], out var workerPort) ||
            postgresPort < 1024 || workerPort < 1024 || postgresPort == workerPort ||
            !Directory.Exists(Database) || new DirectoryInfo(Database).LinkTarget is not null)
            throw new LocalSetupException("The prepared local settings are incomplete or invalid.");
        return (lines[0], postgresPort, workerPort, rehearsal);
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
        if (label == ServiceLabel("postgres", null) ||
            (label.StartsWith("org.confluxor.local.named.", StringComparison.Ordinal) && label.EndsWith(".postgres", StringComparison.Ordinal)))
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
            foreach (var label in new[] { MeteredSenderLabel, SubscriptionSenderLabel })
            {
                var sender = await InspectJob(label, stop);
                await Bootout(label, stop);
                await WaitUntilStopped(() => sender.Process?.IsRunning() == true, stop);
                if (await JobLoaded(label, stop))
                    throw new LocalSetupException("A private sender job remains loaded.");
            }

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
            throw new LocalSetupException("Confluxor shutdown could not be confirmed before the deadline. Keep the cluster intact. Run local status to see which part is still running.");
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
        internal static ProcessIdentity? Observe(int id) => Observe(id, static process => process.StartTime);

        internal static ProcessIdentity? Observe(int id, Func<System.Diagnostics.Process, DateTime> started)
        {
            for (var attempt = 0; ; attempt++)
                try
                {
                    using var process = System.Diagnostics.Process.GetProcessById(id);
                    return process.HasExited ? null : new ProcessIdentity(id, started(process));
                }
                catch (ArgumentException) { return null; }
                catch (InvalidOperationException) { return null; }
                // A process that exits after the check above has no start time to read. Look again: once it is gone the
                // lookup reports that. A process that stays unreadable is still an error.
                catch (Win32Exception) when (attempt < 10) { Thread.Sleep(20); }
        }

        internal bool IsRunning() => Observe(Id) == this;
    }

    private Dictionary<string, string> ReadinessEnvironment(int port) => new()
    {
        ["CONFLUXOR_MANAGEMENT_PORT"] = port.ToString(CultureInfo.InvariantCulture),
        ["CONFLUXOR_MANAGEMENT_PROBE_CA_PEM"] = FilePath("management-ca.pem"),
    };

    private async Task WaitForWorker(int port, CancellationToken token, bool provisioningSelected = false, bool buildStartup = false)
    {
        var elapsed = Stopwatch.StartNew();
        for (var attempt = 0; buildStartup ? elapsed.Elapsed < TimeSpan.FromSeconds(60) : attempt < 15; attempt++)
        {
            var result = await Process(Worker, ["ready"], token, environment: ReadinessEnvironment(port));
            if (result.Code == 0)
            {
                if (buildStartup)
                    Console.WriteLine(FormattableString.Invariant($"Confluxor Build HTTPS readiness verified in {elapsed.Elapsed.TotalSeconds:F1}s."));
                return;
            }
            await Task.Delay(300, token);
        }
        if (buildStartup)
            throw new LocalSetupException("Confluxor Build did not pass HTTPS readiness within its startup window. Inspect the private management log.");
        throw new LocalSetupException(provisioningSelected
            ? "Confluxor did not pass HTTPS readiness. Check the selected workspace and pinned member allowance and compute limits, then inspect the private management log."
            : "Confluxor did not pass HTTPS readiness. Inspect the private management log.");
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

    private static string AccountHome(uint user)
    {
        var account = GetPasswordRecord(user);
        var home = account == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(Marshal.PtrToStructure<DarwinPasswordRecord>(account).Directory);
        return PostgreSqlMountedCredential.ValidDirectory(home)
            ? home!
            : throw new LocalSetupException("Local setup could not verify the macOS account home directory.");
    }

    // Darwin's passwd layout through pw_dir. Local setup runs only on Apple Silicon macOS.
    [StructLayout(LayoutKind.Sequential)]
    private struct DarwinPasswordRecord
    {
        internal IntPtr Name;
        internal IntPtr Password;
        internal uint User;
        internal uint Group;
        internal long Changed;
        internal IntPtr Class;
        internal IntPtr Gecos;
        internal IntPtr Directory;
    }

    [DllImport("libc", EntryPoint = "getpwuid")]
    private static extern IntPtr GetPasswordRecord(uint user);

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint EffectiveUser();
}

internal sealed class LocalSetupException(string message, Exception? cause = null) : Exception(message, cause);
