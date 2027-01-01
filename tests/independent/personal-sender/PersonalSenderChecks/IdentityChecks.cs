using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using static Checks;

/// <summary>The rule for a sender with its own account, and the installer's settings that describe it.</summary>
internal static class IdentityChecks
{
    private const uint Owner = 501, Sender = 498, Guard = 499;
    private const string Home = "/Library/Confluxor/sender", Socket = "/Library/Confluxor/guard-socket";
    private static readonly Guid Deployment = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly PersonalSenderService Good = new(1, PersonalSenderService.ExpectedPurpose, Deployment, "work",
        Owner, Sender, Guard, Home, Socket);
    private static readonly PersonalSenderInstallation Installation = new(Deployment, "work");

    private static DedicatedProviderSender.Configuration Configuration(uint sender = Sender, uint worker = Owner) =>
        new(1, sender, worker, null!, "", 1, null, "", null, null, RequireCommittedHandoff: true) { PersonalInstallation = Installation };

    internal static async Task Run(Checks checks)
    {
        // The rule itself. It takes the user ID as a value, so other accounts can be tested without creating them.
        await checks.Check("a sender under its own account is accepted", () =>
            Require(Good.Permits(Configuration(), Installation, Home, Sender), "refused"));
        await checks.Check("the default installation without a profile is accepted", () =>
            Require((Good with { Profile = null }).Permits(Configuration() with { PersonalInstallation = new(Deployment, null) },
                new(Deployment, null), Home, Sender), "refused"));
        foreach (var (name, permitted) in new (string, Func<bool>)[]
        {
            ("a program under the owner's account", () => Good.Permits(Configuration(), Installation, Home, Owner)),
            ("a program under the guard's account", () => Good.Permits(Configuration(), Installation, Home, Guard)),
            ("a program under another account", () => Good.Permits(Configuration(), Installation, Home, 502)),
            ("root", () => Good.Permits(Configuration(), Installation, Home, 0)),
            ("a sender configuration for another sender account", () => Good.Permits(Configuration(sender: 497), Installation, Home, Sender)),
            ("a sender configuration for another owner", () => Good.Permits(Configuration(worker: 502), Installation, Home, Sender)),
            ("a sender configuration with one shared account", () => Good.Permits(Configuration(worker: Sender), Installation, Home, Sender)),
            ("another folder", () => Good.Permits(Configuration(), Installation, Home + "2", Sender)),
            ("a folder below the sender's folder", () => Good.Permits(Configuration(), Installation, Home + "/a", Sender)),
            ("another installation in the settings", () => (Good with { Deployment = Guid.NewGuid() }).Permits(Configuration(), Installation, Home, Sender)),
            ("another profile in the settings", () => (Good with { Profile = "home" }).Permits(Configuration(), Installation, Home, Sender)),
            ("no profile in the settings", () => (Good with { Profile = null }).Permits(Configuration(), Installation, Home, Sender)),
            ("another installation at the receiver", () => Good.Permits(Configuration(), Installation with { Deployment = Guid.NewGuid() }, Home, Sender)),
            ("a receiver without a personal installation", () => Good.Permits(Configuration() with { PersonalInstallation = null }, null, Home, Sender)),
            ("a sender configuration without a personal installation", () => Good.Permits(Configuration() with { PersonalInstallation = null }, Installation, Home, Sender)),
            ("a sender without the committed handoff", () => Good.Permits(Configuration() with { RequireCommittedHandoff = false }, Installation, Home, Sender)),
            ("settings that are not valid", () => (Good with { GuardUserId = Sender }).Permits(Configuration(), Installation, Home, Sender))
        })
            await checks.Check("refused: " + name, () => Require(!permitted(), "accepted"));

        // What the settings may contain.
        await checks.Check("valid settings are accepted", () => Require(Good.Valid && (Good with { Profile = null }).Valid, "refused"));
        foreach (var (name, settings) in new (string, PersonalSenderService)[]
        {
            ("another version", Good with { Version = 2 }), ("another purpose", Good with { Purpose = "other" }),
            ("an empty installation", Good with { Deployment = Guid.Empty }),
            ("the owner as root", Good with { OwnerUserId = 0 }), ("the sender as root", Good with { SenderUserId = 0 }),
            ("the guard as root", Good with { GuardUserId = 0 }),
            ("the owner as sender", Good with { SenderUserId = Owner }), ("the owner as guard", Good with { GuardUserId = Owner }),
            ("the sender as guard", Good with { GuardUserId = Sender }),
            ("macOS's shared nobody account", Good with { SenderUserId = unchecked((uint)-2) }),
            ("an empty profile", Good with { Profile = "" }), ("a profile with a path", Good with { Profile = "../work" }),
            ("a profile with a capital", Good with { Profile = "Work" }), ("a long profile", Good with { Profile = new('a', 33) }),
            ("a profile that starts with a digit", Good with { Profile = "1work" }), ("a profile that starts with '-'", Good with { Profile = "-work" }),
            ("a profile that ends with '-'", Good with { Profile = "work-" }), ("a profile with '--'", Good with { Profile = "wo--rk" }),
            ("a profile with a space", Good with { Profile = "wo rk" }),
            ("a relative sender folder", Good with { SenderDirectory = "Library/sender" }),
            ("a sender folder with '..'", Good with { SenderDirectory = "/Library/../sender" }),
            ("a sender folder with a final slash", Good with { SenderDirectory = Home + "/" }),
            ("the root folder", Good with { SenderDirectory = "/" }),
            ("a relative socket folder", Good with { GuardSocketDirectory = "guard" }),
            ("a socket folder inside the sender's folder", Good with { GuardSocketDirectory = Home + "/guard" }),
            ("a sender folder inside the socket folder", Good with { SenderDirectory = Socket + "/sender" }),
            ("a socket name longer than macOS allows", Good with { GuardSocketDirectory = "/" + new string('a', 92) }),
            ("a socket name whose accents make it too long", Good with { GuardSocketDirectory = "/" + new string('a', 90) + "é" })
        })
            await checks.Check("settings are refused with " + name, () => Require(!settings.Valid, "accepted"));
        await checks.Check("the longest profile and socket name are accepted", () =>
            Require((Good with { Profile = new('a', 32) }).Valid && (Good with { Profile = "a-1" }).Valid &&
                (Good with { GuardSocketDirectory = "/" + new string('a', 91) }).Valid &&
                (Good with { GuardSocketDirectory = "/" + new string('a', 89) + "é" }).Valid, "refused"));
        await checks.Check("folders that differ only in case count as the same folder on macOS", () =>
            Require(!(Good with { GuardSocketDirectory = Home.ToUpperInvariant() }).Valid &&
                !(Good with { GuardSocketDirectory = Home.ToUpperInvariant() + "/guard" }).Valid, "accepted"), macOnly: true);

        // Reading the installer's file. The current user plays the installer, because the checks do not run as root.
        var me = PosixPrivateStorage.User;
        await checks.Check("the installer's settings are read", () =>
            Require(PersonalSenderService.Load(Write(checks.Folder(), Good), me) == Good, "different"));
        await checks.Check("settings that do not belong to root are refused by default", () =>
            Refused(() => PersonalSenderService.Load(Write(checks.Folder(), Good)), "the current user's file"));
        await checks.Check("a file that belongs to root is read by default", () =>
            Require(PosixPrivateStorage.ReadInstallerFile(OperatingSystem.IsMacOS() ? "/private/etc/hosts" : "/etc/hosts", 1 << 20).Length > 0, "empty"));
        await checks.Check("a root-owned file is refused when another account is the installer", () =>
            Refused(() => PosixPrivateStorage.ReadInstallerFile(OperatingSystem.IsMacOS() ? "/private/etc/hosts" : "/etc/hosts", 1 << 20, me), "root's file"));
        await checks.Check("only the installer's own files and folders count, and none that others may change", () =>
        {
            bool Trusted(uint owner, uint mode, bool above = false) =>
                PosixPrivateStorage.InstallerOnly(owner, mode, installer: 0, above);
            Require(Trusted(0, 0x81A4) && Trusted(0, 0x41ED) && Trusted(0, 0x43FF, above: true), "root");
            Require(!Trusted(501, 0x81A4) && !Trusted(498, 0x41ED) && !Trusted(501, 0x41ED, above: true), "another account");
            Require(!Trusted(0, 0x41FD) && !Trusted(0, 0x41EF) && !Trusted(0, 0x43FF), "others may write");
        });
        await checks.Check("every folder above the settings counts, not only the last one", () =>
        {
            const uint Folder = 0x41ED, Shared = 0x43FF;
            Require(PosixPrivateStorage.InstallerChain([(0, Folder), (0, Shared), (0, Folder)], 0), "root's folders");
            foreach (var position in new[] { 0, 1, 2 })
            {
                var chain = Enumerable.Range(0, 3).Select(i => (i == position ? 501u : 0u, Folder)).ToArray();
                Require(!PosixPrivateStorage.InstallerChain(chain, 0), "another account's folder at " + position);
            }
            Require(!PosixPrivateStorage.InstallerChain([(0, Folder), (0, Shared)], 0) && !PosixPrivateStorage.InstallerChain([], 0), "shared or empty");
            var folder = checks.Folder();
            using var opened = PosixPrivateStorage.OpenInstallerFolder(folder, out var seen);
            // "/" and each folder of the path, with their real owners.
            Require(seen.Count == folder.Split('/').Length && seen[0].Owner == 0 && seen[^2].Owner == me && seen[^1].Owner == me, string.Join(' ', seen));
        });
        await checks.Check("the shared temporary folder is refused as a settings folder", () =>
        {
            var path = Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : "/tmp", "ps-" + Guid.NewGuid().ToString("N"));
            try
            {
                Refused(() => PosixPrivateStorage.ReadInstallerFile(Write(path, Good, folder: false), 4096), "file");
                Refused(() => PosixPrivateStorage.ReadInstallerFile(path, 4096, me), "the installer's file in root's shared folder");
            }
            finally { File.Delete(path); }
        });
        foreach (var mode in new[] { 0b110_110_100, 0b110_100_110 })
            await checks.Check($"a settings file that others may change is refused ({Convert.ToString(mode, 8)})", () =>
            {
                var path = Write(checks.Folder(), Good);
                File.SetUnixFileMode(path, (UnixFileMode)mode);
                Refused(() => PersonalSenderService.Load(path, me), "mode");
            });
        foreach (var mode in new[] { 0b111_111_101, 0b111_101_111 })
            await checks.Check($"a settings folder that others may change is refused ({Convert.ToString(mode, 8)})", () =>
            {
                var path = Write(checks.Folder(), Good);
                File.SetUnixFileMode(Path.GetDirectoryName(path)!, (UnixFileMode)mode);
                Refused(() => PersonalSenderService.Load(path, me), "mode");
            });
        await checks.Check("a settings folder that others may change is refused even with the sticky bit", () =>
            Refused(() => PosixPrivateStorage.ReadInstallerFile(Write(checks.Folder(0b001_111_111_111), Good), 4096, me), "sticky"));
        await checks.Check("a settings file or folder with an extra access rule is refused", () =>
        {
            foreach (var target in new[] { "file", "folder" })
            {
                var path = Write(checks.Folder(), Good);
                using var chmod = Process.Start("/bin/chmod", ["+a", "everyone allow write", target == "file" ? path : Path.GetDirectoryName(path)!]);
                chmod.WaitForExit();
                Require(chmod.ExitCode == 0, "chmod");
                Refused(() => PersonalSenderService.Load(path, me), target);
            }
        }, macOnly: true);
        await checks.Check("a settings file with a second name is refused", () =>
        {
            var path = Write(checks.Folder(), Good);
            Run("/bin/ln", path, path + "-2");
            Refused(() => PersonalSenderService.Load(path, me), "hard link");
        });
        await checks.Check("a pipe or a folder in place of the settings is refused at once", () =>
        {
            var pipe = Path.Combine(checks.Folder(), "sender.json");
            Run("/usr/bin/mkfifo", "-m", "644", pipe);
            Refused(() => PersonalSenderService.Load(pipe, me), "pipe");
            var folder = Path.Combine(checks.Folder(), "sender.json");
            Directory.CreateDirectory(folder);
            Refused(() => PersonalSenderService.Load(folder, me), "folder");
        });
        await checks.Check("a folder above the settings that others may change is refused", () =>
        {
            foreach (var mode in new[] { 0b111_111_101, 0b111_101_111 })
            {
                var path = Below(checks.Folder(mode));
                Refused(() => PersonalSenderService.Load(path, me), "mode");
            }
        });
        await checks.Check("a folder above the settings with an extra access rule is refused", () =>
        {
            var above = checks.Folder();
            var path = Below(above);
            Require(PersonalSenderService.Load(path, me) == Good, "refused before the rule");
            Run("/bin/chmod", "+a", "everyone allow add_subdirectory", above);
            Refused(() => PersonalSenderService.Load(path, me), "access rule");
        }, macOnly: true);
        await checks.Check("a link above the settings folder is refused", () =>
        {
            var above = checks.Folder();
            Below(above);
            Directory.CreateSymbolicLink(above + "-link", above);
            Refused(() => PersonalSenderService.Load(Path.Combine(above + "-link", "inner", "sender.json"), me), "link");
        });
        await checks.Check("only one spelling of the settings path is accepted", () =>
        {
            var path = Write(checks.Folder(), Good);
            var folder = Path.GetDirectoryName(path)!;
            foreach (var other in new[] { folder + "//sender.json", folder + "/./sender.json", folder + "/x/../sender.json", path + "/", "/" + path, "sender.json", "" })
                Refused(() => PersonalSenderService.Load(other, me), other);
        });
        await checks.Check("a link in place of the settings or their folder is refused", () =>
        {
            var folder = checks.Folder();
            var path = Write(folder, Good);
            File.CreateSymbolicLink(Path.Combine(folder, "link"), path);
            Refused(() => PersonalSenderService.Load(Path.Combine(folder, "link"), me), "file");
            Directory.CreateSymbolicLink(folder + "-link", folder);
            Refused(() => PersonalSenderService.Load(Path.Combine(folder + "-link", Path.GetFileName(path)), me), "folder");
        });
        await checks.Check("missing settings are refused, not treated as switched off", () =>
            Refused(() => PersonalSenderService.Load(Path.Combine(checks.Folder(), "none.json"), me), "missing"));
        foreach (var (name, text) in new[]
        {
            ("an extra field", Edit(json => json["extra"] = 1)), ("a missing field", Edit(json => json.Remove("guardUserId"))),
            ("a missing profile", Edit(json => json.Remove("profile"))),
            ("a field in another case", Edit(json => { json.Remove("version"); json["Version"] = 1; })),
            ("a repeated field", Text(Good).Replace("\"version\":1", "\"version\":1,\"version\":1")),
            ("a negative user ID", Edit(json => json["ownerUserId"] = -1)),
            ("a user ID as text", Edit(json => json["ownerUserId"] = "501")),
            ("a value that breaks a rule", Edit(json => json["senderUserId"] = 501)),
            ("text after it", Text(Good) + "{}"), ("nothing", ""), ("null", "null"), ("too much text", Text(Good) + new string(' ', 4096))
        })
            await checks.Check("a settings file is refused with " + name, () =>
            {
                var path = Path.Combine(checks.Folder(), "sender.json");
                File.WriteAllText(path, text);
                Refused(() => PersonalSenderService.Load(path, me), name);
            });

