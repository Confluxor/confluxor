using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.CredentialGuard;
using Confluxor.SenderSetup;
using Confluxor.Worker.Management;
using System.Xml.Linq;

// Usage: FIXTURE simulated|setup-interrupted|removal-interrupted, or FIXTURE real-macos GUARD-FOLDER PROBE. The parts do not depend on each other.
var fixture = args[0];
int passed = 0, failed = 0, folders = 0;
using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var point = key.ExportParameters(false).Q;
var approvalKey = Convert.ToBase64String([4, .. point.X!, .. point.Y!]).Replace('+', '-').Replace('/', '_').TrimEnd('=');
var deployment = Guid.NewGuid();
int senderPort = FreePort(), databasePort = FreePort();
string[] arguments = ["--deployment", deployment.ToString("D"), "--profile", "chatgpt", "--provider", "chatgpt-direct", "--model", "model-1",
    "--approval-key", approvalKey, "--sender-port", $"{senderPort}", "--database-port", $"{databasePort}"];
var request = Try(() => SetupRequest.Parse(arguments, PretendMac.Owner));

switch (args[1])
{
    case "simulated": Values(); Installed(); Refusals(); Strangers(); Removal(); OneAtATime(); break;
    case "setup-interrupted": SetupInterruptions(); break;
    case "removal-interrupted": RemovalInterruptions(); break;
    case "real-macos": RealTools(); RealGuard(args[2]); RealNetworkLimit(args[3]); break;
    default: throw new ArgumentException("Unknown part.");
}
Console.WriteLine($"Sender setup, {args[1]}: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;

void Values()
{
    Check("the values are read", request is { OwnerUserId: 501, Profile: "chatgpt", Provider: "chatgpt-direct", Model: "model-1" } &&
        request.Deployment == deployment && request.SenderPort == senderPort && request.DatabasePort == databasePort);
    foreach (var (name, change) in new (string, Func<string[], string[]>)[]
    {
        ("a missing value", all => all[..^2]), ("an unfinished value", all => all[..^1]), ("an unknown value", all => [.. all, "--more", "1"]),
        ("a value given twice", all => [.. all, "--model", "other"]), ("an empty installation ID", all => With(all, 1, Guid.Empty.ToString("D"))),
        ("a profile with a path", all => With(all, 3, "../x")), ("the default profile", all => With(all, 3, "default")),
        ("a model with a space", all => With(all, 7, "a b")), ("a model with a quote", all => With(all, 7, "a\"b")),
        ("a model that a proof cannot name", all => With(all, 7, "model+1")), ("a long model", all => With(all, 7, new string('m', 129))),
        ("a provider with a quote", all => With(all, 5, "a\"b")), ("a short key", all => With(all, 9, approvalKey[..^1])),
        ("a key that is no point", all => With(all, 9, "BA" + new string('B', 85))), ("a low port", all => With(all, 11, "80")),
        ("equal ports", all => With(all, 11, all[13])), ("a port with a sign", all => With(all, 11, "+4000"))
    })
        Check("refused: " + name, Refused(() => SetupRequest.Parse(change(arguments), PretendMac.Owner)));
    Check("refused: root as the owner", Refused(() => SetupRequest.Parse(arguments, 0)));
    Check("refused: a service account as the owner", Refused(() => SetupRequest.Parse(arguments, 499)));
}

void Installed()
{
    using var mac = NewMac();
    mac.Accounts["/Groups/other"] = new() { ["PrimaryGroupID"] = "498" }; // Used by a group only.
    var before = mac.Picture();
    var setup = mac.Setup();
    Works("the setup finishes", () => setup.Install(request!));
    var at = mac.At;
    var record = Json(at.Record);
    var id = Text(record, "id");
    Check("the record says that the guard is ready", Text(record, "state") == "guard-ready" && Text(record, "senderUserId") == "499" && Text(record, "guardUserId") == "497");
    foreach (var (name, number) in new[] { (SetupLayout.SenderAccount, "499"), (SetupLayout.GuardAccount, "497") })
    {
        mac.Accounts.TryGetValue("/Users/" + name, out var user);
        mac.Accounts.TryGetValue("/Groups/" + name, out var group);
        Check(name + " is a hidden account that nobody can sign in to", user is { Count: 7 } && user["UniqueID"] == number && user["PrimaryGroupID"] == number &&
            user["UserShell"] == "/usr/bin/false" && user["NFSHomeDirectory"] == "/var/empty" && user["IsHidden"] == "1" && user["Password"] == "*" &&
            user["RealName"] == "Confluxor ChatGPT " + id);
        Check(name + " has its own group", group is { Count: 2 } && group["PrimaryGroupID"] == number && group["RealName"] == "Confluxor ChatGPT " + id);
        var first = mac.Commands.FindIndex(command => command.Contains("-create /Users/" + name, StringComparison.Ordinal));
        Check(name + " is marked by its first command", first >= 0 && mac.Commands[first].EndsWith("RealName Confluxor ChatGPT " + id, StringComparison.Ordinal));
    }
    Check("the ledger is where the sender accepts it, outside its own folder", !PosixPrivateStorage.DirectoryTreesOverlap(at.SenderHome, at.SenderLedger));
    var log = File.Exists(at.ServiceFile(InstalledServices.Guard)) ? XDocument.Load(at.ServiceFile(InstalledServices.Guard)).Descendants("key").First(name => name.Value == "StandardErrorPath").ElementsAfterSelf().First().Value : "";
    Check("the guard cannot replace the file that macOS opens for its errors", File.Exists(log) && ModeOf(log) == "600" && mac.Owners.GetValueOrDefault(log) == "497:497" &&
        !mac.Owners.ContainsKey(Path.GetDirectoryName(log)!) && ModeOf(Path.GetDirectoryName(log)!) == "755");
    foreach (var folder in new[] { at.SenderHome, at.SenderLedger, at.SenderSocketFolder, at.SenderTemporary }) Folder(mac, folder, "700", "499:499");
    foreach (var folder in new[] { at.GuardHome, at.GuardSignIn, at.GuardKey, at.GuardTemporary }) Folder(mac, folder, "700", "497:497");
    Folder(mac, at.GuardSocketFolder, "755", "497:497");
    foreach (var folder in new[] { at.Root, at.Programs, at.GuardPrograms, at.SenderPrograms, at.Settings, at.Lists }) Folder(mac, folder, "755", null);
    foreach (var file in new[] { at.GuardSettings, at.SenderSettings, at.NetworkLimit, at.Record, at.ServiceFile(InstalledServices.Guard), Path.Combine(at.GuardPrograms, "part/library.dll") })
        Check("only the administrator changes " + Path.GetFileName(file), ModeOf(file) == "644" && !mac.Owners.ContainsKey(file));
    foreach (var program in new[] { at.GuardProgram, at.SenderProgram, at.TlsHelper }) Check(Path.GetFileName(program) + " can run", ModeOf(program) == "755");

    var guard = Json(at.GuardSettings);
    Check("the guard gets its settings", Text(guard, "version") == "1" && Text(guard, "ownerUserId") == "501" && Text(guard, "senderUserId") == "499" &&
        Text(guard, "guardUserId") == "497" && Text(guard, "socketDirectory") == at.GuardSocketFolder && Text(guard, "signInDirectory") == at.GuardSignIn &&
        Text(guard, "proofKeyDirectory") == at.GuardKey && Text(guard, "ownerApprovalKey") == approvalKey);
    Check("the guard signs for no route yet", guard.ValueKind == JsonValueKind.Object && guard.TryGetProperty("proof", out var proof) &&
        Text(proof, "routeSha256") == new string('0', 64) && Text(proof, "destination") == "https://api.openai.com/v1/responses" &&
        Text(proof, "senderDirectory") == at.SenderPrograms && Text(proof, "tlsHelperFile") == at.TlsHelper && Text(proof, "networkLimitFile") == at.NetworkLimit);
    var sender = Json(at.SenderSettings);
    Check("the sender gets its settings", Text(sender, "purpose") == "confluxor-personal-sender-service-v1" && Text(sender, "deployment") == deployment.ToString() &&
        Text(sender, "senderDirectory") == at.SenderHome && Text(sender, "guardSocketDirectory") == at.GuardSocketFolder);
    Check("only the guard runs", mac.Loaded.SetEquals(["system/" + InstalledServices.Guard]) && !File.Exists(at.ServiceFile(InstalledServices.Sender)));
    if (OperatingSystem.IsMacOS()) Check("macOS accepts the service file", Exit("/usr/bin/plutil", "-lint", "-s", at.ServiceFile(InstalledServices.Guard)) == 0);
    Check("Time Machine leaves the folder out", mac.Commands.Contains("/usr/bin/tmutil addexclusion " + at.Root));
    var picture = mac.Picture();
    Check("a second setup is refused", Refused(() => mac.Setup().Install(request!)) && mac.Picture() == picture);
    Check("the status names both services", mac.Setup().Status() is [var line, var one, var two] && line.Contains("guard is set up", StringComparison.Ordinal) &&
        one.EndsWith("not loaded", StringComparison.Ordinal) && two.EndsWith(": loaded", StringComparison.Ordinal));
    Works("the removal finishes", () => mac.Setup().Uninstall());
    Check("the removal leaves the Mac as it was", Same(mac, before));
    Check("a second removal is refused", Refused(() => mac.Setup().Uninstall()));
    Works("the setup works again after a removal", () => mac.Setup().Install(request!));
}

void Refusals()
{
    foreach (var (name, change) in new (string, Action<PretendMac>)[]
    {
        ("an Intel Mac", mac => mac.Machine = "x86_64"), ("an untested macOS", mac => mac.Version = "28.0"),
        ("an existing setup folder", mac => Directory.CreateDirectory(mac.At.Root)),
        ("a dead link as the setup folder", mac => Directory.CreateSymbolicLink(mac.At.Root, "/nowhere")),
        ("an existing guard service file", mac => File.WriteAllText(mac.At.ServiceFile(InstalledServices.Guard), "")),
        ("an existing sender service file", mac => File.WriteAllText(mac.At.ServiceFile(InstalledServices.Sender), "")),
        ("a loaded service", mac => mac.Loaded.Add("system/" + InstalledServices.Sender)),
        ("a service that was switched off", mac => mac.Off.Add(InstalledServices.Guard)),
        ("a package without the TLS helper", mac => File.Delete(Path.Combine(mac.At.Package, "sender", SetupLayout.TlsHelperName))),
        ("a guard that cannot run", mac => File.SetUnixFileMode(Path.Combine(mac.At.Package, "guard", SetupLayout.GuardProgramName), PretendMac.Mode("644"))),
        ("a package that others can change", mac => File.SetUnixFileMode(mac.At.Package, PretendMac.Mode("777"))),
        ("an account with our name", mac => mac.Accounts["/Users/" + SetupLayout.GuardAccount] = new() { ["UniqueID"] = "300" }),
        ("another name of an account that is ours", mac => { mac.Accounts["/Users/old"] = new() { ["UniqueID"] = "300", ["RealName"] = "Old" }; mac.Aliases["/Users/" + SetupLayout.GuardAccount] = "/Users/old"; }),
        ("an account with our name and no number", mac => mac.Accounts["/Users/" + SetupLayout.GuardAccount] = []),
        ("a group with our name", mac => mac.Accounts["/Groups/" + SetupLayout.SenderAccount] = new() { ["PrimaryGroupID"] = "300" }),
        ("an unknown owner", mac => mac.Accounts.Remove("/Users/owner")),
        ("the earlier sender in this profile", mac => Directory.CreateDirectory(Path.Combine(mac.Home, ".confluxor-local-profiles/chatgpt/profile/engineering/senders/subscription"))),
        ("no free numbers", mac => { for (var id = 450; id < 499; id++) mac.Accounts["/Users/u" + id] = new() { ["UniqueID"] = $"{id}" }; }),
        ("a link in the package", mac => File.CreateSymbolicLink(Path.Combine(mac.At.Package, "sender/part/extra"), "/etc/hosts")),
        ("a linked folder in the package", mac => Directory.CreateSymbolicLink(Path.Combine(mac.At.Package, "sender/part/extra"), "/etc")),
        ("a file that others can change in the package", mac => File.SetUnixFileMode(Path.Combine(mac.At.Package, "sender/part/library.dll"), PretendMac.Mode("666"))),
        ("a folder that others can change in the package", mac => File.SetUnixFileMode(Path.Combine(mac.At.Package, "sender/part"), PretendMac.Mode("777"))),
        ("a record that cannot be read", mac => File.WriteAllText(mac.At.Record, "{}"))
    })
    {
        using var mac = NewMac();
        change(mac);
        var before = mac.Picture();
        Check("refused without a change: " + name, Refused(() => mac.Setup().Install(request!)) && mac.Picture() == before && Harmless(mac.Commands));
    }
    using (var mac = NewMac())
    using (var listener = new TcpListener(IPAddress.Loopback, senderPort))
    {
        listener.Start();
        var before = mac.Picture();
        Check("refused without a change: a used port", Refused(() => mac.Setup().Install(request!)) && mac.Picture() == before && Harmless(mac.Commands));
    }
    using (var mac = NewMac())
    {
        var other = new SenderSetup(mac.At, mac.Run, installer: Confluxor.Worker.Management.PosixPrivateStorage.User + 1);
        Check("refused without a change: not the administrator", Refused(() => other.Install(request!)) && mac.Commands.Count == 0);
    }
    using (var mac = NewMac())
    {
        var refused = false;
        try { InstalledFolder.Check(mac.At.Package, Confluxor.Worker.Management.PosixPrivateStorage.User + 1); }
        catch (IOException) { refused = true; }
        Check("refused: a package that belongs to another account", refused);
    }
    // An access list can let others in although the mode says no.
    if (OperatingSystem.IsMacOS())
        foreach (var part in new[] { "", "package", "package/sender/part", "package/sender/part/library.dll" })
        {
            using var mac = NewMac();
            var path = Path.Combine(mac.At.Library, "Confluxor", part);
            if (Exit("/bin/chmod", "+a", "everyone allow write", path) != 0) throw new InvalidOperationException();
            var before = mac.Picture();
            Check("refused without a change: an access list for others on " + (part.Length == 0 ? "the folder above" : part),
                Refused(() => mac.Setup().Install(request!), "package") && mac.Picture() == before && !File.Exists(mac.Lock));
        }
    using (var mac = NewMac())
    {
        Directory.Delete(mac.At.Package, recursive: true);
        Check("a missing package leaves not even a lock", Refused(() => mac.Setup().Install(request!), "package") && !File.Exists(mac.Lock));
    }
    using (var mac = NewMac())
    {
        File.SetUnixFileMode(Path.GetDirectoryName(mac.Lock)!, PretendMac.Mode("777"));
        Check("a folder that others can change gets no lock", Refused(() => mac.Setup().Install(request!), "package") && !File.Exists(mac.Lock));
    }
    using (var mac = NewMac())
    {
        mac.GuardStarts = false;
        var before = mac.Picture();
        Check("undone: a guard that does not start", Refused(() => mac.Setup().Install(request!), "guard did not start") && Same(mac, before));
    }
    using (var mac = NewMac())
    {
        mac.Exclusion = false;
        var setup = mac.Setup();
        Works("a refused Time Machine note does not stop the setup", () => setup.Install(request!));
        Check("the administrator is told about it", setup.Notes.Any(note => note.Contains("Never restore", StringComparison.Ordinal)));
    }
}

void Strangers()
{
    foreach (var kind in new[] { "/Users/", "/Groups/" })
    {
        using var mac = NewMac();
        Works("a setup for the strangers' check", () => mac.Setup().Install(request!));
        mac.Accounts[kind + SetupLayout.GuardAccount] = new() { ["RealName"] = "Someone Else", ["UniqueID"] = "497" };
        var before = mac.Picture();
        Check($"the removal does not touch a stranger's entry in {kind}", Refused(() => mac.Setup().Uninstall(), "not made by this setup") && mac.Picture() == before);
    }
    foreach (var kind in new[] { "/Users/", "/Groups/" })
    {
        using var mac = NewMac();
        Works("a setup for the nameless stranger's check", () => mac.Setup().Install(request!));
        mac.Accounts[kind + SetupLayout.GuardAccount] = new() { ["UniqueID"] = "497", ["PrimaryGroupID"] = "497" };
        var before = mac.Picture();
        Check($"the removal says whose entry it is when one in {kind} has a number but no mark", Refused(() => mac.Setup().Uninstall(), "not made by this setup") && mac.Picture() == before);
    }
    using (var mac = NewMac())
    {
        mac.Accounts["/Users/owner"].Remove("NFSHomeDirectory");
        var before = mac.Picture();
        Check("an owner without a home folder is refused with the reason", Refused(() => mac.Setup().Install(request!), "owner's account was not found") && mac.Picture() == before);
    }
    foreach (var (name, change) in new (string, Action<PretendMac>)[]
    {
        ("somebody else has our number too", mac => mac.Accounts["/Users/other"] = new() { ["UniqueID"] = "498" }),
        ("our account has another number", mac => mac.Accounts["/Users/" + SetupLayout.GuardAccount]["UniqueID"] = "497")
    })
    {
        using var mac = NewMac();
        Works("a setup for the numbers' check", () => mac.Setup().Install(request!));
        change(mac);
        var before = mac.Picture();
        Check("the removal changes nothing when " + name, Refused(() => mac.Setup().Uninstall(), "number") && mac.Picture() == before);
    }
    using (var mac = NewMac())
    {
        Works("a setup for the free number's check", () => mac.Setup().Install(request!));
        // Our guard's account is already gone, and somebody else got its number.
        mac.Accounts.Remove("/Users/" + SetupLayout.GuardAccount);
        mac.Accounts["/Users/other"] = new() { ["UniqueID"] = "498" };
        mac.UserSessions.Clear();
        mac.Processes.Clear();
        mac.Processes.Add((77, "498", "498", "S"));
        mac.UserFolders.Clear();
        mac.UserFolders["/private/var/folders/zz/theirs"] = "498";
        Works("a removal after the number was given away", () => mac.Setup().Uninstall());
        Check("the new owner of the number keeps programs and folders", mac.Processes.Count == 1 && mac.UserFolders.Count == 1);
    }
    foreach (var (name, change) in new (string, Func<string, string>)[]
    {
        ("a personal account's number", text => text.Replace("\"guardUserId\": 498", "\"guardUserId\": 501", StringComparison.Ordinal)),
        ("one number twice", text => text.Replace("\"guardUserId\": 498", "\"guardUserId\": 499", StringComparison.Ordinal)),
        ("an unknown state", text => text.Replace("guard-ready", "ready", StringComparison.Ordinal)),
        ("an unknown field", text => text.Replace("\"version\"", "\"more\": 1,\n  \"version\"", StringComparison.Ordinal))
    })
    {
        using var mac = NewMac();
        Works("a setup for the record's check", () => mac.Setup().Install(request!));
        if (File.Exists(mac.At.Record))
        {
            var text = File.ReadAllText(mac.At.Record);
            File.WriteAllText(mac.At.Record, change(text));
            var before = mac.Picture();
            Check("the removal refuses a record with " + name, change(text) != text && Refused(() => mac.Setup().Uninstall(), "cannot be used") && mac.Picture() == before);
        }
        else Check("the removal refuses a record with " + name, false);
    }
}

int Count(Action<PretendMac> work, out int commands, Action<PretendMac>? prepare = null)
{
    using var mac = NewMac();
    if (prepare is not null) Try2(() => prepare(mac));
    mac.Steps = 0;
    var before = mac.Commands.Count;
    Works("an uninterrupted run", () => work(mac));
    if (mac.Steps <= mac.Commands.Count - before) throw new InvalidOperationException("The file steps were not counted.");
    commands = mac.Commands.Count - before;
    return mac.Steps;
}
void Install(PretendMac mac) => mac.Setup().Install(request!);
void Uninstall(PretendMac mac) => mac.Setup().Uninstall();

void SetupInterruptions()
{
    var steps = Count(Install, out var commands);
    int clean = 0, finished = 0;
    for (var step = 1; step <= steps; step++)
    {
        using var mac = NewMac();
        var before = mac.Picture();
        mac.FailAt = step;
        // A failed command either stops the setup, which is then undone, or does not matter, and then the guard runs.
        if (Refused(() => Install(mac))) clean += Same(mac, before) ? 1 : 0;
        else finished += mac.Loaded.Contains("system/" + InstalledServices.Guard) ? 1 : 0;
    }
    Console.WriteLine($"  {steps} steps of the setup: {clean} failures undone, {finished} without effect");
    Check("a failure of any one step leaves no trace", steps > 30 && clean + finished == steps && clean > 25);

    foreach (var moment in new[] { "before", "in", "after" })
    {
        int ok = 0, tried = 0;
        for (var step = 1; step <= steps; step++)
        {
            using var mac = NewMac();
            var before = mac.Picture();
            if (moment == "after") mac.CrashAfter = step; else if (moment == "in") mac.CrashIn = step; else mac.CrashBefore = step;
            if (!Crashed(() => Install(mac))) continue;
            tried++;
            mac.CrashAfter = mac.CrashBefore = mac.CrashIn = 0;
            var recorded = File.Exists(mac.At.Record);
            var refusedAgain = !recorded || Refused(() => Install(mac));
            if (!Try2(() => Uninstall(mac)) && recorded) { Console.WriteLine($"  a power failure {moment} step {step} cannot be undone"); continue; }
            if (refusedAgain && Same(mac, before) && (recorded || mac.Picture() == before) && Try2(() => Install(mac))) ok++;
        }
        // For a file, "after" is the next step's "before". Only the commands that make an entry have something in the middle: two accounts and two groups.
        Check($"a power failure {moment} any step of the setup can be undone, and the setup then works", ok == tried && tried == moment switch { "in" => 4, "after" => commands, _ => steps } && steps > 90);
    }
}

void RemovalInterruptions()
{
    // With a used ledger, so that the steps that keep it are interrupted too.
    void Used(PretendMac mac)
    {
        Install(mac);
        File.WriteAllText(Path.Combine(mac.At.SenderLedger, "used"), "permit");
    }
    var removal = Count(Uninstall, out _, Used);
    foreach (var kind in new[] { "failure", "power failure before", "power failure after" })
    {
        var ok = 0;
        for (var step = 1; step <= removal; step++)
        {
            using var mac = NewMac();
            var before = mac.Picture();
            if (!Try2(() => Used(mac))) break;
            var kept = mac.At.KeptLedger(Json(mac.At.Record).GetProperty("id").GetGuid());
            mac.Steps = 0;
            if (kind == "failure") mac.FailAt = step; else if (kind.EndsWith("before", StringComparison.Ordinal)) mac.CrashBefore = step; else mac.CrashAfter = step;
            var setup = mac.Setup();
            try { setup.Uninstall(); } catch (Exception error) when (error is SetupException or PowerFailure or IOException) { }
            mac.FailAt = mac.CrashAfter = mac.CrashBefore = 0;
            // macOS's own folder of an account may stay only when the administrator is told so.
            foreach (var (path, id) in mac.UserFolders.Where(folder => folder.Key.EndsWith("open", StringComparison.Ordinal)).ToArray())
                if (!File.Exists(mac.At.Record) && setup.Notes.Any(note => note.Contains(id, StringComparison.Ordinal))) mac.UserFolders.Remove(path);
            var finished = !File.Exists(mac.At.Record) || Try2(() => Uninstall(mac));
            var ledger = File.Exists(Path.Combine(kept, "ledger/used")) && ModeOf(kept) == "700";
            if (ledger) Directory.Delete(kept, recursive: true); // The one thing that must stay.
            if (finished && ledger && Same(mac, before)) ok++;
            else Console.WriteLine($"  a {kind} at step {step} left something");
        }
        Check($"a removal can be finished after a {kind} at any step", removal > 25 && ok == removal);
    }
}

void Removal()
{
    foreach (var file in new[] { "chatgpt.json", "chatgpt-signing-out.json" })
    {
        using var mac = NewMac();
        var before = mac.Picture();
        Works("a setup for the sign-in's check", () => mac.Setup().Install(request!));
        if (Directory.Exists(mac.At.GuardSignIn)) File.WriteAllText(Path.Combine(mac.At.GuardSignIn, file), "");
        var signedIn = mac.Picture();
        Check($"the removal refuses while {file} is there", Refused(() => mac.Setup().Uninstall(), "Sign out first") && mac.Picture() == signedIn);
        Works("the owner may still remove it", () => mac.Setup().Uninstall(leaveSession: true));
        Check("nothing of the sign-in is left", Same(mac, before));
    }
    using (var mac = NewMac())
    {
        Works("a setup for the ledger's check", () => mac.Setup().Install(request!));
        if (Directory.Exists(mac.At.SenderLedger)) File.WriteAllText(Path.Combine(mac.At.SenderLedger, "used"), "permit");
        var outside = Path.Combine(mac.Home, "important");
        File.WriteAllText(outside, "keep");
        if (Directory.Exists(mac.At.SenderLedger) && Exit("/bin/ln", outside, Path.Combine(mac.At.SenderLedger, "hard")) != 0) throw new InvalidOperationException();
        mac.Off.Add(InstalledServices.Guard); // As after an emergency stop.
        mac.Loaded.Clear();
        var id = Text(Json(mac.At.Record), "id");
        mac.Commands.Clear();
        var setup = mac.Setup();
        Works("the removal works after an emergency stop", () => setup.Uninstall());
        var kept = Path.Combine(mac.At.Library, "Confluxor", "kept-ledger-" + id);
        Check("a used ledger is kept in a folder that only the administrator can enter", File.Exists(Path.Combine(kept, "ledger/used")) && ModeOf(kept) == "700" &&
            !mac.Owners.ContainsKey(kept) && setup.Notes.Any(note => note.Contains(kept, StringComparison.Ordinal)));
        Check("root gives no file of the ledger to itself", !mac.Commands.Any(command => command.Contains("chown", StringComparison.Ordinal)));
        Check("macOS forgets the switched-off service, and the administrator is told", mac.Off.Count == 0 && setup.Notes.Any(note => note.Contains(InstalledServices.Guard, StringComparison.Ordinal)));
        Check("nothing is switched on that was not switched off", mac.Commands.Count(command => command.StartsWith("/bin/launchctl enable", StringComparison.Ordinal)) == 1);
        Check("folders that macOS protects are reported", setup.Notes.Any(note => note.Contains("499", StringComparison.Ordinal) || note.Contains("498", StringComparison.Ordinal)));
    }
    using (var mac = NewMac())
    {
        // Somebody switches the guard off while the setup waits for it.
        mac.GuardStarts = false;
        var setup = mac.Setup();
        mac.GuardStops = () => mac.Off.Add(InstalledServices.Guard);
        Check("an undone setup does not lift somebody's stop", Refused(() => setup.Install(request!), "undone") && mac.Off.Count == 1);
        Check("the next setup says how to lift it", Refused(() => mac.Setup().Install(request!), "launchctl enable"));
    }
    using (var mac = NewMac())
    {
        Works("a setup for the late sign-in's check", () => mac.Setup().Install(request!));
        mac.GuardStops = () => File.WriteAllText(Path.Combine(mac.At.GuardSignIn, "chatgpt.json"), "");
        Check("a sign-in that finishes while the guard stops is not lost", Refused(() => mac.Setup().Uninstall(), "Sign out first") &&
            File.Exists(Path.Combine(mac.At.GuardSignIn, "chatgpt.json")) && mac.Loaded.Contains("system/" + InstalledServices.Guard) && Text(Json(mac.At.Record), "state") == "guard-ready");
    }
    using (var mac = NewMac())
    {
        Works("a setup for the guard that stays off", () => mac.Setup().Install(request!));
        mac.GuardStops = () =>
        {
            File.WriteAllText(Path.Combine(mac.At.GuardSignIn, "chatgpt.json"), "");
            mac.Off.Add(InstalledServices.Guard); // So it cannot start again.
        };
        Check("the owner hears that the guard did not start again after a late sign-in", Refused(() => mac.Setup().Uninstall(), "did not start again") &&
            mac.Loaded.Count == 0 && Text(Json(mac.At.Record), "state") == "guard-ready");
        Check("the next removal says what to do when the guard does not run", Refused(() => mac.Setup().Uninstall(), "Restart the Mac"));
        Works("the owner can still remove the setup", () => mac.Setup().Uninstall(leaveSession: true));
    }
    foreach (var signedInOnce in new[] { true, false })
    {
        using var mac = NewMac();
        Works("a setup for the session's check", () => mac.Setup().Install(request!));
        if (signedInOnce && Directory.Exists(mac.At.GuardSignIn)) File.WriteAllText(Path.Combine(mac.At.GuardSignIn, "chatgpt-account.json"), "{}");
        var setup = mac.Setup();
        Works("a removal for the session's check", () => setup.Uninstall());
        Check("the owner " + (signedInOnce ? "is reminded of" : "hears nothing about") + " ChatGPT's settings", setup.Notes.Any(note => note.Contains("ChatGPT's settings", StringComparison.Ordinal)) == signedInOnce);
    }
    using (var mac = NewMac())
    {
        var before = mac.Picture();
        Works("a setup for the programs' check", () => mac.Setup().Install(request!));
        mac.FindTrouble = true;
        mac.Processes.Add((78, "0", "498", "S")); // It runs as another account now, but belongs to the guard's.
        mac.Processes.Add((79, "498", "498", "Z")); // It has ended. Nobody can remove it.
        Works("a removal with an ended program", () => mac.Setup().Uninstall());
        Check("a program that only began as the guard is ended too", mac.Processes.All(process => process.State == "Z"));
        Check("folders are removed although macOS's search had trouble", mac.UserFolders.Keys.All(path => path.EndsWith("locked", StringComparison.Ordinal)));
    }
    using (var mac = NewMac())
    {
        File.WriteAllText(mac.At.Record + ".new", "");
        Check("a removal clears the rest of a setup that never began", Refused(() => mac.Setup().Uninstall(), "not set up") && !File.Exists(mac.At.Record + ".new"));
    }
    if (OperatingSystem.IsMacOS())
    {
        using var mac = NewMac();
        var before = mac.Picture();
        Works("a setup for the locked files' check", () => mac.Setup().Install(request!));
        foreach (var folder in new[] { mac.At.SenderTemporary, mac.At.GuardTemporary, mac.At.SenderLedger })
            if (Directory.Exists(folder))
            {
                File.WriteAllText(Path.Combine(folder, "locked"), "");
                if (Exit("/usr/bin/chflags", "uchg", Path.Combine(folder, "locked")) != 0) throw new InvalidOperationException();
            }
        if (File.Exists(mac.At.GuardLog) && Exit("/usr/bin/chflags", "uchg", mac.At.GuardLog) != 0) throw new InvalidOperationException(); // The guard owns this file.
        Works("a removal with locked files in the accounts' folders", () => mac.Setup().Uninstall());
        Check("the locked files are gone", !Directory.Exists(mac.At.Root));
        Exit("/usr/bin/chflags", "-R", "nouchg", mac.At.Library); // So that the checks' own folder can be removed.
    }
    using (var mac = NewMac())
    {
        Works("a setup for the links' check", () => mac.Setup().Install(request!));
        var outside = Path.Combine(mac.Home, "important");
        File.WriteAllText(outside, "keep");
        if (Directory.Exists(mac.At.SenderTemporary)) Directory.CreateSymbolicLink(Path.Combine(mac.At.SenderTemporary, "link"), mac.Home);
        Works("a removal with a link in an account's folder", () => mac.Setup().Uninstall());
        Check("the removal never follows a link", !Directory.Exists(mac.At.Root) && File.Exists(outside));
    }
}

void OneAtATime()
{
    using var mac = NewMac();
    Check("the lock is the one that the emergency stop uses", new SetupLayout().Lock == InstalledServices.LockPath && mac.At.Lock == mac.Lock);
    var before = mac.Picture();
    using (InstalledServices.TryLock(mac.Lock) ?? throw new InvalidOperationException())
        Check("a setup is refused while another command runs", Refused(() => mac.Setup().Install(request!), "Another command") && mac.Commands.Count == 0 && mac.Picture() == before);
    Works("the setup works when the other command has ended", () => mac.Setup().Install(request!));
    Check("the setup keeps the lock during every command", mac.Commands.Count > 30 && mac.Unlocked == 0);
    var picture = mac.Picture();
    mac.Commands.Clear();
    using (InstalledServices.TryLock(mac.Lock) ?? throw new InvalidOperationException())
    {
        Check("a removal is refused while another command runs", Refused(() => mac.Setup().Uninstall(), "Another command") && mac.Commands.Count == 0 && mac.Picture() == picture);
        Check("the status needs no lock", mac.Setup().Status().Count == 3);
    }
    mac.Unlocked = 0;
    mac.Commands.Clear();
    Works("the removal works when the other command has ended", () => mac.Setup().Uninstall());
    Check("the removal keeps the lock during every command", mac.Commands.Count > 15 && mac.Unlocked == 0);
    Check("the lock's file stays, for the administrator only", ModeOf(mac.Lock) == "600");
    using (var free = InstalledServices.TryLock(mac.Lock)) Check("the lock is free afterwards", free is not null);
    File.SetUnixFileMode(mac.Lock, PretendMac.Mode("644"));
    mac.Commands.Clear();
    Check("a lock that others can open is refused", Refused(() => mac.Setup().Install(request!), "cannot be used") && mac.Commands.Count == 0);
}

// The stand-ins must answer like macOS's own tools, or a check can pass that fails on a real Mac. These commands only read.
void RealTools()
{
    using var mac = NewMac();
    mac.Accounts["/Users/_www"] = new() { ["UniqueID"] = "70", ["RealName"] = "World Wide Web Server" };
    mac.Accounts["/Groups/_www"] = new() { ["PrimaryGroupID"] = "70" };
    mac.Aliases["/Users/www"] = "/Users/_www";
    foreach (var (name, command) in new (string, string[])[]
    {
        ("a value", [".", "-read", "/Users/_www", "UniqueID"]), ("a value with spaces", [".", "-read", "/Users/_www", "RealName"]),
        ("a missing value", [".", "-read", "/Users/_www", "NoSuchKey"]), ("an entry's names", [".", "-read", "/Users/_www", "RecordName"]),
        ("two values", [".", "-read", "/Users/_www", "RecordName", "RealName"]), ("a value and a missing one", [".", "-read", "/Users/_www", "RecordName", "NoSuchKey"]),
        ("another name of an entry", [".", "-read", "/Users/www", "RecordName"]), ("a missing account", [".", "-read", "/Users/_no_such", "RecordName"]),
        ("a missing group", [".", "-read", "/Groups/_no_such", "RecordName"])
    })
        Check("the pretended dscl answers like the real one: " + name, MacTools.Run("/usr/bin/dscl", command) == mac.Run("/usr/bin/dscl", command));

    // These answers differ from Mac to Mac, so only the form of the lines is compared.
    mac.Off.Add(InstalledServices.Guard);
    mac.Processes.Add((77, "498", "0", "S"));
    foreach (var (program, command, form) in new (string, string[], string)[]
    {
        ("/usr/bin/dscl", [".", "-list", "/Users", "UniqueID"], @"^\S+ +-?\d+$"), ("/usr/bin/dscl", [".", "-list", "/Groups", "PrimaryGroupID"], @"^\S+ +-?\d+$"),
        ("/bin/launchctl", ["print-disabled", "system"], "^(|\tdisabled services = \\{|\t\t\"[^\"]+\" => (enabled|disabled)|\t\\}|\tlogin item associations = \\{.*)$"),
        ("/bin/ps", ["-axo", "pid=,uid=,ruid=,stat="], @"^ *\d+ +\d+ +\d+ [A-Za-z+<>]+ *$"),
        ("/usr/bin/uname", ["-m"], "^(arm64|x86_64)$"), ("/usr/bin/sw_vers", ["-productVersion"], @"^\d+(\.\d+)+$")
    })
        foreach (var (who, answer) in new[] { ("real", MacTools.Run(program, command)), ("pretended", mac.Run(program, command)) })
        {
            var wrong = answer.Output.TrimEnd('\n').Split('\n').Where(line => !System.Text.RegularExpressions.Regex.IsMatch(line, form)).ToArray();
            Check($"the {who} {Path.GetFileName(program)} {command[0]} answers in the expected form", answer.Code == 0 && answer.Output.Length > 0 && wrong.Length == 0);
            if (wrong.Length != 0) Console.WriteLine("  another form: " + wrong[0]);
        }
    string[] missing = ["print", "system/org.confluxor.none"];
    Check("the pretended launchctl answers like the real one for a missing service", MacTools.Run("/bin/launchctl", missing) == mac.Run("/bin/launchctl", missing));

    var accounts = new MacAccounts(MacTools.Run);
    Check("the setup reads this Mac's accounts", accounts.Has("/Users", "root") && !accounts.Has("/Users", "_no_such") && accounts.Users()["root"] == 0 && accounts.Groups()["wheel"] == 0);
    Check("the setup finds the home folder of a real account", accounts.Home(PosixPrivateStorage.User) == Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    Check("two home folders in one answer are not taken for one", accounts.Home(0) is null);
    Check("the setup sees that a real account is not its own", Refused(() => accounts.Owns("_www", 70, Guid.NewGuid()), "not made by this setup"));
}

void RealGuard(string build)
{
    using var mac = NewMac();
    var package = Path.Combine(mac.At.Package, "guard");
    Directory.Delete(package, recursive: true);
    if (Exit("/bin/cp", "-R", build, package) != 0) throw new InvalidOperationException();
    mac.RealGuard = build;
    Works("the real guard starts with the settings of the setup", () => mac.Setup(30).Install(request!));
    Check("the real guard made its key and opened its socket", File.Exists(Path.Combine(mac.At.GuardKey, "proof-key.pub")) && Path.Exists(mac.At.GuardSocket));
    Works("the removal stops the real guard", () => mac.Setup().Uninstall());
}

void RealNetworkLimit(string probe)
{
    using var mac = NewMac();
    foreach (var name in new[] { SetupLayout.SenderProgramName, SetupLayout.TlsHelperName })
        File.Copy(probe, Path.Combine(mac.At.Package, "sender", name), overwrite: true);
    Works("a setup for the network's check", () => mac.Setup().Install(request!));
    if (!File.Exists(mac.At.NetworkLimit)) { Check("the network limit exists", false); return; }
    File.Delete(mac.At.GuardSocket);
    using var guard = Listener(mac.At.GuardSocket);
    var otherPath = Path.Combine(mac.At.GuardSocketFolder, "other.sock");
    using var other = Listener(otherPath);
    using var database = new TcpListener(IPAddress.Loopback, databasePort);
    using var stranger = new TcpListener(IPAddress.Loopback, 0);
    database.Start();
    stranger.Start();
    var strangerPort = $"{((IPEndPoint)stranger.LocalEndpoint).Port}";
    string own = Path.Combine(mac.At.SenderSocketFolder, "receiver.sock"), foreign = Path.Combine(mac.At.SenderSocketFolder, "else.sock");
    int Limited(params string[] command) => Exit("/usr/bin/sandbox-exec", ["-f", mac.At.NetworkLimit, mac.At.SenderProgram, .. command]);
    // 192.0.2.1 is reserved for documentation, so nothing answers there even without a limit.
    foreach (var (name, open, command) in new (string, bool, string[])[]
    {
        ("the guard's socket", true, ["unix", mac.At.GuardSocket]), ("another socket", false, ["unix", otherPath]),
        ("the database", true, ["tcp", "127.0.0.1", $"{databasePort}"]), ("another local port", false, ["tcp", "127.0.0.1", strangerPort]),
        ("the internet", false, ["tcp", "192.0.2.1", "443"]), ("a UDP packet", false, ["udp", "192.0.2.1", "53"]),
        ("a UDP packet on this Mac", false, ["udp", "127.0.0.1", "53"]), ("a UDP packet to the database's port", false, ["udp", "127.0.0.1", $"{databasePort}"]),
        ("a UDP packet to its own port", false, ["udp", "127.0.0.1", $"{senderPort}"]), ("the name localhost", true, ["name", "localhost", ""]), ("its own listening port", true, ["listen", "127.0.0.1", $"{senderPort}"]),
        ("another listening port", false, ["listen", "127.0.0.1", $"{FreePort()}"]), ("its own socket", true, ["bind", own]),
        ("another own socket", false, ["bind", foreign]), ("the TLS helper", true, ["exec", mac.At.TlsHelper]), ("another program", false, ["exec", "/usr/bin/true"])
    })
    {
        var code = Limited(command);
        Check($"the network limit {(open ? "allows" : "blocks")} {name}", code == (open ? 0 : 1)); // 1 is EPERM, macOS's "not permitted".
        if (!open && command[0] != "bind") Check($"without the limit nothing blocks {name}", Exit(probe, command) != 1);
    }
}

PretendMac NewMac() => new(Directory.CreateDirectory(Path.Combine(fixture, $"{++folders}")).FullName);
bool Harmless(List<string> commands) => commands.All(command => command.StartsWith("/usr/bin/uname", StringComparison.Ordinal) ||
    command.StartsWith("/usr/bin/sw_vers", StringComparison.Ordinal) || command.Contains(" -list ", StringComparison.Ordinal) ||
    command.Contains(" -read ", StringComparison.Ordinal) || command.StartsWith("/bin/launchctl print", StringComparison.Ordinal));
// macOS keeps the folders that it locks. Everything else must be as before.
bool Same(PretendMac mac, string before) => string.Join('\n', mac.Picture().Split('\n').Where(line => !line.EndsWith("locked", StringComparison.Ordinal))) == before;
void Folder(PretendMac mac, string path, string mode, string? owner) => Check($"{Path.GetRelativePath(mac.At.Library, path)} is {mode} for {owner ?? "root"}",
    Directory.Exists(path) && ModeOf(path) == mode && mac.Owners.GetValueOrDefault(path) == owner);
static string ModeOf(string path) => Path.Exists(path) ? Convert.ToString((int)File.GetUnixFileMode(path), 8) : "";
static string[] With(string[] all, int index, string value) { var copy = all.ToArray(); copy[index] = value; return copy; }
static JsonElement Json(string path) => File.Exists(path) ? JsonDocument.Parse(File.ReadAllBytes(path)).RootElement : default;
static string? Text(JsonElement json, string name) => json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) ? value.ToString() : null;
static Socket Listener(string path)
{
    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    socket.Bind(new UnixDomainSocketEndPoint(path));
    socket.Listen();
    return socket;
}
static int FreePort()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    return ((IPEndPoint)listener.LocalEndpoint).Port;
}
static int Exit(string program, params string[] arguments)
{
    using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardError = true, RedirectStandardOutput = true })!;
    if (!process.WaitForExit(20000)) { process.Kill(); return -1; }
    return process.ExitCode;
}
static T? Try<T>(Func<T> work) where T : class { try { return work(); } catch (NotImplementedException) { return null; } }
static bool Try2(Action work) { try { work(); return true; } catch (Exception error) when (error is SetupException or NotImplementedException or IOException) { return false; } }
static bool Refused(Action work, string reason = "")
{
    try { work(); return false; }
    catch (SetupException error) { return error.Message.Contains(reason, StringComparison.Ordinal); }
    catch (Exception error) when (error is NotImplementedException or IOException) { return false; } // An error without an explanation is no refusal.
}
static bool Crashed(Action work) { try { work(); return false; } catch (PowerFailure) { return true; } catch (NotImplementedException) { return false; } }
void Works(string name, Action work)
{
    try { work(); Check(name, true); }
    catch (Exception error) when (error is SetupException or NotImplementedException or IOException) { Check($"{name} ({error.Message})", false); }
}
void Check(string name, bool ok)
{
    if (ok) passed++; else failed++;
    Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
}
