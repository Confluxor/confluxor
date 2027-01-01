using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Confluxor.CredentialGuard;
using Confluxor.SenderSetup;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

[assembly: System.Runtime.Versioning.UnsupportedOSPlatform("windows")]

/// <summary>Stands for a sudden end of the setup program, for example a power failure. Nothing may catch it.</summary>
internal sealed class PowerFailure : Exception;

/// <summary>
/// Answers the macOS tools from memory and changes no account, service or process of this computer. An unknown command is an
/// error, so the setup can use only what is listed here. An answer has only what the real tool writes to its output, because
/// the setup drops the error stream. RealTools compares the answers with the real tools where reading is enough. The commands
/// that change something need a virtual Mac.
/// </summary>
internal sealed class PretendMac : IDisposable
{
    internal const uint Owner = 501;
    internal readonly SetupLayout At;
    internal readonly Dictionary<string, Dictionary<string, string>> Accounts = [];
    internal readonly Dictionary<string, string> Owners = [];
    internal readonly HashSet<string> Loaded = [], Off = [], UserSessions = [];
    internal readonly List<(int Id, string User, string Real, string State)> Processes = [];
    internal readonly Dictionary<string, string> UserFolders = [], Aliases = [];
    internal readonly List<string> Commands = [];
    private readonly HashSet<string> ending = []; // macOS takes a moment to end a service.
    internal string Version = "27.0", Machine = "arm64";
    internal bool GuardStarts = true, Exclusion = true, FindTrouble;
    internal Action? GuardStops;
    /// <summary>The number of the step, from 1, that fails, or at which the power fails before, in or after it. A step is a
    /// command, or one point before or in a change of a file or folder. "In" and "after" exist only for commands, because the
    /// next step's "before" is the same moment for a file.</summary>
    internal int Steps, FailAt, CrashBefore, CrashAfter, CrashIn;
    // The first sign-in. The proof is signed with this key and names what is really installed, unless a check changes it.
    internal const string Self = "/pretended/sender-setup";
    internal static readonly string Account = new('A', 64);
    internal readonly ECDsa ProofKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    internal Func<SenderProof.Payload, SenderProof.Payload?> Proof = proof => proof;
    internal ECDsa? OtherKey;
    internal bool LimitHolds = true, SenderAccepts = true, SenderStarts = true;
    internal int Proofs;
    internal Action? SenderChecks;
    /// <summary>The exit code of the program that refreshes the lists. It gets the number of the refresh, from 1.</summary>
    internal Func<int, int> Refresh = _ => 0;
    internal int Refreshes;
    internal bool ListsStart = true;
    internal (int Code, string Output)? PrintDisabled;
    internal static readonly byte[] CertificateList = MadeUpList(DateTimeOffset.UtcNow.AddDays(9));
    /// <summary>What another program does before each step. It has the rights of the sender's account only by agreement.</summary>
    internal Action? Meanwhile;
    private TcpListener? sender;
    private int senderProcess, guardProcess;
    internal string? RealGuard;
    /// <summary>Commands that ran while another program could have started its own work.</summary>
    internal int Unlocked;
    internal string Lock => Path.Combine(At.Library, "Confluxor", "chatgpt.lock");
    private readonly List<Process> started = [];
    private int nextProcess = 1000;

    internal PretendMac(string folder)
    {
        At = new(folder);
        InstalledFolder.Changing = Changing;
        Directory.CreateDirectory(Path.Combine(folder, "LaunchDaemons"));
        foreach (var (name, program) in new[] { ("guard", SetupLayout.GuardProgramName), ("sender", SetupLayout.SenderProgramName),
            ("sender", SetupLayout.TlsHelperName), ("sender", SetupLayout.OwnerHelperName), (SetupLayout.ListsFolderName, SetupLayout.ListsProgramName) })
        {
            var place = Path.Combine(At.Package, name);
            Directory.CreateDirectory(Path.Combine(place, "part"));
            File.WriteAllText(Path.Combine(place, program), program);
            File.SetUnixFileMode(Path.Combine(place, program), Mode("755"));
            File.WriteAllText(Path.Combine(place, "part", "library.dll"), name);
        }
        Directory.CreateDirectory(At.PackagedTransport);
        foreach (var name in new[] { "bridge.dylib", "root.der" }) File.WriteAllText(Path.Combine(At.PackagedTransport, name), name);
        Home = Path.Combine(folder, "owner-home");
        Directory.CreateDirectory(Home);
        Accounts["/Users/root"] = new() { ["UniqueID"] = "0", ["NFSHomeDirectory"] = "/var/root" };
        Accounts["/Users/nobody"] = new() { ["UniqueID"] = "-2" };
        Accounts["/Users/owner"] = new() { ["UniqueID"] = "501", ["RealName"] = "The Owner", ["NFSHomeDirectory"] = Home };
        Accounts["/Groups/staff"] = new() { ["PrimaryGroupID"] = "20" };
    }