        // Together with today's rule.
        var managed = new DedicatedProviderSender.Configuration(1, me, me + 1, null!, "", 1, null, "", null, null, RequireCommittedHandoff: true);
        await checks.Check("a managed sender keeps its rule and needs no settings", () =>
        {
            Require(PersonalSenderInstallation.Allows(managed, null, "/x"), "separate accounts");
            Require(!PersonalSenderInstallation.Allows(managed with { WorkerUid = me }, null, "/x"), "one account");
        });
        await checks.Check("without the installer's settings, separate accounts stay refused on a personal Mac", () =>
            Require(!PersonalSenderInstallation.Allows(managed with { PersonalInstallation = Installation }, Installation, Home), "accepted"));
        await checks.Check("today's personal sender still needs one account and its folder in the owner's home", () =>
        {
            var home = checks.Folder();
            var folder = Directory.CreateDirectory(Path.Combine(home, ".confluxor-local-profiles", "work", "profile", "engineering", "sender")).FullName;
            var root = Path.Combine(home, ".confluxor-local-profiles", "work");
            File.SetUnixFileMode(root, (UnixFileMode)0b111_000_000);
            File.WriteAllText(Path.Combine(root, "installation"), $"named-v1:work:{Deployment:D}");
            File.SetUnixFileMode(Path.Combine(root, "installation"), (UnixFileMode)0b110_000_000);
            var before = Environment.GetEnvironmentVariable("HOME");
            Environment.SetEnvironmentVariable("HOME", home);
            try
            {
                var personal = managed with { PersonalInstallation = Installation };
                Require(PersonalSenderInstallation.Allows(personal with { WorkerUid = me }, Installation, folder), "one account");
                Require(!PersonalSenderInstallation.Allows(personal, Installation, folder), "separate accounts without the installer's settings");
            }
            finally { Environment.SetEnvironmentVariable("HOME", before); }
        }, macOnly: true);
        var service = Good with { OwnerUserId = me + 1, SenderUserId = me, GuardUserId = me + 2 };
        await checks.Check("with the installer's settings, the new rule decides", () =>
        {
            Require(PersonalSenderInstallation.Allows(managed with { PersonalInstallation = Installation }, Installation, Home, service), "refused");
            Require(!PersonalSenderInstallation.Allows(managed with { PersonalInstallation = Installation, WorkerUid = me }, Installation, Home, service),
                "one shared account");
            Require(!PersonalSenderInstallation.Allows(managed, null, Home, service), "managed sender with personal settings");
        }, macOnly: true);
        await checks.Check("the new form is refused outside macOS", () =>
            Require(OperatingSystem.IsMacOS() || !PersonalSenderInstallation.Allows(managed with { PersonalInstallation = Installation },
                Installation, Home, service), "accepted"));
        await checks.Check("the saved form of today's configuration does not change", () =>
        {
            // Its hash is pinned, so one extra field would stop every installed sender.
            var saved = JsonSerializer.Serialize(new PersonalSenderInstallation(Deployment, "work"), QualifiedGateway.Json);
            Require(saved == $$"""{"deployment":"{{Deployment:D}}","profile":"work"}""", saved);
        });
    }

    private static string Text(PersonalSenderService settings) => JsonSerializer.Serialize(new
    {
        version = settings.Version, purpose = settings.Purpose, deployment = settings.Deployment, profile = settings.Profile,
        ownerUserId = settings.OwnerUserId, senderUserId = settings.SenderUserId, guardUserId = settings.GuardUserId,
        senderDirectory = settings.SenderDirectory, guardSocketDirectory = settings.GuardSocketDirectory
    });

    private static string Below(string above) =>
        Write(Directory.CreateDirectory(Path.Combine(above, "inner"), (UnixFileMode)0b111_101_101).FullName, Good);

    private static void Run(string program, params string[] arguments)
    {
        using var process = Process.Start(program, arguments);
        process.WaitForExit();
        Require(process.ExitCode == 0, program);
    }

    private static string Edit(Action<JsonObject> change)
    {
        var json = JsonNode.Parse(Text(Good))!.AsObject();
        change(json);
        return json.ToJsonString();
    }

    private static string Write(string target, PersonalSenderService settings, bool folder = true)
    {
        var path = folder ? Path.Combine(target, "sender.json") : target;
        File.WriteAllText(path, Text(settings));
        File.SetUnixFileMode(path, (UnixFileMode)0b110_100_100);
        return path;
    }
}
