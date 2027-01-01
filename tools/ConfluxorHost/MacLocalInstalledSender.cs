using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Worker.Management;

namespace Confluxor.Host;

internal sealed partial class MacLocalInstallation
{
    [SupportedOSPlatform("macos")]
    internal string InstalledRouteFile { get => field ?? MacLocalPersonalRoute.InstalledFile; init; }
    internal string HandoverDirectory { get; init; } = "/Library/Confluxor/ChatGPT/handover";
    internal uint InstallerUserId { get; init; }

    internal string ServicePs { get; init; } = "/bin/ps";
    internal string SystemLaunchctl { get; init; } = "/bin/launchctl";

    partial void SelectInstalledSender(Guid deployment, int senderCount, Dictionary<string, string> settings, ref bool selected)
    {
        if (profileName is null || senderCount != 0 || !settings.ContainsKey("LOCAL_ENGINEERING_MANAGED") ||
            !settings.ContainsKey("LOCAL_PROVIDER_EPOCH_FILE") || !settings.ContainsKey("PROVIDER_CREDENTIAL_VERSIONS"))
            throw new LocalSetupException("The installed sender requires a named managed profile with an epoch, credential versions and no personal senders.");
        var route = MacLocalPersonalRoute.Read(InstalledRouteFile, deployment, profileName, user, InstallerUserId);
        foreach (var pair in route.WorkerSettings) settings.Add(pair.Key, pair.Value);
        selected = true;
    }

    partial void CheckInstalledServices(bool rehearsal, bool closed, CancellationToken token, string? previous, ref Task<string>? work)
    {
        if (rehearsal) throw new LocalSetupException("The installed sender requires a production profile.");
        work = closed ? Task.FromResult("") : RequireInstalledServices(token, previous);
    }

    [SupportedOSPlatform("macos")]
    private async Task<string> RequireInstalledServices(CancellationToken token, string? previous = null)
    {
        var services = new List<string>();
        foreach (var name in new[] { "org.confluxor.credential-guard", "org.confluxor.personal-sender" })
        {
            var job = await Process(SystemLaunchctl, ["print", $"system/{name}"], token);
            var unavailable = $"The installed service {name} must be running before opening admission or dispatch.";
            if (job.Code != 0 || OwnedJobPid(job.Output, $"/Library/LaunchDaemons/{name}.plist") is not { } pid)
                throw new LocalSetupException(unavailable);
            // These jobs run under other accounts. Process.StartTime requires access the Host lacks.
            var start = await Process(ServicePs, ["-p", pid.ToString(System.Globalization.CultureInfo.InvariantCulture), "-o", "lstart="], token);
            if (start.Code != 0 || string.IsNullOrWhiteSpace(start.Output))
                throw new LocalSetupException(unavailable);
            services.Add($"{name} {pid} {start.Output.Trim()}");
        }
        var current = string.Join("\n", services);
        if (previous != null && current != previous)
            throw new LocalSetupException("A retained personal service changed during the Build transition.");
        return current;
    }

    partial void InstalledSender(string[] arguments, string bin, Guid deployment, bool rehearsal, CancellationToken token, ref Task? work)
        => work = ConfigureInstalledSender(arguments, bin, deployment, rehearsal, token);

    [SupportedOSPlatform("macos")]
    private async Task ConfigureInstalledSender(string[] arguments, string bin, Guid deployment, bool rehearsal, CancellationToken token)
    {
        var enroll = arguments[0] == "enroll-installed-sender";
        Guid workspace = default;
        if (profileName is null || rehearsal || (!enroll && !Guid.TryParseExact(arguments[2], "D", out workspace)) ||
            WorkerOwnsState() || MacLocalPostgreSql.HasPostmasterFile(Database) ||
            await JobLoaded(WorkerLabel, token) || await JobLoaded(DatabaseLabel, token) ||
            await JobLoaded(MeteredSenderLabel, token) || await JobLoaded(SubscriptionSenderLabel, token))
            throw new LocalSetupException("The installed sender requires a stopped named production profile and workspace.");

        var settings = ReadEngineeringSettings(FilePath("engineering/selection.json"), arguments[^1], deployment, out var senders);
        if (senders.Length != 0 || settings.ContainsKey("LOCAL_PERSONAL_SENDER_ROUTE_FILE") ||
            settings.Any(pair => pair.Value == "enabled" &&
                pair.Key is "ADMISSION" or "DISPATCH" or "LOCAL_ENGINEERING_APPLY" or "PUBLICATION"))
            throw new LocalSetupException("The installed sender requires a closed selection without senders.");

        var route = MacLocalPersonalRoute.Read(InstalledRouteFile, deployment, profileName, user, InstallerUserId);
        if (enroll)
        {
            if (settings.ContainsKey("LOCAL_PROVIDER_EPOCH_FILE"))
                throw new LocalSetupException("Initial installed sender enrollment requires no selected provider epoch.");
            await EnrollInstalledSender(route, arguments[^1], token);
            return;
        }
        var backup = arguments[1];
        if (arguments[0] == "connect-installed-sender")
        {
            string verifier;
            try { verifier = PostgreSqlMountedCredential.Read(HandoverDirectory, "database-verifier", token); }
            catch (InvalidOperationException) { throw new LocalSetupException("The installed sender database verifier is unavailable."); }
            await MacLocalPostgreSql.ConnectInstalledSubscriptionSender(bin, Database, backup, deployment, workspace,
                route.Provider, route.RouteSha256, route.AuthorityEpoch, verifier, token);
            Console.WriteLine("Installed sender connected. Authority remains disabled.");
        }
        else
        {
            await MacLocalPostgreSql.SetSubscriptionAuthority(bin, Database, backup, deployment, workspace,
                route.Provider, route.RouteSha256, route.AuthorityEpoch, rehearsal: false, enabled: true, token);
            Console.WriteLine("Installed sender authority enabled. Profile remains stopped and closed.");
        }
        Console.WriteLine($"Provider {route.Provider} qualification {route.RouteSha256} epoch {route.AuthorityEpoch:D}");
    }

