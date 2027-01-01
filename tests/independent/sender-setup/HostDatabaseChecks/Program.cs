using System.Reflection;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Host;
using Confluxor.Worker.Management;

if (!OperatingSystem.IsMacOS())
{
    Console.WriteLine("Host database: 0 passed, 0 failed, 27 skipped.");
    return 0;
}
if (args.Length != 1 || Directory.EnumerateFileSystemEntries(args[0]).Any()) return 1;
return await Checks(args[0]);

[SupportedOSPlatform("macos")]
static async Task<int> Checks(string home)
{
    const UnixFileMode fileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    const UnixFileMode directoryMode = fileMode | UnixFileMode.UserExecute;
    const string profile = "fixture-db";
    const string provider = "installed-provider";
    const string role = "confluxor_personal_subscription_sender";
    const string closed = "hostssl orchestrix orchestrix_migrator,orchestrix_app 127.0.0.1/32 scram-sha-256\n" +
        "local all all reject\nhost all all 0.0.0.0/0 reject\nhost all all ::/0 reject\n";
    const string scoped = $"hostssl orchestrix {role} 127.0.0.1/32 scram-sha-256\n" + closed;
    var me = PosixPrivateStorage.User;
    var deployment = Guid.NewGuid();
    var workspace = Guid.NewGuid();
    var epoch = Guid.NewGuid();
    var salt = Convert.ToBase64String(new byte[16]);
    var key = Convert.ToBase64String(new byte[32]);
    var verifier = $"SCRAM-SHA-256$4096:{salt}${key}:{Convert.ToBase64String(Enumerable.Repeat((byte)1, 32).ToArray())}";
    var run = typeof(MacLocalInstallation).GetMethod("Run", BindingFlags.Instance | BindingFlags.NonPublic)!;
    int passed = 0, failed = 0;
    foreach (var name in new[] { "locked", "second setup", "connect", "retry", "enable", "scope guard", "history guard", "postgres refusal",
        "no route", "wrong profile", "no verifier", "readable", "link", "open", "selected", "rehearsal", "running",
        "unknown policy", "different backup", "quote", "newline", "iterations", "short key", "space", "padding", "empty", "md5" })
    {
        try
        {
            if (await Test(name)) { passed++; continue; }
            Console.WriteLine($"FAIL {name}");
        }
        catch (Exception error) { Console.WriteLine($"FAIL {name} ({error.GetType().Name})"); }
        failed++;
    }
    Console.WriteLine($"Host database: {passed} passed, {failed} failed, 0 skipped.");
    return failed == 0 ? 0 : 1;

    static string Folder(string parent, string name) =>
        Directory.CreateDirectory(Path.Combine(parent, name), directoryMode).FullName;

    static string Write(string path, string value)
    {
        File.WriteAllText(path, value);
        File.SetUnixFileMode(path, fileMode);
        return Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
    }

    async Task<bool> Test(string name)
    {
        var area = Folder(home, name);
        var root = Folder(Folder(area, "profiles"), profile);
        var settings = Folder(root, "profile");
        var database = Folder(settings, "postgres");
        var engineering = Folder(settings, "engineering");
        var bin = Folder(area, "bin");
        var handover = Folder(area, "handover");
        var path = Path.Combine(area, "route.json");
        var hba = Path.Combine(database, "pg_hba.conf");
        var input = Path.Combine(bin, "input");
        var arguments = Path.Combine(bin, "arguments");
        Folder(database, "pg_tblspc");
        Write(hba, name == "unknown policy" ? closed + "# unknown\n" : closed);
        using var held = name == "locked"
            ? File.Open(Path.Combine(Folder(settings, "state"), "management.lock"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None)
            : null;
        if (name == "running") Write(Path.Combine(database, "postmaster.pid"), "123");
        Write(Path.Combine(root, "installation"), $"named-v1:{profile}:{deployment:D}");
        string[] config = [bin, "5001", "5002"];
        if (name == "rehearsal") config = [.. config, "rehearsal"];
        Write(Path.Combine(settings, "local-settings"), JsonSerializer.Serialize(config));
        var digest = Write(Path.Combine(engineering, "provisioning.json"), "{}");
        var selection = new Dictionary<string, object>
        {
            ["version"] = 1, ["installation"] = deployment, ["catalogSha256"] = digest,
            ["profilePolicySha256"] = digest, ["admission"] = name == "open", ["provisioningSha256"] = digest
        };
        if (name == "selected")
        {
            var receiver = Folder(Folder(engineering, "senders"), "subscription");
            selection["personalSenders"] = new { subscription = Write(Path.Combine(receiver, "native-receiver.json"), "{}") };
        }
        var pin = Write(Path.Combine(engineering, "selection.json"), JsonSerializer.Serialize(selection));
        var installation = new { deployment, profile = name == "wrong profile" ? "other" : profile };
        var hash = new string('A', 64);
        if (name != "no route") Write(path, JsonSerializer.Serialize(new
        {
            version = 1, purpose = "confluxor-personal-sender-route-v1", installation, authorityEpoch = epoch,
            port = 5003, qualifiedSince = "2026-01-01T00:00:00Z", listenerCertificate = "AQ==",
            sender = new { workerUid = me, senderUid = me + 1, personalInstallation = installation,
                route = new { id = provider, model = "model" }, authorizationKeySha256 = hash,
                subscriptionGrantBindingSha256 = hash, permitLedgerIdentity = "ledger" },
            proofKey = "Ag==", proofKeySha256 = hash, guardSha256 = hash, senderSha256 = hash,
            tlsHelperSha256 = hash, networkLimitSha256 = hash, enrolledReceiverSettingsSha256 = hash,
            enrolledCertificateSha256 = hash, handoffTokenSha256 = hash
        }));
        var credential = Path.Combine(handover, "database-verifier");
        var value = name switch
        {
            "quote" => verifier + "'", "newline" => verifier.Insert(25, "\n"),
            "iterations" => verifier.Replace("4096", "4097"), "short key" => verifier.Replace(key, salt),
            "space" => verifier.Insert(25, " "), "padding" => verifier.Replace("A==", "B=="),
            "empty" => "", "md5" => "md5" + new string('a', 32), _ => verifier
        };
        if (name is not ("enable" or "no verifier")) Write(credential, value);
        if (name == "readable") File.SetUnixFileMode(credential, fileMode | UnixFileMode.OtherRead);
        if (name == "link")
        {
            File.Move(credential, credential + ".target");
            File.CreateSymbolicLink(credential, credential + ".target");
        }
        foreach (var tool in new[] { "postgres", "initdb", "pg_ctl", "psql", "pg_controldata", "pg_checksums" })
        {
            var script = Path.Combine(bin, tool);
            Write(script, """
                #!/bin/sh
                cd "${0%/*}" || exit 1
                name=${0##*/}
                if [ "$1" = --version ]; then echo "$name (PostgreSQL) 17.2"; exit 0; fi
                case "$name" in
                  pg_controldata) echo "Database cluster state: shut down" ;;
                  pg_checksums) exit 0 ;;
                  postgres)
                    echo "$@" >> arguments
                    /bin/cat > input
                    [ "$1" = --single ] || exit 1
                    [ ! -f refuse ] || { echo 'enrollment_result = "refused"'; exit 0; }
                    echo 'enrollment_result = "scope_exact"' ;;
                  *) exit 1 ;;
                esac
                """);
            File.SetUnixFileMode(script, directoryMode);
        }
        if (name == "postgres refusal") Write(Path.Combine(bin, "refuse"), "1");
        var host = new MacLocalInstallation(root, area, me, profile)
        {
            InstalledRouteFile = path, HandoverDirectory = handover, InstallerUserId = me
        };
        for (int attempt = 1; attempt <= (name == "retry" ? 2 : 1); attempt++)
        {
            var before = File.ReadAllText(hba);
            var backup = Folder(area, $"backup-{attempt}");
            Folder(backup, "pg_tblspc");
            foreach (var file in Directory.GetFiles(database)) File.Copy(file, Path.Combine(backup, Path.GetFileName(file)));
            if (name == "different backup") Write(Path.Combine(backup, "pg_hba.conf"), closed + " ");
            var enable = name == "enable";
            string[] command = [enable ? "enable-installed-sender" : "connect-installed-sender",
                backup, workspace.ToString("D"), "--closed-sha256", pin];
            using var output = new StringWriter();
            var stdout = Console.Out;
            var stderr = Console.Error;
            bool refused = false;
            try
            {
                Console.SetOut(output);
                Console.SetError(output);
                await (Task)run.Invoke(host, [command, CancellationToken.None])!;
            }
            catch (LocalSetupException error)
            {
                if (error.ToString().Contains(verifier)) return false;
                if (name == "locked" && error.Message != "The installed sender requires a stopped named production profile and workspace.") return false;
                refused = true;
            }
            finally { Console.SetOut(stdout); Console.SetError(stderr); }
            var printed = output.ToString();
            var after = File.ReadAllText(hba);
            if (printed.Contains(verifier)) return false;
            if (refused)
                return after == before && name switch
                {
                    "postgres refusal" => File.Exists(input) && File.ReadAllLines(arguments).Length == 1,
                    "connect" or "retry" or "enable" or "scope guard" or "history guard" or "second setup" => false,
                    _ => !File.Exists(input) && !File.Exists(arguments)
                };
            if (name is not ("connect" or "retry" or "enable" or "scope guard" or "history guard" or "second setup")) return false;
            var sql = File.ReadAllText(input);
            var calls = File.ReadAllLines(arguments);
            var qualification = MacLocalPersonalRoute.Read(path, deployment, profile, me, me).RouteSha256;
            if (calls.Length != attempt || calls.Any(call => call != $"--single -D {database} orchestrix") ||
                after != (enable ? closed : scoped) || new[] { provider, qualification, epoch.ToString("D") }
                    .Any(field => !sql.Contains(field) || !printed.Contains(field))) return false;
            if (enable) return sql.Contains("SET enabled=true") && !sql.Contains(verifier) && !sql.Contains("PASSWORD");
            if (!sql.Contains($"ALTER ROLE {role} LOGIN PASSWORD '{verifier}'") ||
                !sql.Contains($"rolpassword='{verifier}'") || sql.Contains("SET enabled=true")) return false;
            if (name == "second setup")
            {
                var update = sql.IndexOf($"SET provider_ref='{provider}'", StringComparison.Ordinal);
                var login = sql.IndexOf($"ALTER ROLE {role} LOGIN PASSWORD '{verifier}'", StringComparison.Ordinal);
                return update >= 0 && login > update && !sql[update..login].Contains("NOT rolcanlogin");
            }
            if (name == "scope guard")
                return sql.Contains($"enabled OR deployment_id<>'{deployment:D}' OR workspace_id<>'{workspace:D}'");
            if (name == "history guard")
                return sql.Contains("orchestration.scheduled_jobs") && sql.Contains($"provider_id IN (a.provider_ref,'{provider}')");
        }
        return true;
    }
}