    internal string Home { get; }
    internal static UnixFileMode Mode(string octal) => (UnixFileMode)Convert.ToInt32(octal, 8);

    internal SenderSetup Setup(double seconds = 0.15) => new(At, Run, Confluxor.Worker.Management.PosixPrivateStorage.User, TimeSpan.FromSeconds(seconds), Self);

    /// <summary>Everything that a setup could leave behind, as text.</summary>
    internal string Picture()
    {
        var files = Directory.EnumerateFileSystemEntries(At.Library, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
            .Where(path => path != Lock) // It always stays, because deleting a lock would let two programs in. OneAtATime checks it.
            // A socket's mode and a link's target are not the setup's.
            .Select(path => path + (new FileInfo(path).LinkTarget is null ? " " + Convert.ToString((int)File.GetUnixFileMode(path), 8) : " link"));
        var accounts = Accounts.Select(entry => entry.Key + " " + string.Join(",", entry.Value.OrderBy(pair => pair.Key, StringComparer.Ordinal)));
        return string.Join('\n', files.Concat(accounts).Concat(Loaded.Select(name => "loaded " + name)).Concat(Off.Select(name => "off " + name))
            .Concat(Processes.Select(process => "process of " + process.User)).Concat(UserFolders.Keys).Order(StringComparer.Ordinal));
    }

    internal (int Code, string Output) Run(string program, params string[] arguments)
    {
        Commands.Add(program + " " + string.Join(' ', arguments));
        using (var free = InstalledServices.TryLock(Lock)) if (free is not null) Unlocked++;
        var step = ++Steps;
        Meanwhile?.Invoke();
        if (step == CrashBefore) throw new PowerFailure();
        if (step == FailAt) return (1, "");
        // dscl makes a new entry first, and writes the value into it afterwards.
        if (step == CrashIn && arguments is [_, "-create", var made, ..] && Accounts.TryAdd(made, [])) throw new PowerFailure();
        var answer = Answer(program, arguments);
        if (step == CrashAfter) throw new PowerFailure();
        return answer;
    }

    private void Changing()
    {
        var step = ++Steps;
        Meanwhile?.Invoke();
        if (step == CrashBefore) throw new PowerFailure();
        if (step == FailAt) throw new IOException("Simulated.");
    }

    private (int, string) Answer(string program, string[] arguments)
    {
        switch (program, arguments)
        {
            case ("/usr/bin/uname", ["-m"]): return (0, Machine + "\n");
            case ("/usr/bin/sw_vers", ["-productVersion"]): return (0, Version + "\n");
            case ("/usr/bin/tmutil", ["addexclusion", _]): return (Exclusion ? 0 : 1, "");

            case ("/usr/bin/dscl", [".", "-list", var kind, var key]):
                return (0, string.Concat(Names(kind).Where(name => Accounts[kind + "/" + name].ContainsKey(key))
                    .Select(name => $"{name,-24} {Accounts[kind + "/" + name][key]}\n")));
            case ("/usr/bin/dscl", [".", "-read", var name, .. var keys]):
                var entry = Aliases.GetValueOrDefault(name, name);
                if (!Accounts.TryGetValue(entry, out var read)) return (56, "");
                // A missing value is named only on the error stream, and the exit code is still 0.
                return (0, string.Concat(keys.Order(StringComparer.Ordinal).Select(key =>
                    key == "RecordName" ? "RecordName: " + string.Join(' ', Aliases.Where(other => other.Value == entry).Select(other => other.Key).Prepend(entry).Select(Path.GetFileName)) + "\n"
                    : !read.TryGetValue(key, out var text) ? "" : text.Contains(' ') ? $"{key}:\n {text}\n" : $"{key}: {text}\n")));
            case ("/usr/bin/dscl", [".", "-create", var name, var key, var value]):
                if (!Accounts.TryGetValue(name, out var record)) Accounts[name] = record = [];
                record[key] = value;
                return (0, "");
            case ("/usr/bin/dscl", [".", "-delete", var name]): return (Accounts.Remove(name) ? 0 : 56, "");

            case ("/usr/sbin/chown", ["-R", "-P", var owner, var path]): return (Give(path, owner), "");
            // Without -h the real tool follows a link, and gives away what the link names.
            case ("/usr/sbin/chown", [var owner, var path]): return (Give(Followed(path), owner), "");
            case ("/usr/sbin/chown", ["-h", var owner, var path]): return (Give(Path.Combine(Followed(Path.GetDirectoryName(path)!), Path.GetFileName(path)), owner), "");

            case ("/bin/launchctl", ["print", var target]): return (Loaded.Contains(target) || ending.Remove(target) ? 0 : 113, "");
            case ("/bin/launchctl", ["print-disabled", "system"]):
                if (PrintDisabled is { } answer) return answer;
                return (0, "\n\tdisabled services = {\n" + string.Concat(Off.Select(name => $"\t\t\"{name}\" => disabled\n")) + "\t}\n");
            case ("/bin/launchctl", ["disable", var target]): Off.Add(target["system/".Length..]); return (0, "");
            case ("/bin/launchctl", ["enable", var target]): Off.Remove(target["system/".Length..]); return (0, "");
            case ("/bin/launchctl", ["bootstrap", "system", var file]): return (Start(file), "");
            case ("/bin/launchctl", ["bootout", var target]):
                if (target.StartsWith("user/", StringComparison.Ordinal))
                {
                    UserSessions.Remove(target["user/".Length..]);
                    return (0, "");
                }
                foreach (var process in started) { process.Kill(); process.WaitForExit(); }
                if (!Loaded.Remove(target)) return (3, "");
                if (target.EndsWith(InstalledServices.Guard, StringComparison.Ordinal)) GuardStops?.Invoke();
                else if (target.EndsWith(InstalledServices.Sender, StringComparison.Ordinal))
                {
                    sender?.Stop();
                    Processes.RemoveAll(process => process.Id == senderProcess); // macOS ends the service's program.
                }
                ending.Add(target);
                return (0, "");

            case ("/bin/ps", ["-axo", "pid=,uid=,ruid=,stat="]):
                foreach (var user in UserSessions.Where(user => Processes.All(process => process.User != user)).ToArray()) Processes.Add((nextProcess++, user, user, "S"));
                return (0, "    1     0     0 Ss  \n" + string.Concat(Processes.Select(process => $"{process.Id,5} {process.User,5} {process.Real,5} {process.State}  \n")));
            case ("/bin/kill", ["-9", .. var ids]): return (Processes.RemoveAll(process => process.State != "Z" && ids.Contains(process.Id.ToString(CultureInfo.InvariantCulture))) > 0 ? 0 : 1, "");

            case ("/usr/bin/find", ["/private/var/folders", "-mindepth", "2", "-maxdepth", "2", "-type", "d", "-user", var id]):
                return (FindTrouble ? 1 : 0, string.Concat(UserFolders.Where(folder => folder.Value == id).Select(folder => folder.Key + "\n")));
            case ("/usr/bin/chflags", ["-R", "-P", "nouchg,nouappnd", var folder]): return (Real(program, arguments), ""); // The real tool, in the checks' own folder.
            case ("/usr/bin/sudo", ["-n", "-u", "#501", Self, "proof"]): return SignProof() is { } proof ? (0, proof + "\n") : (1, "");
            case ("/usr/bin/sudo", ["-n", "-u", var user, "/usr/bin/env", "-i", "HOME=/var/empty", var temporary, "DOTNET_EnableDiagnostics=0", "/usr/bin/sandbox-exec", .. var limited])
                when user == "#" + Number(SetupLayout.SenderAccount) && temporary == $"TMPDIR={At.SenderTemporary}/":
                switch (limited)
                {
                    case ["-p", var rules, Self, "try-limit", var socket, _, _] when socket == At.GuardSocket &&
                        rules == File.ReadAllText(At.NetworkLimit) + $"(allow process-exec (literal \"{Self}\"))\n": return (LimitHolds ? 0 : 1, "");
                    case ["-f", var limit, var started, "provider-check-guarded-subscription", ..] when limit == At.NetworkLimit && started == At.SenderProgram:
                        SenderChecks?.Invoke();
                        return (SenderAccepts ? 0 : 1, "");
                }
                goto default;
            case ("/usr/bin/env", ["-i", "HOME=/var/empty", "DOTNET_EnableDiagnostics=0", "/usr/bin/sandbox-exec", "-f", var limit, var refresher, var folder])
                when limit == At.ListsLimit && refresher == At.ListsProgram && folder == At.Lists:
                var code = Refresh(++Refreshes);
                if (code is 0 or 1) PutList(code == 0 ? "a" : "b", CertificateList);
                return (code, code == 0 ? "auth.openai.com Saved http://lists.example/a.crl\n" : code == 1 ? "api.openai.com Failed\n" : "");
            // The real tool, but only where the sender's account may delete: in its own folder, wherever a link leads.
            case ("/usr/bin/sudo", ["-n", "-u", var user, "/bin/rm", "-rf", .. var paths]) when user == "#" + Number(SetupLayout.SenderAccount):
                var mine = paths.Where(path => Path.Exists(Path.GetDirectoryName(path)) && (Followed(Path.GetDirectoryName(path)!) + "/").StartsWith(At.SenderHome + "/", StringComparison.Ordinal)).ToArray();
                if (mine.Length != 0) Real("/bin/rm", ["-rf", .. mine]);
                return (mine.Length == paths.Length ? 0 : 1, "");
            case ("/usr/bin/stat", ["-f", "%i", var folder]):
                using (var opened = PosixPrivateStorage.OpenDirectory(folder)) return (0, PosixPrivateStorage.Identity(opened) + "\n");
            case ("/bin/rm", ["-rf", var path]):
                if (path.Contains("locked", StringComparison.Ordinal)) return (1, "");
                UserFolders.Remove(path);
                return (0, "");
            default: throw new NotSupportedException("The setup used an unexpected command: " + program + " " + string.Join(' ', arguments));
        }
    }

    private IEnumerable<string> Names(string kind) => Accounts.Keys.Where(name => name.StartsWith(kind + "/", StringComparison.Ordinal)).Select(name => name[(kind.Length + 1)..]);

    private string Number(string account) => Accounts["/Users/" + account]["UniqueID"];

    private string? SignProof()
    {
        Proofs++;
        if (!Loaded.Contains("system/" + InstalledServices.Guard)) return null;
        var settings = JsonNode.Parse(File.ReadAllText(At.GuardSettings))!["proof"]!;
        string Text(string name) => settings[name]!.GetValue<string>();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var payload = Proof(new(1, SenderProof.Purpose, new(Guid.Parse(Text("deployment")), Text("profile"), Text("routeSha256"), Account, Text("model"), Text("destination"),
            GuardInstalledFiles.Folder(At.GuardPrograms), GuardInstalledFiles.Folder(At.SenderPrograms), GuardInstalledFiles.File(At.TlsHelper), GuardInstalledFiles.File(At.NetworkLimit)),
            now - 1000, Proofs, now - 500, now + 50_000, null));
        return payload is null ? null : Convert.ToBase64String(SenderProof.Sign(payload, OtherKey ?? ProofKey));
    }

    /// <summary>Where a path really leads, through every link below the checks' own folder.</summary>
    private string Followed(string path)
    {
        if (path.Length <= At.Library.Length) return path;
        var entry = Path.Combine(Followed(Path.GetDirectoryName(path)!), Path.GetFileName(path));
        return new FileInfo(entry).LinkTarget is { } target ? Followed(target) : entry;
    }

    private int Give(string path, string owner)
    {
        if (!Path.Exists(path)) return 1;
        Owners[path] = owner;
        return 0;
    }

    private int Start(string file)
    {
        var values = XDocument.Parse(File.ReadAllText(file)).Root!.Element("dict")!.Elements().Chunk(2).ToDictionary(pair => pair[0].Value, pair => pair[1]);
        var label = values["Label"].Value;
        if (Off.Contains(label) || label == InstalledServices.Lists && !ListsStart || !Loaded.Add("system/" + label)) return 5;
        if (label == InstalledServices.Lists) return 0; // It runs as root, so it has no account of its own.
        var id = Accounts["/Users/" + values["UserName"].Value]["UniqueID"];
        UserSessions.Add(id);
        foreach (var kind in new[] { "open", "locked" }) UserFolders[$"/private/var/folders/zz/{id}{kind}"] = id;
        var command = values["ProgramArguments"].Elements().Select(part => part.Value).ToArray();
        if (label == InstalledServices.Sender)
        {
            Processes.Add((senderProcess = nextProcess++, id, id, "S"));
            if (!SenderStarts) return 0;
            File.WriteAllText(At.SenderSocket, "");
            sender = new TcpListener(IPAddress.Loopback, JsonNode.Parse(File.ReadAllText(At.Route))!["port"]!.GetValue<int>());
            sender.Start();
            return 0;
        }
        if (RealGuard is null)
        {
            if (!GuardStarts) return 0;
            File.WriteAllBytes(Path.Combine(At.GuardKey, "proof-key.pub"), ProofKey.ExportSubjectPublicKeyInfo());
            File.WriteAllText(At.GuardSocket, "");
            Processes.RemoveAll(process => process.Id == guardProcess); // The one before a restart.
            Processes.Add((guardProcess = nextProcess++, id, id, "S"));
            return 0;
        }
        // The real guard, under this user instead of the hidden account. The owner must be another account than the guard.
        var settings = JsonNode.Parse(File.ReadAllText(command[2]))!;
        settings["guardUserId"] = Confluxor.Worker.Management.PosixPrivateStorage.User;
        settings["ownerUserId"] = Confluxor.Worker.Management.PosixPrivateStorage.User + 1;
        File.WriteAllText(command[2], settings.ToJsonString());
        var start = new ProcessStartInfo(command[0], command[1..]) { WorkingDirectory = values["WorkingDirectory"].Value };
        foreach (var pair in values["EnvironmentVariables"].Elements().Chunk(2)) start.Environment[pair[0].Value] = pair[1].Value;
        started.Add(Process.Start(start)!);
        return 0;
    }

    /// <summary>Like the refresh program: a public file, and the lock that it leaves.</summary>
    internal void PutList(string letter, byte[] list)
    {
        var file = Path.Combine(At.Lists, new string(letter[0], 64) + ".crl");
        File.WriteAllBytes(file, list);
        File.SetUnixFileMode(file, Mode("644"));
        File.WriteAllText(Path.Combine(At.Lists, "refresh.lock"), "");
        File.SetUnixFileMode(Path.Combine(At.Lists, "refresh.lock"), Mode("600"));
    }

    internal static byte[] MadeUpList(DateTimeOffset end)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var made = new CertificateRequest("CN=made-up issuer", key, HashAlgorithmName.SHA256);
        made.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        made.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(made.PublicKey, false));
        using var issuer = made.CreateSelfSigned(end.AddDays(-20), end.AddDays(20));
        return new CertificateRevocationListBuilder().Build(issuer, 1, end, HashAlgorithmName.SHA256, thisUpdate: end.AddDays(-10));
    }

    private static int Real(string program, string[] arguments)
    {
        using var process = Process.Start(program, arguments);
        process.WaitForExit();
        return process.ExitCode;
    }

    public void Dispose()
    {
        sender?.Stop();
        ProofKey.Dispose();
        foreach (var process in started)
        {
            if (!process.HasExited) process.Kill();
            process.Dispose();
        }
    }
}