    [SupportedOSPlatform("macos")]
    private async Task EnrollInstalledSender(MacLocalPersonalRoute route, string pin, CancellationToken token)
    {
        const string unavailable = "The installed sender handoff token is unavailable or invalid.";
        string handoff;
        try { handoff = PostgreSqlMountedCredential.Read(HandoverDirectory, "handoff-token", token); }
        catch (InvalidOperationException) { throw new LocalSetupException(unavailable); }
        if (Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(handoff))) != route.HandoffTokenSha256)
            throw new LocalSetupException(unavailable);

        string inventoryPin;
        try { inventoryPin = await PrepareInstalledInventory(route, handoff, token); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new LocalSetupException("The installed sender inventory or private storage is unavailable.");
        }

        var enrolled = await Process(Worker, ["provider-enroll-personal-receiver", "--sender-route", route.File,
            route.EnrolledSettingsSha256, inventoryPin, pin], token);
        var digest = enrolled.Output.Trim();
        if (enrolled.Code != 0 || !LowerDigest(digest) || digest == handoff)
            throw new LocalSetupException("Personal receiver enrollment was refused. The profile remains stopped.");
        Console.WriteLine($"Personal receiver epoch SHA-256: {digest}");
    }

    // Match ProviderEpochCredentials.Manifest and QualifiedGateway.CredentialBinding in the Worker.
    private sealed record InstalledInventory(int Version, InstalledEntry[] Routes);
    private sealed record InstalledEntry(string Provider, string Model, string Binding, Guid CredentialVersion, string Commitment);
    private static readonly JsonSerializerOptions InventoryJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private static bool LowerDigest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);

    [SupportedOSPlatform("macos")]
    private async Task<string> PrepareInstalledInventory(MacLocalPersonalRoute route, string handoff, CancellationToken token)
    {
        const string name = "provider-inventory.json";
        var directory = FilePath("engineering/subscription-handoff");
        var versions = Path.Combine(directory, "versions");
        var endpoint = FormattableString.Invariant($"https://localhost:{route.Port}/v1/dedicated-subscription");
        var binding = "CONFLUXOR_GATEWAY_TOKEN_" + Convert.ToHexString(SHA256.HashData(
            Utf8.GetBytes($"{route.Provider}\n{endpoint}\n{route.EnrolledCertificateSha256}")));

        using var engineering = PosixPrivateStorage.OpenDirectory(FilePath("engineering"));
        PosixPrivateStorage.RequireExclusiveAcl(engineering);
        Directory.CreateDirectory(directory, PrivateDirectory);
        using var root = PosixPrivateStorage.OpenDirectory(directory);
        PosixPrivateStorage.RequireExclusiveAcl(root);
        using var existing = PosixPrivateStorage.OpenReceipt(root, name);
        if (existing is null) Directory.CreateDirectory(versions, PrivateDirectory);
        using var custody = PosixPrivateStorage.OpenDirectory(versions);
        PosixPrivateStorage.RequireExclusiveAcl(custody);

        byte[] bytes;
        if (existing is not null)
        {
            PosixPrivateStorage.RequireExclusiveAcl(existing);
            using var input = new FileStream(existing, FileAccess.Read);
            if (input.Length is <= 0 or > 32768) throw new LocalSetupException("The installed sender inventory has an invalid size.");
            bytes = new byte[input.Length];
            input.ReadExactly(bytes);
            if (JsonSerializer.Deserialize<InstalledInventory>(bytes, InventoryJson) is not { Version: 1, Routes: [{ } entry] } ||
                entry.Provider != route.Provider || entry.Model != route.Model || entry.Binding != binding ||
                entry.CredentialVersion == Guid.Empty || !LowerDigest(entry.Commitment))
                throw new LocalSetupException("The installed sender inventory does not match this route.");
        }
        else
        {
            var version = Guid.NewGuid();
            var input = JsonSerializer.Serialize(new
            {
                endpoint, certificateSha256 = route.EnrolledCertificateSha256, provider = route.Provider, token = handoff
            });
            var staged = await Process(Worker, ["provider-credential-version", "stage", versions, version.ToString("D")], token, input);
            var commitment = staged.Output.Trim();
            if (staged.Code != 0 || !LowerDigest(commitment) || commitment == handoff)
                throw new LocalSetupException("The Worker refused to store the installed sender credential.");
            var inventory = new InstalledInventory(1, [new(route.Provider, route.Model, binding, version, commitment)]);
            bytes = JsonSerializer.SerializeToUtf8Bytes(inventory, InventoryJson);
            PublishPrivate(Path.Combine(directory, name), Utf8.GetString(bytes));
        }
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
