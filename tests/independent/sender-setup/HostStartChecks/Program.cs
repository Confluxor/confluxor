using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.Host;
using Confluxor.SenderSetup;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

if (!OperatingSystem.IsMacOS())
{
    Console.WriteLine("Host start: 0 passed, 0 failed, 68 skipped.");
    return 0;
}
if (args.Length != 1 || Directory.EnumerateFileSystemEntries(args[0]).Any()) return 1;
return await Checks(args[0]);

[SupportedOSPlatform("macos")]
static async Task<int> Checks(string folder)
{
    const UnixFileMode fileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    const UnixFileMode privateMode = fileMode | UnixFileMode.UserExecute;
    const string profile = "fixture-start", provider = "chatgpt-direct", model = "model-1";
    const string guard = "org.confluxor.credential-guard", sender = "org.confluxor.personal-sender";
    const string unavailable = "The installed sender route is unavailable or invalid.";
    const string stopped = "The installed sender requires a stopped named production profile and workspace.";
    const string closed = "The installed sender requires a closed selection without senders.";
    const string required = "The installed sender requires a named managed profile with an epoch, credential versions and no personal senders.";
    const string incomplete = "The selected PostgreSQL 17 binary directory is incomplete.";
    const string missing = "The installed sender handoff token is unavailable or invalid.";
    var me = PosixPrivateStorage.User;
    var deployment = Guid.NewGuid();
    using var proof = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var request = new SetupRequest(me, deployment, profile, provider, model, "", 5002, 5001);
    var hash = new string('A', 64);
    var files = SenderFiles.Make(new(new SetupLayout(folder), request, me + 1, new string('B', 64), "ledger-1",
        proof.ExportSubjectPublicKeyInfo(), hash, hash, hash, hash, [1], [2], [3], DateTimeOffset.UtcNow));
    var secret = Encoding.ASCII.GetString(files.HandoffToken);
    int passed = 0, failed = 0;
    foreach (var name in new[]
    {
        "enrol twice", "interrupt", "worker refuses", "provider", "model", "binding", "another token", "no token",
        "readable", "link", "no route", "open", "selected", "rehearsal", "locked", "existing epoch",
        "worker settings", "false and absent", "unmanaged", "unnamed", "no epoch", "no versions", "mixed", "text",
        "missing route", "wrong profile", "closed", "guard off", "sender off", "no pid", "origin", "both running",
        "worker both", "worker none", "worker qualification", "pre admission",
        "pre dispatch", "pre apply", "pre publication", "pre unnamed",
        "pre build", "pre qualification", "legacy settings", "legacy unpinned",
        "legacy open", "legacy missing catalogue", "switch user job", "switch unchanged",
        "switch guard off", "switch guard no pid", "switch guard origin", "switch guard empty",
        "switch guard error", "switch guard new pid", "switch guard new start", "switch sender off",
        "switch sender no pid", "switch sender origin", "switch sender empty", "switch sender error",
        "switch sender new pid", "switch sender new start",
        "rehearsal start", "switch", "preSubmit", "connect-installed-sender", "enable-installed-sender", "enroll-installed-sender"
    })
    {
        using var output = new StringWriter();
        var stdout = Console.Out;
        var stderr = Console.Error;
        bool success = false;
        string reason = "";
        var home = Folder(folder, (passed + failed).ToString());
        Environment.SetEnvironmentVariable("HOME", home);
        try
        {
            Console.SetOut(output);
            Console.SetError(output);
            success = await Test(name, home);
            if (name == "enrol twice")
                success &= output.ToString() == string.Concat(Enumerable.Repeat($"Personal receiver epoch SHA-256: {new string('a', 64)}{Environment.NewLine}", 2));
        }
        catch (Exception error) { reason = error.GetType().Name; }
        finally { Console.SetOut(stdout); Console.SetError(stderr); }
        var log = Path.Combine(home, "arguments");
        if (success && !output.ToString().Contains(secret) && (!File.Exists(log) || !File.ReadAllText(log).Contains(secret)))
            passed++;
        else { failed++; Console.WriteLine($"FAIL {name} {reason}"); }
    }
    Console.WriteLine($"Host start: {passed} passed, {failed} failed, 0 skipped.");
    return failed == 0 ? 0 : 1;

    static string Folder(string parent, string name) => Directory.CreateDirectory(Path.Combine(parent, name), privateMode).FullName;
    static string Digest(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
    static string Write(string path, string value, UnixFileMode mode = fileMode)
    {
        File.WriteAllText(path, value);
        File.SetUnixFileMode(path, mode);
        return Digest(path);
    }

    async Task<bool> Test(string name, string home)
    {
        var root = Folder(Folder(home, ".confluxor-local-profiles"), profile);
        var identity = Folder(root, "profile");
        Folder(identity, "postgres");
        var engineering = Folder(identity, "engineering");
        var handover = Folder(home, "handover");
        var handoff = Path.Combine(engineering, "subscription-handoff");
        var inventory = Path.Combine(handoff, "provider-inventory.json");
        var versions = Path.Combine(handoff, "versions");
        var route = Path.Combine(home, "route.json");
        var token = Path.Combine(handover, "handoff-token");
        var selection = Path.Combine(engineering, "selection.json");
        var recorded = Path.Combine(home, "enrol");
        var calls = Path.Combine(home, "calls");
        var launchctl = Path.Combine(home, "launchctl");
        Write(Path.Combine(root, "installation"), $"named-v1:{profile}:{deployment:D}");
        string[] config = [Folder(home, "empty"), "5001", "5003"];
        if (name is "rehearsal" or "rehearsal start") config = [.. config, "rehearsal"];
        Write(Path.Combine(identity, "local-settings"), JsonSerializer.Serialize(config));
        if (name is not ("no route" or "missing route"))
            Write(route, Encoding.UTF8.GetString(files.Route).Replace(profile, name == "wrong profile" ? "other" : profile));
        if (name != "no token") Write(token, name == "another token" ? new string('X', secret.Length) : secret);
        if (name == "readable") File.SetUnixFileMode(token, fileMode | UnixFileMode.OtherRead);
        if (name == "link")
        {
            File.Move(token, token + ".target");
            File.CreateSymbolicLink(token, token + ".target");
        }
        using var held = name == "locked"
            ? File.Open(Path.Combine(Folder(identity, "state"), "management.lock"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None)
            : null;
        var worker = typeof(PersonalProviderEnrollment).Assembly.Location;
        var dotnet = Path.GetFullPath("../../../dotnet", System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory());
        Write(Path.Combine(home, "Confluxor.Worker"), $$"""
            #!/bin/sh
            cd "${0%/*}" || exit 1
            printf '%s\n' "$@" >> arguments
            case "$1" in
              provider-credential-version)
                "{{dotnet}}" "{{worker}}" "$@" || exit 1
                [ ! -f interrupt ] ;;
              provider-enroll-personal-receiver)
                printf '%s\n' "$@" > enrol
                [ ! -f refuse ] || { cat handover/handoff-token >&2; exit 1; }
                echo '{{new string('a', 64)}}' ;;
              *) exit 1 ;;
            esac
            """, privateMode);
        Write(launchctl, """
            #!/bin/sh
            cd "${0%/*}" || exit 1
            echo "$@" >> calls
            [ "$1" = print ] || exit 1
            cat "${2#system/}"
            """, privateMode);
        var userJobs = Path.Combine(home, "user-jobs");
        Write(userJobs, $$"""
            #!/bin/sh
            [ "$1" = print ] || exit 1
            [ "$2" = gui/{{me}} ] && exit 0
            [ "$2" = gui/{{me}}/{{MacLocalInstallation.ServiceLabel("sender-subscription", profile)}} ] || exit 1
            cat "${0%/*}/user-job"
            """, privateMode);
        if (name == "switch user job")
            Write(Path.Combine(home, "user-job"), $"path = {identity}/{MacLocalInstallation.ServiceLabel("sender-subscription", profile)}.plist");
        var target = name.StartsWith("switch guard ") ? guard : name.StartsWith("switch sender ") ? sender : null;
        var ps = Path.Combine(home, "ps");
        Write(ps, """
            #!/bin/sh
            cd "${0%/*}" || exit 1
            [ "$*" = "-p $2 -o lstart=" ] || exit 1
            cat "$2"
            [ ! -f "$2.error" ]
            """, privateMode);
        const string started = "Fri Jan  1 10:00:00 2027";
        string Job(string service, int pid) => $"path = /Library/LaunchDaemons/{service}.plist\npid = {pid}\n";
        foreach (var service in new[] { guard, sender })
        {
            if (name == "closed" || name == "guard off" && service == guard || name == "sender off" && service == sender) continue;
            if (service == target)
            {
                if (name.EndsWith(" off")) continue;
                if (name.EndsWith(" no pid")) { Write(Path.Combine(home, service), $"path = /Library/LaunchDaemons/{service}.plist"); continue; }
                if (name.EndsWith(" origin")) { Write(Path.Combine(home, service), $"path = /other/{service}.plist"); continue; }
            }
            var pid = target == null ? Environment.ProcessId : service == guard ? 101 : 102;
            Write(Path.Combine(home, pid.ToString()), service == target && name.EndsWith(" empty") ? "  " : started);
            if (service == target && name.EndsWith(" error")) Write(Path.Combine(home, $"{pid}.error"), "");
            var origin = name == "origin" ? "/other" : "/Library/LaunchDaemons";
            Write(Path.Combine(home, service), $"path = {origin}/{service}.plist\n" + (name == "no pid" ? "" : $"pid = {pid}\n"));
        }
        var host = new MacLocalInstallation(root, home, me, name is "unnamed" or "pre unnamed" ? null : profile)
        {
            InstalledRouteFile = route, HandoverDirectory = handover, InstallerUserId = me, SystemLaunchctl = launchctl,
            Launchctl = userJobs, ServicePs = target == null ? "/bin/ps" : ps
        };
        var catalog = Write(Path.Combine(engineering, "catalog.json"), "{}");
        var fields = new Dictionary<string, object>
        {
            ["version"] = 1, ["installation"] = deployment, ["catalogSha256"] = catalog, ["profilePolicySha256"] = catalog,
            ["admission"] = name is "open" or "guard off" or "no pid" or "both running",
            ["dispatch"] = name is "sender off" or "origin",
            ["provisioningSha256"] = Write(Path.Combine(engineering, "provisioning.json"), "{}")
        };
        if (name is "selected" or "mixed")
        {
            var receiver = Folder(Folder(engineering, "senders"), "subscription");
            fields["personalSenders"] = new { subscription = Write(Path.Combine(receiver, "native-receiver.json"), "{}") };
        }
        string Pin() => Write(selection, JsonSerializer.Serialize(fields));
        Task Enrol() => host.CheckRun(["enroll-installed-sender", "--closed-sha256", Pin()]);
        async Task<bool> Refused(Func<Task> action, string expected)
        {
            try { await action(); return false; }
            catch (LocalSetupException error) { return error.Message == expected && !error.ToString().Contains(secret); }
        }
        var refusal = name switch
        {
            "another token" or "no token" or "readable" or "link" => missing,
            "no route" => unavailable, "open" or "selected" => closed,
            "rehearsal" or "locked" => stopped, _ => null
        };
        if (refusal != null)
            return await Refused(Enrol, refusal) && !Directory.Exists(handoff) && !File.Exists(Path.Combine(home, "arguments"));

        string? epoch = null;
        if (name is "enrol twice" or "interrupt" or "worker refuses" or "provider" or "model" or "binding" or "worker settings")
        {
            if (name == "interrupt")
            {
                var interrupt = Path.Combine(home, "interrupt");
                Write(interrupt, "");
                if (!await Refused(Enrol, "The Worker refused to store the installed sender credential.") ||
                    File.Exists(inventory) || Directory.GetFiles(versions, "*.cred").Length != 1) return false;
                File.Delete(interrupt);
            }
            if (name == "worker refuses")
            {
                Write(Path.Combine(home, "refuse"), "");
                return await Refused(Enrol, "Personal receiver enrollment was refused. The profile remains stopped.") &&
                    !File.Exists(calls) && !Directory.GetFiles(identity, "*.plist").Any();
            }
            await Enrol();
            var command = File.ReadAllLines(recorded);
            if (!command.SequenceEqual(new[] { "provider-enroll-personal-receiver", "--sender-route", route,
                files.SettingsSha256, Digest(inventory), Digest(selection) })) return false;
            if (name is "provider" or "model" or "binding")
            {
                var json = JsonNode.Parse(File.ReadAllText(inventory))!;
                json["routes"]![0]![name] = name == "binding" ? "CONFLUXOR_GATEWAY_TOKEN_" + hash : "other";
                var before = Write(inventory, json.ToJsonString());
                File.Delete(recorded);
                return await Refused(Enrol, "The installed sender inventory does not match this route.") &&
                    Digest(inventory) == before && !File.Exists(recorded) && Directory.GetFiles(versions).Length == 1;
            }
            string Accept(string[] args) => PersonalProviderEnrollment.EnrollGuarded(args[2], args[3], args[4], args[5], me);
            epoch = Accept(command);
            if (name == "interrupt") return epoch.Length == 64;
            if (name == "enrol twice")
            {
                File.Delete(recorded);
                await Enrol();
                var again = File.ReadAllLines(recorded);
                return command.SequenceEqual(again) && Accept(again) == epoch && Directory.GetFiles(versions).Length == 1 &&
                    !File.ReadAllText(inventory).Contains(secret) && File.GetUnixFileMode(handoff) == privateMode &&
                    File.GetUnixFileMode(versions) == privateMode;
            }
        }
        var managed = new Dictionary<string, string> { ["INSTALLATION_GRANTS_FILE"] = "grants.json" };
        if (name != "no epoch")
        {
            managed["LOCAL_PROVIDER_EPOCH_FILE"] = "subscription-handoff/credential-epoch.json";
            managed["LOCAL_PROVIDER_EPOCH_SHA256"] = epoch ?? catalog;
        }
        if (name != "no versions") managed["PROVIDER_CREDENTIAL_VERSIONS"] = "subscription-handoff/provider-inventory.json";
        managed["PROVIDER_CREDENTIAL_DIRECTORY"] = "subscription-handoff/versions";
        if (name != "unmanaged") fields["managedSha256"] = Write(Path.Combine(engineering, "managed.json"), JsonSerializer.Serialize(managed));
        if (name == "existing epoch")
            return await Refused(Enrol, "Initial installed sender enrollment requires no selected provider epoch.") && !Directory.Exists(handoff);
        Dictionary<string, string> Settings() => host.CheckSettings(selection, Pin(), deployment);
        var baseline = Settings();
        if (name == "false and absent")
        {
            fields["installedSubscriptionSender"] = false;
            return baseline.SequenceEqual(Settings()) && !baseline.ContainsKey("LOCAL_PERSONAL_SENDER_ROUTE_FILE");
        }
        fields["installedSubscriptionSender"] = name == "text" ? "true" : true;
        if (name == "worker settings")
        {
            var settings = Settings();
            var expected = MacLocalPersonalRoute.Read(route, deployment, profile, me, me).WorkerSettings;
            if (settings.Count != baseline.Count + 3 || !baseline.Concat(expected).All(pair => settings.GetValueOrDefault(pair.Key) == pair.Value) ||
                settings["LOCAL_PERSONAL_SENDER_SERVICE_FILE"] != Path.Combine(home, "service.json")) return false;
            var env = settings.ToDictionary(pair => "CONFLUXOR_MANAGEMENT_" + pair.Key, pair => pair.Value);
            env["CONFLUXOR_MANAGEMENT_LOCAL_IDENTITY_DIRECTORY"] = identity;
            var launch = PersonalCatalogueSelection.ReadLaunch(env.GetValueOrDefault, deployment, me)!;
            var fence = CredentialEpochFence.LoadProviderOnly(settings["LOCAL_PROVIDER_EPOCH_FILE"], settings["LOCAL_PROVIDER_EPOCH_SHA256"], launch);
            var credentials = new ProviderEpochCredentials(fence, settings["PROVIDER_CREDENTIAL_VERSIONS"], settings["PROVIDER_CREDENTIAL_DIRECTORY"]);
            var gateway = launch.Open(launch.SenderRoute!.StableRoute, TimeProvider.System, null, stableBuildRoute: true);
            credentials.RequireCoverage([gateway]);
            return credentials.Read(provider, model, gateway.CredentialVariable).Contains(secret);
        }
        const string preDenied = "Personal pre-submit requires a closed named subscription profile without a Build policy.";
        const string switchDenied = "Switching to Build requires a named personal installation with one pinned subscription receiver.";
        Task Switch() => host.CheckRun(["switch-personal-build", selection, "--sha256", Pin()]);
        if (name == "preSubmit" || name.StartsWith("pre ") || name.StartsWith("worker ") || name.StartsWith("legacy "))
        {
            managed["REMOTE_SOURCE_POLICY_DIR"] = "remote";
            managed["GITHUB_PUBLICATION_FILE"] = "publisher.json";
            managed["PUBLICATION"] = name == "pre publication" ? "enabled" : "disabled";
            fields["managedSha256"] = Write(Path.Combine(engineering, "managed.json"), JsonSerializer.Serialize(managed));
            fields["preSubmit"] = true;
            if (name is "pre admission" or "legacy open") fields["admission"] = true;
            if (name == "pre dispatch") fields["dispatch"] = true;
            if (name == "pre apply") fields["guardedApply"] = true;
            if (name == "pre build") fields["localBuildSha256"] = Write(Path.Combine(engineering, "build.json"), "{}");
            if (name is "pre qualification" or "legacy settings")
                fields["qualificationSha256"] = Write(Path.Combine(engineering, "qualification.json"), "{}");
            var directory = Path.Combine(engineering, "senders", "subscription");
            if (name.StartsWith("legacy "))
            {
                fields.Remove("installedSubscriptionSender");
                Directory.CreateDirectory(directory, privateMode);
                var pin = Write(Path.Combine(directory, "native-receiver.json"), name == "legacy missing catalogue" ? "{}" :
                    """{"qualificationMode":"personal-installed-subscription-catalogue-v1"}""");
                fields["personalSenders"] = new { subscription = pin };
                if (name == "legacy unpinned") return await Refused(Switch, switchDenied);
                if (name == "legacy settings")
                {
                    var legacy = Settings();
                    return legacy["LOCAL_PERSONAL_CATALOGUE_DIRECTORY"] == directory &&
                        legacy["LOCAL_PERSONAL_CATALOGUE_SETTINGS_SHA256"] == pin.ToUpperInvariant() &&
                        legacy.ContainsKey("LOCAL_QUALIFICATION_FILE") && !legacy.ContainsKey("LOCAL_PERSONAL_SENDER_ROUTE_FILE");
                }
            }
            if (name.StartsWith("pre ") || name.StartsWith("legacy "))
                return await Refused(() => Task.FromResult(Settings()), name switch
                {
                    "pre unnamed" => required, "pre apply" => "Guarded apply requires a pinned local Build policy.",
                    _ => preDenied
                });
            const string prefix = "CONFLUXOR_MANAGEMENT_";
            var env = Settings().ToDictionary(pair => prefix + pair.Key, pair => pair.Value);
            env[prefix + "LOCAL_IDENTITY_DIRECTORY"] = identity;
            if (name == "worker both") env[prefix + "LOCAL_PERSONAL_CATALOGUE_DIRECTORY"] = directory;
            if (name == "worker none") env.Remove(PersonalCatalogueSelection.SenderRouteVariable);
            if (name == "worker qualification")
            {
                env[prefix + "LOCAL_QUALIFICATION_FILE"] = Path.Combine(engineering, "qualification.json");
                env[prefix + "LOCAL_QUALIFICATION_SHA256"] = catalog;
            }
            try
            {
                var read = LocalPersonalEngineering.Read(true, null, env.GetValueOrDefault,
                    ManagementOperationalConfiguration.Read(env.GetValueOrDefault), "personal-and-shared", true, env[prefix + "ENGINEERING_FILE"]);
                return name == "preSubmit" && read is { PreSubmit: true, Managed: true, AllowLocalApply: false } &&
                    PersonalCatalogueSelection.ReadLaunch(env.GetValueOrDefault, deployment, me)?.SenderRoute != null &&
                    await Refused(() => host.CheckRun(["start", "--engineering-profile", selection, "--sha256", Pin()]), incomplete) &&
                    !File.Exists(calls);
            }
            catch (InvalidOperationException error)
            {
                return name.StartsWith("worker ") && error.Message ==
                    "Personal pre-submit requires closed effects and pinned source, receiver, publisher and provisioning.";
            }
        }
        var invalid = name switch
        {
            "unmanaged" or "unnamed" or "no epoch" or "no versions" or "mixed" => required,
            "text" => "Engineering selection field must be a boolean: installedSubscriptionSender",
            "missing route" or "wrong profile" => unavailable,
            _ => null
        };
        if (invalid != null) return await Refused(() => Task.FromResult(Settings()), invalid);
        if (name == "enroll-installed-sender") return await Refused(Enrol, closed);
        if (name is "connect-installed-sender" or "enable-installed-sender")
            return await Refused(() => host.CheckRun([name, home, Guid.NewGuid().ToString(), "--closed-sha256", Pin()]), closed);
        if (name == "switch" || name.StartsWith("switch "))
        {
            bool result;
            if (name.EndsWith(" new pid") || name.EndsWith(" new start") || name == "switch unchanged")
            {
                var before = await host.CheckServices();
                if (name.EndsWith(" new pid"))
                {
                    Write(Path.Combine(home, "103"), started);
                    Write(Path.Combine(home, target!), Job(target!, 103));
                }
                if (name.EndsWith(" new start"))
                    Write(Path.Combine(home, target == guard ? "101" : "102"), "Fri Jan  1 10:00:01 2027");
                if (name == "switch unchanged") { await host.CheckServices(before); result = true; }
                else result = await Refused(() => host.CheckServices(before), "A retained personal service changed during the Build transition.");
            }
            else
            {
                var expected = name switch
                {
                    "switch" => incomplete,
                    "switch user job" => switchDenied,
                    _ when name.EndsWith(" origin") => "An existing launchd job has the same label and a different origin. It was left untouched.",
                    _ => $"The installed service {target} must be running before opening admission or dispatch."
                };
                result = await Refused(Switch, expected);
            }
            return result && (name == "switch user job" || File.Exists(calls)) &&
                (!File.Exists(calls) || File.ReadAllLines(calls).All(line => line == $"print system/{guard}" || line == $"print system/{sender}"));
        }
        var expectedError = name switch
        {
            "closed" or "both running" => incomplete,
            "origin" => "An existing launchd job has the same label and a different origin. It was left untouched.",
            "rehearsal start" => "The installed sender requires a production profile.",
            _ => $"The installed service {(name == "sender off" ? sender : guard)} must be running before opening admission or dispatch."
        };
        if (!await Refused(() => host.CheckRun(["start", "--engineering-profile", selection, "--sha256", Pin()]), expectedError)) return false;
        if (name == "closed") return !File.Exists(calls);
        return name != "both running" || File.ReadAllLines(calls).SequenceEqual(new[] { $"print system/{guard}", $"print system/{sender}" });
    }
}

namespace Confluxor.Host
{
    internal sealed partial class MacLocalInstallation
    {
        [SupportedOSPlatform("macos")]
        internal Task<string> CheckServices(string? previous = null) => RequireInstalledServices(CancellationToken.None, previous);

        [SupportedOSPlatform("macos")]
        internal Task CheckRun(string[] args) => Run(args, CancellationToken.None);

        [SupportedOSPlatform("macos")]
        internal Dictionary<string, string> CheckSettings(string path, string pin, Guid deployment) =>
            ReadEngineeringSettings(path, pin, deployment, out _);
    }
}
