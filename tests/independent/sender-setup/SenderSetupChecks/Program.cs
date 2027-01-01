using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.CredentialGuard;
using Confluxor.SenderSetup;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using System.Xml.Linq;

// Usage: FIXTURE simulated|setup-interrupted|removal-interrupted|finish, or FIXTURE finish|removal-failure|power-failure-before|power-failure-after (a stop in the middle of the finish, and then a new finish or a removal), or FIXTURE lists, or FIXTURE real-lists REFRESH-FOLDER PROBE FILE-PROBE, or FIXTURE real-macos GUARD-FOLDER PROBE. The parts do not depend on each other.
var fixture = args[0];
int passed = 0, failed = 0, folders = 0;
using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var point = key.ExportParameters(false).Q;
var approvalKey = Convert.ToBase64String([4, .. point.X!, .. point.Y!]).Replace('+', '-').Replace('/', '_').TrimEnd('=');
var deployment = Guid.NewGuid();
int senderPort = FreePort(), databasePort = FreePort();
string[] arguments = ["--deployment", deployment.ToString("D"), "--profile", "chatgpt", "--provider", "chatgpt-direct", "--model", "model-1",
    "--approval-key", approvalKey, "--sender-port", $"{senderPort}", "--database-port", $"{databasePort}"];
var databaseCa = Path.Combine(fixture, "database-ca.pem");
File.WriteAllText(databaseCa, Certificate(authority: true));
var request = Try(() => SetupRequest.Parse(arguments, PretendMac.Owner));

switch (args[1])
{
    case "lists": Lists(); ListsRefusals(); FirstRefresh(); ListsRemoval(); EarlierSetup(); ListsStatus(); Downloads(); break;
    case "real-lists": RealListsLimit(args[2], args[3], args[4]); break;
    case "simulated": Values(); Installed(); Refusals(); Strangers(); Removal(); OneAtATime(); break;
    case "setup-interrupted": SetupInterruptions(); break;
    case "removal-interrupted": RemovalInterruptions(); break;
    case "finish": Finished(); FinishRefusals(); HostileSender(); HostileFiles(); FinishedRemoval(); break;
    case "finish-failure" or "finish-power-failure-before" or "finish-power-failure-after" or "removal-failure" or "removal-power-failure-before" or "removal-power-failure-after":
        FinishInterruptions(args[1][(args[1].IndexOf('-') + 1)..].Replace('-', ' '), remove: args[1].StartsWith("removal", StringComparison.Ordinal));
        break;
    case "real-macos": RealTools(); RealGuard(args[2]); RealNetworkLimit(args[3]); RealNetworkTrial(); break;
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
    foreach (var index in new[] { 5, 7 })
        foreach (var name in new[] { "-name", "a/name" })
            Check($"refused: {arguments[index - 1]} {name}", Refused(() => SetupRequest.Parse(With(arguments, index, name), PretendMac.Owner),
                "The provider or the model is not valid."));
    const string valid = "a.b_c:d-1";
    Check("punctuation inside both names is allowed", Try(() => SetupRequest.Parse(With(With(arguments, 5, valid), 7, valid), PretendMac.Owner))
        is { Provider: valid, Model: valid });
    Check("the database verifier matches the known SCRAM values", SenderFiles.CreateVerifier("pencil"u8.ToArray(), Convert.FromBase64String("W22ZaJ0SNY7soEsUEjb6gQ==")) ==
        "SCRAM-SHA-256$4096:W22ZaJ0SNY7soEsUEjb6gQ==$WG5d8oPm3OtcPnkdi4Uo7BkeZkBFzpcXkuLmtbsT4qY=:wfPLwcE6nTWhTAmQ7tl2KeoiWGPlZqQxSrmfPwDl2dU=");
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
    Check("only the guard and the refresh of the lists run", mac.Loaded.SetEquals(["system/" + InstalledServices.Guard, "system/" + InstalledServices.Lists]) && !File.Exists(at.ServiceFile(InstalledServices.Sender)));
    if (OperatingSystem.IsMacOS()) Check("macOS accepts the service file", Exit("/usr/bin/plutil", "-lint", "-s", at.ServiceFile(InstalledServices.Guard)) == 0);
    Check("Time Machine leaves the folder out", mac.Commands.Contains("/usr/bin/tmutil addexclusion " + at.Root));
    var picture = mac.Picture();
    Check("a second setup is refused", Refused(() => mac.Setup().Install(request!)) && mac.Picture() == picture);
    Check("the status names all services", mac.Setup().Status() is [var line, var one, var two, var three, _] && three.EndsWith(": loaded", StringComparison.Ordinal) && line.Contains("guard is set up", StringComparison.Ordinal) &&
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
        ("a package without the owner's approval helper", mac => File.Delete(Path.Combine(mac.At.Package, "sender", SetupLayout.OwnerHelperName))),
        ("an approval helper that cannot start", mac => File.SetUnixFileMode(Path.Combine(mac.At.Package, "sender", SetupLayout.OwnerHelperName), PretendMac.Mode("644"))),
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
        ("an unknown state", text => text.Replace("guard-ready", "other", StringComparison.Ordinal)),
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
        if (Directory.Exists(mac.At.GuardSignIn))
        {
            File.WriteAllText(Path.Combine(mac.At.GuardSignIn, file), "");
            File.WriteAllText(Path.Combine(mac.At.GuardSignIn, "chatgpt-account.json"), "{}"); // The guard writes it before the first sign-in begins.
        }
        var signedIn = mac.Picture();
        Check($"the removal refuses while {file} is there", Refused(() => mac.Setup().Uninstall(), "Sign out first") && mac.Picture() == signedIn);
        Works("the owner may still remove it", () => mac.Setup().Uninstall(leaveSession: true));
        Check("nothing of the sign-in is left", Same(mac, before));
    }
    using (var mac = NewMac())
    {
        Works("a setup for the emergency stop's wording", () => mac.Setup().Install(request!));
        File.WriteAllText(Path.Combine(mac.At.GuardSignIn, "chatgpt-signing-out.json"), "{}"); // The emergency stop always writes it.
        var before = mac.Picture();
        Check("after a stop without any sign-in, the removal does not say that somebody is signed in",
            Refused(() => mac.Setup().Uninstall(), "Nobody has signed in") && !Refused(() => mac.Setup().Uninstall(), "still signed in") &&
            Refused(() => mac.Setup().Uninstall(), "--session-stays-open") && mac.Picture() == before);
        File.WriteAllText(Path.Combine(mac.At.GuardSignIn, "chatgpt-account.json"), "{}");
        Check("after a stop with an earlier sign-in, it says that the session may still be open",
            Refused(() => mac.Setup().Uninstall(), "may still be open") && !Refused(() => mac.Setup().Uninstall(), "still signed in"));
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
            !mac.Loaded.Contains("system/" + InstalledServices.Guard) && Text(Json(mac.At.Record), "state") == "guard-ready");
        Check("the next removal says what to do when the guard does not run", Refused(() => mac.Setup().Uninstall(), "switched off, so it cannot sign out"));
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

// A setup up to the running guard. The owner's sign-in and confirmation are the guard's, so a proof stands for both.
PretendMac Guarded()
{
    var mac = NewMac();
    Works("a setup for the first sign-in", () => mac.Setup().Install(request!));
    mac.Commands.Clear();
    return mac;
}
void Finish(PretendMac mac) => mac.Setup().Finish(databaseCa);
string RouteOf(PretendMac mac) => File.Exists(mac.At.GuardSettings) ? Text(Json(mac.At.GuardSettings).GetProperty("proof"), "routeSha256") ?? "" : "";
string[] SenderFilesOf(PretendMac mac) => Directory.Exists(mac.At.SenderHome) ? [.. Directory.EnumerateFiles(mac.At.SenderHome, "*", SearchOption.AllDirectories)
    .Select(file => Path.GetRelativePath(mac.At.SenderHome, file)).Order(StringComparer.Ordinal)] : [];

void Finished()
{
    using var mac = Guarded();
    var at = mac.At;
    var seen = "";
    mac.SenderChecks = () => seen = $"{RouteOf(mac) != SetupFiles.NoRoute} {mac.Loaded.Contains("system/" + InstalledServices.Guard)} {File.Exists(at.ServiceFile(InstalledServices.Sender))}";
    var setup = mac.Setup();
    Works("the first sign-in is finished", () => setup.Finish(databaseCa));
    Check("the setup keeps the lock during every command of the finish", mac.Commands.Count > 10 && mac.Unlocked == 0);
    Check("the record says that everything is ready", Text(Json(at.Record), "state") == "ready");
    Check("the status says that the Worker is still missing", mac.Setup().Status() is [var line, var one, var two, _, _] && line.Contains("Worker is not connected", StringComparison.Ordinal) &&
        one.EndsWith(": loaded", StringComparison.Ordinal) && two.EndsWith(": loaded", StringComparison.Ordinal));
    var route = Json(at.Route);
    Check("the route is public and only the administrator changes it", ModeOf(at.Route) == "644" && !mac.Owners.ContainsKey(at.Route));
    Check("the route names the account of the proof", route.ValueKind == JsonValueKind.Object && Text(route.GetProperty("sender"), "subscriptionGrantBindingSha256") == PretendMac.Account &&
        Text(route.GetProperty("sender"), "senderUid") == "499" && Text(route.GetProperty("sender"), "workerUid") == "501" && Text(route, "port") == $"{senderPort}");
    Check("the guard now signs for the real route", RouteOf(mac) is { Length: 64 } real && real != SetupFiles.NoRoute && real.All(char.IsAsciiHexDigitUpper) && ModeOf(at.GuardSettings) == "644");
    string[] expected = ["authorization.der", "configuration.json", "database-ca.pem", "database-password", "handoff-token.sha256", "listener-password", "listener.p12",
        "listener.pem", "native-receiver.json", "permit-authority.pkcs8", "socket/receiver.sock", "transport/bridge.dylib", "transport/root.der", "transport/selection.json"];
    Check("the sender has exactly its files", SenderFilesOf(mac).SequenceEqual(expected));
    Check("every file of the sender is private to it", expected.Where(name => name != "socket/receiver.sock").All(name => ModeOf(Path.Combine(at.SenderHome, name)) == "600" &&
        mac.Owners.GetValueOrDefault(Path.Combine(at.StagedSender, name)) == "499:499"));
    Check("the sender's HTTPS files are in a folder of its own", ModeOf(Path.Combine(at.SenderHome, "transport")) == "700" && mac.Owners.GetValueOrDefault(Path.Combine(at.StagedSender, "transport")) == "499:499");
    Check("root gave the files away in a folder that only root can enter, which is gone again", !Path.Exists(at.StagedSender) && !mac.Owners.ContainsKey(at.StagedSender) &&
        mac.Commands.Where(ran => ran.StartsWith("/usr/sbin/chown", StringComparison.Ordinal)).All(ran => ran.StartsWith("/usr/sbin/chown -h ", StringComparison.Ordinal) &&
            !ran.Contains(at.SenderHome + "/", StringComparison.Ordinal) || ran.EndsWith(at.SenderSocketFolder, StringComparison.Ordinal) || ran.EndsWith(at.SenderTemporary, StringComparison.Ordinal)));
    Folder(mac, at.Handover, "755", null);
    var verifierPath = Path.Combine(at.Handover, "database-verifier");
    Check("only the token and verifier wait for the owner", Directory.Exists(at.Handover) &&
        Directory.GetFileSystemEntries(at.Handover).Order(StringComparer.Ordinal).SequenceEqual([verifierPath, at.HandoffToken]));
    bool GivenToOwner(string path) => mac.Owners.GetValueOrDefault(path) == "501:501" && mac.Commands.Contains("/usr/sbin/chown -h 501:501 " + path);
    var token = File.Exists(Path.Combine(at.Handover, "handoff-token")) ? File.ReadAllBytes(Path.Combine(at.Handover, "handoff-token")) : [];
    Check("the Worker's token is private to the owner", GivenToOwner(at.HandoffToken) && token.Length == 64 && ModeOf(Path.Combine(at.Handover, "handoff-token")) == "600" &&
        Text(route, "handoffTokenSha256") == Convert.ToHexString(SHA256.HashData(token)));
    Check("the database verifier is private to the owner", ModeOf(verifierPath) == "600" && GivenToOwner(verifierPath));
    var verifier = File.Exists(verifierPath) ? File.ReadAllText(verifierPath) : "";
    var password = File.ReadAllBytes(Path.Combine(at.SenderHome, "database-password"));
    var salt = new byte[16];
    Check("the verifier matches the sender's password exactly, without a line break", verifier.Split('$', ':') is ["SCRAM-SHA-256", "4096", var encoded, _, _] &&
        Convert.TryFromBase64String(encoded, salt, out var size) && size == salt.Length && verifier == SenderFiles.CreateVerifier(password, salt));
    var passwordText = System.Text.Encoding.ASCII.GetString(password);
    var tokenText = System.Text.Encoding.ASCII.GetString(token);
    Check("the handover contains no database password", !tokenText.Contains(passwordText, StringComparison.Ordinal) && !verifier.Contains(passwordText, StringComparison.Ordinal));
    Check("the verifier stays out of the public route", verifier.Length > 0 && !File.ReadAllText(at.Route).Contains(verifier, StringComparison.Ordinal));
    Check("no command contains the password, token or verifier", verifier.Length > 0 && mac.Commands.All(ran => !ran.Contains(passwordText, StringComparison.Ordinal) &&
        !ran.Contains(tokenText, StringComparison.Ordinal) && !ran.Contains(verifier, StringComparison.Ordinal)));
    Check("no secret is in a public file", token.Length == 64 && !File.ReadAllText(at.Route).Contains(System.Text.Encoding.ASCII.GetString(token), StringComparison.Ordinal) &&
        !File.ReadAllText(at.Route).Contains(File.ReadAllText(Path.Combine(at.SenderHome, "database-password")), StringComparison.Ordinal));
    Check("the sender's log is its own", ModeOf(at.SenderLog) == "600" && mac.Owners.GetValueOrDefault(at.SenderLog) == "499:499");

    var plist = File.Exists(at.ServiceFile(InstalledServices.Sender)) ? XDocument.Load(at.ServiceFile(InstalledServices.Sender)) : null;
    string[] command = [.. plist?.Descendants("array").First().Elements().Select(part => part.Value) ?? []];
    Check("macOS starts the sender inside its network limit, with the pinned files", command is ["/usr/bin/sandbox-exec", "-f", var limit, var program, "provider-serve-guarded-subscription",
        var service, var routeFile, var settingsPin, "--transport-sha256", var transportPin] && limit == at.NetworkLimit && program == at.SenderProgram && service == at.SenderSettings &&
        routeFile == at.Route && settingsPin == HashOf(Path.Combine(at.SenderHome, "native-receiver.json")) && transportPin == HashOf(Path.Combine(at.SenderHome, "transport/selection.json")));
    if (OperatingSystem.IsMacOS()) Check("macOS accepts the sender's service file", plist is not null && Exit("/usr/bin/plutil", "-lint", "-s", at.ServiceFile(InstalledServices.Sender)) == 0);

    int Order(string part) => mac.Commands.FindIndex(ran => ran.Contains(part, StringComparison.Ordinal));
    int limitTried = Order("try-limit"), firstProof = Order(" proof"), guardAgain = Order("bootstrap system " + at.ServiceFile(InstalledServices.Guard)),
        secondProof = mac.Commands.FindLastIndex(ran => ran.EndsWith(" proof", StringComparison.Ordinal)), senderChecks = Order("provider-check-guarded-subscription"),
        senderStarts = Order("bootstrap system " + at.ServiceFile(InstalledServices.Sender));
    Check("the sender starts last, after the limit, the proof, the guard's restart and its own check", limitTried >= 0 && firstProof >= 0 && limitTried < guardAgain && firstProof < guardAgain &&
        guardAgain < secondProof && secondProof < senderChecks && senderChecks < senderStarts && mac.Proofs == 2);
    Check("the sender's own check sees the real route, the running guard and no service of its own", seen == "True True False");
    var picture = mac.Picture();
    Check("a second finish is refused", Refused(() => Finish(mac), "already") && mac.Picture() == picture);
    Check("a second setup is refused after the finish", Refused(() => mac.Setup().Install(request!)) && mac.Picture() == picture);
}

void FinishRefusals()
{
    foreach (var name in new[] { "handoff-token", "database-verifier" })
    {
        using var mac = Guarded();
        var before = mac.Picture();
        var command = "/usr/sbin/chown -h 501:501 " + Path.Combine(mac.At.Handover, name);
        mac.Meanwhile = () =>
        {
            if (mac.Commands.LastOrDefault() != command) return;
            mac.FailAt = mac.Steps;
            mac.Meanwhile = null;
        };
        Check($"a failed chown of {name} restores the empty route", Refused(() => Finish(mac), "given to its account") &&
            !Path.Exists(mac.At.Handover) && !Path.Exists(mac.At.Route) && RouteOf(mac) == SetupFiles.NoRoute && Restored(mac, before));
    }
    SenderProof.Payload Bound(SenderProof.Payload proof, Func<SenderProof.Binding, SenderProof.Binding> change) => proof with { Binding = change(proof.Binding) };
    var wrong = new string('B', 64);
    using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var leaf = Path.Combine(fixture, "leaf.pem");
    File.WriteAllText(leaf, Certificate(authority: false));
    foreach (var (name, reason, change) in new (string, string, Action<PretendMac>)[]
    {
        ("nobody signed in or confirmed", "sender-setup sign-in", mac => mac.Proof = _ => null),
        ("a proof with another key", "proof", mac => mac.OtherKey = other),
        ("an old proof", "proof", mac => mac.Proof = proof => proof with { ObservedUnixMs = proof.ObservedUnixMs - 120_000, ExpiresUnixMs = proof.ExpiresUnixMs - 120_000, OwnerConfirmedUnixMs = proof.OwnerConfirmedUnixMs - 120_000 }),
        ("a proof from the future", "proof", mac => mac.Proof = proof => proof with { ObservedUnixMs = proof.ObservedUnixMs + 120_000, ExpiresUnixMs = proof.ExpiresUnixMs + 120_000 }),
        ("a proof for one call only", "proof", mac => mac.Proof = proof => proof with { Call = new(Guid.NewGuid(), wrong, proof.ExpiresUnixMs) }),
        ("a proof for another installation", "proof", mac => mac.Proof = proof => Bound(proof, to => to with { Deployment = Guid.NewGuid() })),
        ("a proof for another profile", "proof", mac => mac.Proof = proof => Bound(proof, to => to with { Profile = "other" })),
        ("a proof for another model", "proof", mac => mac.Proof = proof => Bound(proof, to => to with { Model = "model-2" })),
        ("a proof for another address", "proof", mac => mac.Proof = proof => Bound(proof, to => to with { Destination = "https://example.com/v1/responses" })),
        ("a proof for a real route before there is one", "proof", mac => mac.Proof = proof => Bound(proof, to => to with { RouteSha256 = wrong })),
        ("another guard", "proof", mac => mac.Proof = proof => Bound(proof, to => to with { GuardSha256 = wrong })),
        ("another sender", "proof", mac => mac.Proof = proof => Bound(proof, to => to with { SenderSha256 = wrong })),
        ("another TLS helper", "proof", mac => mac.Proof = proof => Bound(proof, to => to with { TlsHelperSha256 = wrong })),
        ("another network limit in the proof", "proof", mac => mac.Proof = proof => Bound(proof, to => to with { NetworkLimitSha256 = wrong })),
        ("another account after the guard's restart", "proof", mac => mac.Proof = proof => mac.Proofs == 1 ? proof : Bound(proof, to => to with { AccountSha256 = wrong })),
        ("the old route after the guard's restart", "proof", mac => mac.Proof = proof => Bound(proof, to => to with { RouteSha256 = SetupFiles.NoRoute })),
        ("no proof after the guard's restart", "proof", mac => mac.Proof = proof => mac.Proofs == 1 ? proof : null),
        ("a network limit that does not hold", "network limit", mac => mac.LimitHolds = false),
        ("no network limit", "network limit", mac => File.Delete(mac.At.NetworkLimit)),
        ("a changed network limit", "network limit", mac => File.AppendAllText(mac.At.NetworkLimit, "(allow network*)\n")),
        ("a sender that refuses its files", "refused its own files", mac => mac.SenderAccepts = false),
        ("a sender that does not start", "sender did not start", mac => mac.SenderStarts = false),
        ("a package without the HTTPS library", "HTTPS library", mac => File.Delete(Path.Combine(mac.At.PackagedTransport, "bridge.dylib"))),
        ("a package without the root certificate", "root certificate", mac => File.Delete(Path.Combine(mac.At.PackagedTransport, "root.der"))),
        ("an HTTPS library that others can change", "others can change it", mac => File.SetUnixFileMode(Path.Combine(mac.At.PackagedTransport, "bridge.dylib"), PretendMac.Mode("666"))),
        ("an emergency stop", "emergency stop", mac => File.WriteAllText(mac.At.Withdrawn, "")),
        ("a sender that was switched off", "switched off", mac => mac.Off.Add(InstalledServices.Sender)),
        ("a guard that was switched off", "switched off", mac => mac.Off.Add(InstalledServices.Guard))
    })
    {
        using var mac = Guarded();
        change(mac);
        var before = mac.Picture();
        Check("not finished: " + name, Refused(() => Finish(mac), reason) && Restored(mac, before) && RouteOf(mac) == SetupFiles.NoRoute && Text(Json(mac.At.Record), "state") == "guard-ready");
        Check("the sender never started: " + name, name == "a sender that does not start" || !mac.Commands.Any(ran => ran.Contains("bootstrap system " + mac.At.ServiceFile(InstalledServices.Sender), StringComparison.Ordinal)));
        Check("nothing was switched on again: " + name, !mac.Commands.Any(ran => ran.StartsWith("/bin/launchctl enable", StringComparison.Ordinal)));
    }
    foreach (var (name, file) in new[] { ("a database certificate that cannot sign", leaf), ("a missing database certificate", Path.Combine(fixture, "none.pem")), ("a file that is no certificate", "/etc/hosts") })
    {
        using var mac = Guarded();
        var before = mac.Picture();
        Check("not finished: " + name, Refused(() => mac.Setup().Finish(file), "database's certificate") && mac.Picture() == before && Harmless(mac.Commands));
    }
    using (var mac = Guarded())
    using (var listener = new TcpListener(IPAddress.Loopback, senderPort))
    {
        listener.Start();
        Check("not finished: a used port", Refused(() => Finish(mac), "in use"));
    }
    using (var mac = NewMac()) Check("not finished: no setup", Refused(() => Finish(mac), "not set up"));
    using (var mac = Guarded())
    {
        mac.Proof = _ => null;
        Check("a finish without a sign-in is refused", Refused(() => Finish(mac)));
        mac.Proof = proof => proof;
        Works("the finish works after the owner has signed in", () => Finish(mac));
        Check("and the sender runs", mac.Loaded.Contains("system/" + InstalledServices.Sender));
    }
    using (var mac = Guarded())
        Check("not finished: not the administrator", Refused(() => new SenderSetup(mac.At, mac.Run, PosixPrivateStorage.User + 1, self: PretendMac.Self).Finish(databaseCa), "administrator") && mac.Commands.Count == 0);
}

// The sender's account owns its folder, so it can put a link in the place of any entry, at any moment. Root may never follow one.
void HostileSender()
{
    using var mac = NewMac();
    var empty = mac.Picture();
    Works("a setup for the hostile sender", () => mac.Setup().Install(request!));
    var others = Directory.CreateDirectory(Path.Combine(fixture, "others")).FullName; // Stands for folders and files of root.
    var secret = Path.Combine(others, "secret");
    foreach (var file in new[] { secret, Path.Combine(others, "receiver.sock") }) File.WriteAllText(file, "root's");
    File.SetUnixFileMode(others, PretendMac.Mode("755"));
    File.SetUnixFileMode(secret, PretendMac.Mode("644"));
    int kept = 0, swapped = 0;
    var own = Directory.CreateDirectory(Path.Combine(fixture, "stolen")).FullName;
    void Swap()
    {
        foreach (var entry in new DirectoryInfo(mac.At.SenderHome).GetFileSystemInfos().Where(entry => entry.LinkTarget is null))
        {
            var folder = entry is DirectoryInfo;
            Directory.Move(entry.FullName, Path.Combine(own, $"{++kept}"));
            File.CreateSymbolicLink(entry.FullName, folder ? others : secret);
            swapped++;
        }
    }
    mac.SenderStarts = false; // So that everything is also taken back.
    mac.Meanwhile = Swap;
    Check("a finish next to a hostile sender ends with a reason", Refused(() => Finish(mac)));
    mac.Meanwhile = null;
    Check("the hostile sender was busy", swapped > 3);
    Check("root gave the sender nothing through a link", !mac.Owners.Keys.Any(path => path.StartsWith(others, StringComparison.Ordinal)));
    Check("root wrote and deleted nothing through a link", Directory.GetFileSystemEntries(others).Select(Path.GetFileName).Order(StringComparer.Ordinal).SequenceEqual(["receiver.sock", "secret"]) &&
        File.ReadAllText(secret) == "root's" && File.ReadAllText(Path.Combine(others, "receiver.sock")) == "root's");
    Check("root changed no rights through a link", ModeOf(others) == "755" && ModeOf(secret) == "644");
    Works("the setup can still be removed", () => mac.Setup().Uninstall());
    Check("nothing is left after a hostile sender", Same(mac, empty) && File.Exists(secret));

    // Every program of the sender's account may also have changed its folder long before.
    using var later = Guarded();
    later.SenderStarts = false;
    later.SenderChecks = () =>
    {
        Directory.Delete(later.At.SenderSocketFolder, recursive: true);
        Directory.CreateSymbolicLink(later.At.SenderSocketFolder, others);
    };
    Check("a finish after a changed socket folder ends with a reason", Refused(() => Finish(later)));
    Check("root deletes no socket through a link", File.Exists(Path.Combine(others, "receiver.sock")));
}

// Files that root reads, but others may have made. A pipe or a device must not stop the setup while it holds the lock.
void HostileFiles()
{
    var secret = Path.Combine(fixture, "root-only");
    foreach (var (name, make) in new (string, Action<string>)[]
    {
        ("a pipe", path => Exit("/usr/bin/mkfifo", path)), ("a device", path => File.CreateSymbolicLink(path, "/dev/zero")),
        ("a link", path => File.CreateSymbolicLink(path, secret)), ("a second name of a file", path => Exit("/bin/ln", secret, path)),
        ("a folder", path => Directory.CreateDirectory(path)), ("nothing", _ => { })
    })
    {
        using var mac = Guarded();
        File.WriteAllBytes(secret, mac.ProofKey.ExportSubjectPublicKeyInfo()); // Right, so that only the kind of file can be the reason.
        var file = Path.Combine(mac.At.GuardKey, "proof-key.pub");
        File.Delete(file);
        make(file);
        Check($"not finished: {name} as the guard's public key", RefusedInTime(() => Finish(mac), file, "public key"));
        using var free = InstalledServices.TryLock(mac.Lock);
        Check($"the lock is free again after {name}", free is not null && !mac.Loaded.Contains("system/" + InstalledServices.Sender));
    }
    using (var mac = Guarded())
    {
        var moved = Path.Combine(fixture, "moved-key");
        Directory.Move(mac.At.GuardKey, moved);
        Directory.CreateSymbolicLink(mac.At.GuardKey, moved);
        Check("not finished: a link as the guard's key folder", RefusedInTime(() => Finish(mac), moved, "public key"));
    }
    var pipe = Path.Combine(fixture, "pipe.pem");
    Exit("/usr/bin/mkfifo", pipe);
    using (var mac = Guarded())
    {
        foreach (var (name, file) in new[] { ("a pipe", pipe), ("a device", "/dev/zero") })
            Check($"not finished: {name} as the database certificate", RefusedInTime(() => mac.Setup().Finish(file), file, "database's certificate") && Harmless(mac.Commands));
        var link = Path.Combine(fixture, "link.pem");
        File.CreateSymbolicLink(link, databaseCa);
        Works("the administrator may name a link to the database certificate", () => mac.Setup().Finish(link));
    }
}

void FinishedRemoval()
{
    using (var older = NewMac())
    {
        var empty = older.Picture();
        older.Setup().Install(request!);
        var record = JsonNode.Parse(File.ReadAllText(older.At.Record))!;
        record["request"]!["model"] = "a/model";
        File.WriteAllText(older.At.Record, record.ToJsonString());
        Works("a saved model with a slash can still be removed", () => older.Setup().Uninstall());
        Check("nothing remains of the setup with a slash", Same(older, empty));
    }
    using var mac = NewMac();
    var before = mac.Picture();
    Works("a setup for the finished removal", () => { mac.Setup().Install(request!); Finish(mac); });
    File.WriteAllText(mac.At.Withdrawn, "");
    mac.Off.Add(InstalledServices.Sender);
    var picture = mac.Picture();
    Check("a stopped installation is not set up or finished again", Refused(() => Finish(mac)) && Refused(() => mac.Setup().Install(request!)) && mac.Picture() == picture && File.Exists(mac.At.Withdrawn));
    Works("a finished setup can be removed", () => mac.Setup().Uninstall());
    Check("nothing is left of a finished setup", Same(mac, before));
}

void FinishInterruptions(string kind, bool remove)
{
    var steps = Count(Finish, out var commands, Install);
    {
        int again = 0, removed = 0, tried = 0;
        for (var step = 1; step <= steps; step++)
            {
                using var mac = NewMac();
                var empty = mac.Picture();
                if (!Try2(() => Install(mac))) break;
                var ready = mac.Picture();
                mac.Steps = 0;
                if (kind == "failure") mac.FailAt = step; else if (kind.EndsWith("before", StringComparison.Ordinal)) mac.CrashBefore = step; else mac.CrashAfter = step;
                var stopped = kind == "failure" ? Refused(() => Finish(mac)) : Crashed(() => Finish(mac));
                mac.FailAt = mac.CrashBefore = mac.CrashAfter = 0;
                if (kind == "power failure after" && !stopped) continue; // A file step has no "after".
                tried++;
                if (kind == "failure" && !remove)
                {
                    // Either everything is as before, or the step did not matter and the sender runs.
                    var clean = stopped ? Restored(mac, ready) && RouteOf(mac) == SetupFiles.NoRoute : mac.Loaded.Count == 3;
                    if (!clean) { Console.WriteLine($"  a {kind} at step {step} left something"); continue; }
                }
                if (remove)
                {
                    if (Try2(() => Uninstall(mac)) && Same(mac, empty)) removed++; else Console.WriteLine($"  after a {kind} at step {step}, the removal left something");
                }
                else if (Text(Json(mac.At.Record), "state") == "ready" && mac.Loaded.Count == 3 || Try2(() => Finish(mac)) && mac.Loaded.Count == 3 && Text(Json(mac.At.Record), "state") == "ready") again++;
                else Console.WriteLine($"  after a {kind} at step {step}, the finish does not work again");
            }
        Check($"after a {kind} at any of {tried} steps, " + (remove ? "the setup can be removed" : "finish works again"), steps > 60 && tried > 20 && again + removed == tried);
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
        Check("the status needs no lock", mac.Setup().Status().Count == 5);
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

// The setup makes the folder, fetches the lists once, and lets macOS refresh them.
void Lists()
{
    using var mac = NewMac();
    var at = mac.At;
    var setup = mac.Setup();
    Works("a setup for the lists' check", () => setup.Install(request!));
    foreach (var folder in new[] { at.Lists, at.ListsPrograms }) Folder(mac, folder, "755", null);
    foreach (var file in new[] { at.ListsLimit, at.ServiceFile(InstalledServices.Lists) })
        Check("only the administrator changes " + Path.GetFileName(file), ModeOf(file) == "644" && !mac.Owners.ContainsKey(file));
    Check("the refresh program can run", ModeOf(at.ListsProgram) == "755" && !mac.Owners.ContainsKey(at.ListsProgram));
    Check("the log of the refresh belongs to the administrator", ModeOf(at.ListsLog) == "600" && !mac.Owners.ContainsKey(at.ListsLog));
    Check("the guard is told where the lists are", Text(Json(at.GuardSettings), "revocationListDirectory") == at.Lists);
    Check("the setup runs the first refresh itself, without a note", mac.Refreshes == 1 && !setup.Notes.Any(note => note.Contains("list", StringComparison.Ordinal)));

    var plist = File.Exists(at.ServiceFile(InstalledServices.Lists)) ? XDocument.Load(at.ServiceFile(InstalledServices.Lists)).Root!.Element("dict")!.Elements().Chunk(2).ToDictionary(pair => pair[0].Value, pair => pair[1]) : [];
    string Value(string name) => plist.TryGetValue(name, out var value) ? value.ToString(SaveOptions.DisableFormatting) : "";
    Check("macOS refreshes four times a day by the clock, because a missed time then runs after sleep", plist.TryGetValue("StartCalendarInterval", out var times) && !plist.ContainsKey("StartInterval") &&
        times.Elements("dict").Select(time => string.Join(' ', time.Elements().Select(part => part.Value))).SequenceEqual(["Hour 0 Minute 0", "Hour 6 Minute 0", "Hour 12 Minute 0", "Hour 18 Minute 0"]));
    Check("macOS tries again after a failure, 30 minutes later", Value("KeepAlive") == "<dict><key>SuccessfulExit</key><false /></dict>" && Value("ThrottleInterval") == "<integer>1800</integer>");
    Check("macOS refreshes when the Mac starts", Value("RunAtLoad") == "<true />");
    Check("the refresh runs as root", plist.Count > 0 && !plist.ContainsKey("UserName") && !plist.ContainsKey("GroupName"));
    Check("macOS runs exactly the installed program inside its limit", plist.TryGetValue("ProgramArguments", out var program) &&
        program.Elements().Select(part => part.Value).SequenceEqual(["/usr/bin/sandbox-exec", "-f", at.ListsLimit, at.ListsProgram, at.Lists]));
    Check("the refresh has no .NET diagnostics", Value("EnvironmentVariables").Contains("<key>DOTNET_EnableDiagnostics</key><string>0</string>", StringComparison.Ordinal));
    if (OperatingSystem.IsMacOS()) Check("macOS accepts the service file of the refresh", Exit("/usr/bin/plutil", "-lint", "-s", at.ServiceFile(InstalledServices.Lists)) == 0);

    int Order(string part) => mac.Commands.FindIndex(ran => ran.Contains(part, StringComparison.Ordinal));
    Check("the lists come before the guard starts", Order(at.ListsProgram) >= 0 && Order(at.ListsProgram) < Order("bootstrap system " + at.ServiceFile(InstalledServices.Guard)));

    var before = Directory.GetFiles(at.Lists);
    Works("a finish for the lists' check", () => Finish(mac));
    var selection = Json(Path.Combine(at.SenderHome, "transport/selection.json"));
    Check("the sender is told where the lists are, and gets no fixed one", Text(selection, "version") == "2" && Text(selection, "revocationLists") == at.Lists && Text(selection, "revocationsSha256") is null &&
        !File.Exists(Path.Combine(at.SenderHome, "transport/revocations.pem")));
    Check("the finish refreshes the lists again, and the guard keeps the folder", mac.Refreshes == 2 && Text(Json(at.GuardSettings), "revocationListDirectory") == at.Lists);

    // An emergency stop switches off the other two. The guard still needs the lists to end the session at OpenAI.
    foreach (var service in new[] { InstalledServices.Guard, InstalledServices.Sender }) { mac.Off.Add(service); mac.Run("/bin/launchctl", "bootout", InstalledServices.Target(service)); }
    Check("the refresh goes on after an emergency stop", mac.Loaded.SetEquals(["system/" + InstalledServices.Lists]) && before.Length > 0 && before.All(File.Exists));
}

void ListsRefusals()
{
    foreach (var (name, change) in new (string, Action<PretendMac>)[]
    {
        ("a package without the refresh program", mac => File.Delete(Path.Combine(mac.At.Package, SetupLayout.ListsFolderName, SetupLayout.ListsProgramName))),
        ("a refresh program that cannot run", mac => File.SetUnixFileMode(Path.Combine(mac.At.Package, SetupLayout.ListsFolderName, SetupLayout.ListsProgramName), PretendMac.Mode("644"))),
        ("an existing service file of the refresh", mac => File.WriteAllText(mac.At.ServiceFile(InstalledServices.Lists), "")),
        ("a loaded refresh", mac => mac.Loaded.Add("system/" + InstalledServices.Lists)),
        ("a refresh that was switched off", mac => mac.Off.Add(InstalledServices.Lists))
    })
    {
        using var mac = NewMac();
        change(mac);
        var before = mac.Picture();
        Check("refused without a change: " + name, Refused(() => mac.Setup().Install(request!)) && mac.Picture() == before && Harmless(mac.Commands));
    }
    using (var mac = NewMac())
    {
        mac.ListsStart = false;
        var before = mac.Picture();
        Check("undone: a refresh that macOS does not take", Refused(() => mac.Setup().Install(request!), "refresh") && Same(mac, before));
    }
    using (var mac = Guarded())
    {
        mac.Off.Add(InstalledServices.Lists);
        var before = mac.Picture();
        Check("not finished: a refresh that was switched off", Refused(() => Finish(mac), "switched off") && mac.Picture() == before);
    }
}

void FirstRefresh()
{
    // 1 to 3 are the program's own answers. -1 means that it did not end in time or could not start.
    foreach (var code in new[] { 1, 2, 3, -1 })
    {
        using var mac = NewMac();
        mac.Refresh = _ => code;
        var setup = mac.Setup();
        Works($"the setup stays when the first refresh answers {code}", () => setup.Install(request!));
        Check($"the guard and the regular refresh run after {code}", Text(Json(mac.At.Record), "state") == "guard-ready" && mac.Loaded.SetEquals(["system/" + InstalledServices.Guard, "system/" + InstalledServices.Lists]));
        Check($"the administrator hears about {code} and what happens next", setup.Notes.Any(note => note.Contains("certificate lists", StringComparison.Ordinal) && note.Contains("30 minutes", StringComparison.Ordinal) && note.Contains("sign", StringComparison.Ordinal)));
        var before = mac.Picture();
        mac.Commands.Clear();
        Check($"not finished: a refresh that answers {code}", Refused(() => Finish(mac), code == 3 ? "still running" : "certificate lists") && mac.Picture() == before && mac.Proofs == 0 &&
            !mac.Commands.Any(ran => ran.StartsWith("/bin/launchctl boot", StringComparison.Ordinal) || ran.StartsWith("/usr/bin/sudo", StringComparison.Ordinal)));
        mac.Refresh = _ => 0;
        Works($"the finish works when the lists are there after {code}", () => Finish(mac));
    }
    using (var mac = Guarded())
    {
        mac.Refresh = number => number < 4 ? 3 : 0; // macOS's own refresh ends in the meantime.
        Works("the finish waits for a refresh that is just running", () => mac.Setup(5).Finish(databaseCa));
        Check("and then refreshes by itself", mac.Refreshes == 4);
    }
    using (var mac = Guarded())
    {
        mac.SenderStarts = false;
        var lists = Directory.GetFileSystemEntries(mac.At.Lists).Length;
        Check("a finish that is taken back keeps the lists and their refresh", Refused(() => Finish(mac)) && lists > 0 && Directory.GetFileSystemEntries(mac.At.Lists).Length == lists &&
            mac.Loaded.Contains("system/" + InstalledServices.Lists));
    }
    using (var mac = Guarded())
    {
        // A refresh can take minutes, and the emergency stop does not wait for another command.
        mac.Refresh = _ => { File.WriteAllText(mac.At.Withdrawn, ""); return 0; };
        mac.Commands.Clear();
        Check("an emergency stop during the refresh ends the finish before it changes anything", Refused(() => Finish(mac), "emergency stop") && File.Exists(mac.At.Withdrawn) &&
            !mac.Commands.Any(ran => ran.StartsWith("/bin/launchctl boot", StringComparison.Ordinal) || ran.StartsWith("/usr/bin/sudo", StringComparison.Ordinal)));
    }
    using (var mac = NewMac())
    {
        int quick = 0, patient = 0;
        (int, string) Count(ref int counter, string program, string[] command) { counter++; return mac.Run(program, command); }
        new SenderSetup(mac.At, (program, command) => Count(ref quick, program, command), PosixPrivateStorage.User, TimeSpan.FromSeconds(0.15), PretendMac.Self,
            (program, command) => Count(ref patient, program, command)).Install(request!);
        Check("only the refresh gets the longer time that it can need", patient == 1 && quick > 30);
    }
}

void ListsRemoval()
{
    using (var mac = NewMac())
    {
        var before = mac.Picture();
        Works("a setup for a removal during a refresh", () => mac.Setup().Install(request!));
        var inside = Path.Combine(mac.At.Lists, "refresh.lock");
        if (!File.Exists(inside)) { Check("the refresh left its lock", false); return; }
        using (new FileStream(inside, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Check("a removal waits for a refresh that still runs, and says so", Refused(() => mac.Setup().Uninstall(), "refresh"));
            Check("the folder is still there, and the record too", Directory.Exists(mac.At.Lists) && File.Exists(mac.At.Record));
        }
        Works("the removal works when the refresh has ended", () => mac.Setup().Uninstall());
        Check("nothing is left of the lists", Same(mac, before));
    }
    // A killed setup can leave a refresh that has only begun to start, so it has made no lock yet.
    using (var mac = NewMac())
    {
        var before = mac.Picture();
        Works("a setup for a removal while a refresh starts", () => mac.Setup().Install(request!));
        var inside = Path.Combine(mac.At.Lists, "refresh.lock");
        File.Delete(inside);
        int tries = 0, started = 0, open = 0;
        mac.Meanwhile = () =>
        {
            if (!File.Exists(mac.At.Record) || Text(Json(mac.At.Record), "state") != "removing" || !Directory.Exists(mac.At.Root)) return;
            tries++;
            if (mac.Commands[^1].StartsWith("/usr/bin/chflags", StringComparison.Ordinal) && Directory.Exists(mac.At.Lists)) open++;
            try { using var refresh = new FileStream(inside, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); started++; }
            catch (IOException) { }
        };
        Works("a removal while a refresh starts", () => mac.Setup().Uninstall());
        Check("no refresh can start once the removal has begun", tries > 5 && started == 0);
        Check("the refresh's folder is closed before its lock is deleted", tries > 5 && open == 0);
        mac.Meanwhile = null;
        Check("nothing is left after a refresh that could not start", Same(mac, before));
    }
    using (var mac = NewMac())
    {
        Works("a setup for the new lock's check", () => mac.Setup().Install(request!));
        var inside = Path.Combine(mac.At.Lists, "refresh.lock");
        File.Delete(inside);
        var mode = "";
        mac.Meanwhile = () => { if (mode.Length == 0 && File.Exists(inside)) mode = ModeOf(inside); };
        Works("a removal for the new lock's check", () => mac.Setup().Uninstall());
        Check("no other account can hold the removal's lock", mode == "600");
    }
    using (var mac = Guarded())
    {
        mac.Commands.Clear();
        Works("a removal for the order's check", () => mac.Setup().Uninstall());
        int stopped = mac.Commands.IndexOf("/bin/launchctl bootout system/" + InstalledServices.Lists), gone = mac.Commands.LastIndexOf("/bin/launchctl print system/" + InstalledServices.Lists),
            files = mac.Commands.FindIndex(ran => ran.StartsWith("/usr/bin/chflags", StringComparison.Ordinal));
        Check("the refresh has ended before the folder is deleted", stopped >= 0 && stopped < gone && gone < files);
    }
}

// A setup by the version before the lists: no refresh, one fixed list, and the record's version 1.
void EarlierSetup()
{
    foreach (var state in new[] { "guard-ready", "finishing", "ready" })
    {
        using var mac = NewMac();
        var before = mac.Picture();
        Works("a setup for the earlier version's check", () => { mac.Setup().Install(request!); if (state != "guard-ready") Finish(mac); });
        mac.Run("/bin/launchctl", "bootout", InstalledServices.Target(InstalledServices.Lists));
        foreach (var file in new[] { mac.At.ServiceFile(InstalledServices.Lists), mac.At.ListsLimit, mac.At.ListsLog }) File.Delete(file);
        foreach (var folder in new[] { mac.At.ListsPrograms, mac.At.Lists }) if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(mac.At.Lists);
        var record = JsonNode.Parse(File.ReadAllText(mac.At.Record))!;
        record["version"] = 1;
        record["state"] = state;
        File.WriteAllText(mac.At.Record, record.ToJsonString());
        var picture = mac.Picture();
        Check($"the status of an earlier setup says that its list is not renewed ({state})", mac.Setup().Status() is { Count: 5 } lines && lines[4].Contains("fixed", StringComparison.Ordinal));
        Check($"an earlier setup is not finished by this version ({state})", Refused(() => Finish(mac), state == "ready" ? "already" : "earlier version") && mac.Picture() == picture);
        Works($"an earlier setup can be removed ({state})", () => mac.Setup().Uninstall());
        Check($"nothing is left of an earlier setup ({state})", Same(mac, before));
    }
    using var now = Guarded();
    Check("a new setup has the new version", Text(Json(now.At.Record), "version") == "2");
}

void ListsStatus()
{
    using (var half = NewMac())
    {
        half.CrashBefore = 40; // After the record, and before the guard is ready.
        Check("an unfinished setup says nothing about lists", Crashed(() => Install(half)) && half.Setup().Status() is { Count: 4 });
    }
    using var mac = Guarded();
    string Line() => mac.Setup().Status()[^1];
    foreach (var file in Directory.GetFiles(mac.At.Lists)) File.Delete(file);
    Check("the status says that there is no list, and what that means", Line().Contains("no certificate lists", StringComparison.Ordinal) && Line().Contains("sign", StringComparison.Ordinal));
    DateTimeOffset first = new(2100, 1, 2, 3, 4, 0, TimeSpan.Zero), later = new(2100, 5, 6, 7, 8, 0, TimeSpan.Zero);
    mac.PutList("a", PretendMac.MadeUpList(later));
    mac.PutList("b", PretendMac.MadeUpList(first));
    Check("the status says until when all lists are good", Line().Contains("2 ", StringComparison.Ordinal) && Line().Contains("2100-01-02 03:04 UTC", StringComparison.Ordinal) && !Line().Contains("2100-05", StringComparison.Ordinal));
    mac.PutList("c", PretendMac.MadeUpList(DateTimeOffset.UtcNow.AddMinutes(-5)));
    Check("the status names an ended list", Line().Contains("2100-01-02 03:04 UTC", StringComparison.Ordinal) && Line().Contains("1 ended", StringComparison.Ordinal));
    mac.PutList("d", [1, 2, 3]);
    Check("the status names a damaged list", Line().Contains("1 cannot be read", StringComparison.Ordinal));
    File.WriteAllText(Path.Combine(mac.At.Lists, new string('e', 64) + ".crl.new"), "");
    Check("the rest of a stopped refresh is not counted", Line().Contains("1 cannot be read", StringComparison.Ordinal));
}

void Downloads()
{
    const string off = "sudo sender-setup downloads off", on = "sudo sender-setup downloads on";
    const string label = InstalledServices.Lists, target = "system/" + label;
    const string declined = "You did not agree, so nothing was changed.";
    static bool Notice(string text) => new[] { "auth.openai.com", "api.openai.com", "HTTPS", "plain HTTP", "finish",
        "00:00", "06:00", "12:00", "18:00", "30 minutes", off, "yes" }.All(word => text.Contains(word, StringComparison.Ordinal));
    foreach (var answer in new[] { "yes", " yes ", "no", "y", "YES", "", null })
    {
        using var output = new StringWriter();
        using var input = new StringReader(answer is null ? "" : answer + "\n");
        void Ask() => SenderSetup.AgreeToDownloads(input, output);
        Check($"installation answer '{answer ?? "EOF"}'", answer?.Trim() == "yes" ? Try2(Ask) : Refused(Ask, declined));
        Check("the notice explains the downloads before asking", Notice(output.ToString()) && output.ToString().TrimEnd().EndsWith("yes", StringComparison.Ordinal));
    }
    if (OperatingSystem.IsMacOS())
    {
        foreach (var answer in new[] { "no", null })
        {
            var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "Confluxor.SenderSetup.dll"), "install", .. arguments])
                { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.Environment["SUDO_UID"] = "501";
            using var program = Process.Start(start)!;
            if (answer is not null) program.StandardInput.WriteLine(answer);
            program.StandardInput.Close();
            var output = program.StandardOutput.ReadToEnd();
            var error = program.StandardError.ReadToEnd();
            program.WaitForExit();
            Check($"the real installer declines {answer ?? "EOF"} before setup", program.ExitCode == 1 && Notice(output) && error.Trim() == declined);
        }
    }
    using (var mac = NewMac())
    {
        var saved = Console.Out;
        using var output = new StringWriter();
        bool reminded = false;
        var owner = new OwnerCommands(mac.At, PretendMac.Owner, new(mac.At.GuardSocket, 502), (_, _) =>
        {
            reminded = output.ToString().Contains(off, StringComparison.Ordinal) && output.ToString().Contains("certificate lists", StringComparison.Ordinal);
            return (0, "");
        });
        try { Console.SetOut(output); Try2(() => owner.AskForApproval(OwnerCommands.Confirm, "made-up", Guid.NewGuid())); }
        finally { Console.SetOut(saved); }
        Check("the reminder comes before the confirmation helper", reminded);
    }

    static string Snapshot(PretendMac mac) => mac.Picture() + "\n" + string.Join('\n',
        Directory.GetFiles(mac.At.Library, "*", SearchOption.AllDirectories).Where(path => path != mac.Lock)
            .Order(StringComparer.Ordinal).Select(path => path + " " + HashOf(path)));
    static bool Changed(PretendMac mac, bool enabled) => Try2(() => mac.Setup().Downloads(enabled)) &&
        mac.Loaded.Contains(target) == enabled && mac.Off.Contains(label) != enabled;
    foreach (var finished in new[] { false, true })
    {
        using var mac = Guarded();
        File.WriteAllText(Path.Combine(mac.At.GuardSignIn, "chatgpt.json"), "made-up sign-in");
        if (finished) Finish(mac);
        mac.PutList("a", PretendMac.MadeUpList(new(2100, 1, 2, 3, 4, 0, TimeSpan.Zero)));
        var before = Snapshot(mac);
        mac.Loaded.Remove(target);
        mac.Off.Add(label);
        var stopped = Snapshot(mac);
        mac.Loaded.Add(target);
        mac.Off.Remove(label);
        mac.Commands.Clear();
        var refreshes = mac.Refreshes;
        string? note = null;
        Try2(() => note = mac.Setup().Downloads(false));
        Check($"only the refresh is off (finished {finished})", note != null && Snapshot(mac) == stopped && mac.Refreshes == refreshes);
        Check("off explains expiry and signing out first", note != null && new[] { "2100-01-02 03:04 UTC", "sign-in", "calls", "sign-out", "sign out first" }
            .All(word => note.Contains(word, StringComparison.Ordinal)));
        var disable = mac.Commands.IndexOf("/bin/launchctl disable " + target);
        Check("disable before bootout", disable >= 0 && disable < mac.Commands.IndexOf("/bin/launchctl bootout " + target));
        Check("repeating off leaves everything alone", Changed(mac, false) && Snapshot(mac) == stopped);
        var status = mac.Setup().Status()[^1];
        Check("off with lists shows expiry and how to restart", status.Contains("2100-01-02 03:04 UTC") && status.Contains("switched off") && status.Contains(on) && !status.Contains("30 minutes"));
        if (!finished)
            Check("finish refuses before refresh or changes", Refused(() => Finish(mac), on) && mac.Refreshes == refreshes && Snapshot(mac) == stopped);
        mac.Commands.Clear();
        Check("on starts a download and restores the setup", Try2(() => note = mac.Setup().Downloads(true)) && note?.Contains("started") == true && Snapshot(mac) == before);
        Check("on twice starts only once", Changed(mac, true) && Snapshot(mac) == before && mac.Refreshes == refreshes &&
            mac.Commands.Count(command => command == "/bin/launchctl bootstrap system " + mac.At.ServiceFile(label)) == 1);
        if (!finished) Works("finish after on", () => Finish(mac));
    }
    using (var mac = NewMac())
    {
        mac.Refresh = _ => 3;
        Install(mac);
        Check("off without lists", Changed(mac, false));
        var status = mac.Setup().Status()[^1];
        Check("off without lists promises no retries", status.Contains("no certificate lists") && status.Contains("switched off") && status.Contains(on) && !status.Contains("30 minutes"));
        Works("remove while off and install again", () => { Uninstall(mac); Install(mac); });
        Check("the new setup refreshes", mac.Loaded.Contains(target) && !mac.Off.Contains(label));
    }
    foreach (var problem in new[] { "missing", "old", "installing", "removing", "locked", "administrator" })
    {
        using var mac = NewMac();
        if (problem != "missing") Install(mac);
        if (problem is "old" or "installing" or "removing")
        {
            var record = JsonNode.Parse(File.ReadAllText(mac.At.Record))!;
            if (problem == "old") record["version"] = 1;
            else record["state"] = problem;
            File.WriteAllText(mac.At.Record, record.ToJsonString());
        }
        using var held = problem == "locked" ? InstalledServices.TryLock(mac.Lock) : null;
        var setup = problem == "administrator" ? new SenderSetup(mac.At, mac.Run, PosixPrivateStorage.User + 1) : mac.Setup();
        var before = Snapshot(mac);
        mac.Commands.Clear();
        foreach (var enabled in new[] { false, true })
            Check($"refused {problem}, enabled {enabled}", Refused(() => setup.Downloads(enabled), problem == "administrator" ? "administrator" : "") &&
                Snapshot(mac) == before && mac.Commands.Count == 0);
    }
    using (var mac = Guarded())
    {
        Finish(mac);
        File.WriteAllText(mac.At.Withdrawn, "stopped");
        foreach (var service in new[] { InstalledServices.Guard, InstalledServices.Sender })
        {
            mac.Off.Add(service);
            mac.Run("/bin/launchctl", "bootout", InstalledServices.Target(service));
        }
        var before = Snapshot(mac);
        Check("neither switch lifts an emergency stop", Changed(mac, false) && mac.Off.Count == 3 && mac.Loaded.Count == 0 &&
            Changed(mac, true) && Snapshot(mac) == before);
    }
    foreach (var enabled in new[] { false, true })
    {
        foreach (var stale in new[] { true, false })
        {
            using var mac = NewMac();
            Install(mac);
            if (enabled) mac.Setup().Downloads(false);
            mac.PrintDisabled = stale ? mac.Run("/bin/launchctl", "print-disabled", "system") : (1, "");
            var repeat = enabled ? on : off;
            var answer = stale ? "the old state" : "no answer";
            Check($"{repeat} refuses and names the retry when print-disabled gives {answer}",
                Refused(() => mac.Setup().Downloads(enabled), "Repeat " + repeat) &&
                mac.Off.Contains(label) != enabled && !mac.Loaded.Contains(target));
            mac.PrintDisabled = null;
            Check($"{repeat} works after {answer}", Changed(mac, enabled));
        }
        using var sample = NewMac();
        Install(sample);
        if (enabled) Changed(sample, false);
        sample.Commands.Clear();
        Check($"measure the steps for enabled {enabled}", Changed(sample, enabled));
        for (int step = 1; step <= sample.Commands.Count; step++)
        {
            var command = sample.Commands[step - 1].Split(' ')[1];
            foreach (var when in new[] { "before", "after", "failure" })
            {
                if (when == "failure" && command == "print") continue;
                using var mac = NewMac();
                Install(mac);
                if (enabled) Changed(mac, false);
                mac.Steps = 0;
                if (when == "before") mac.CrashBefore = step;
                if (when == "after") mac.CrashAfter = step;
                if (when == "failure") mac.FailAt = step;
                void Switch() => mac.Setup().Downloads(enabled);
                var interrupted = when == "failure" ? Refused(Switch, enabled ? on : off) : Crashed(Switch);
                Check($"retry succeeds ({when} {command} at step {step})", interrupted && Changed(mac, enabled));
            }
        }
    }
}

// macOS's real rules, tried as this user. Nothing outside this Mac is asked, and the refresh program ends before it connects.
void RealListsLimit(string build, string probe, string fileProbe)
{
    using var mac = NewMac();
    var package = Path.Combine(mac.At.Package, SetupLayout.ListsFolderName);
    Directory.Delete(package, recursive: true);
    if (Exit("/bin/cp", "-R", build, package) != 0) throw new InvalidOperationException();
    // The package has .NET in the program's own folder. The limit opens no other place for it.
    var library = Path.GetDirectoryName(typeof(object).Assembly.Location)!; // …/shared/Microsoft.NETCore.App/VERSION
    string dotnet = Path.GetFullPath(Path.Combine(library, "../../..")), runtime = Path.Combine(mac.At.ListsPrograms, "dotnet");
    foreach (var part in new[] { Path.GetRelativePath(dotnet, library), Path.Combine("host/fxr", Path.GetFileName(library)) })
    {
        var target = Path.Combine(package, "dotnet", part);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (Exit("/bin/cp", "-R", Path.Combine(dotnet, part), target) != 0) throw new InvalidOperationException();
    }
    Works("a setup with the real refresh program", () => { mac.Setup().Install(request!); Finish(mac); });
    if (!File.Exists(mac.At.ListsLimit)) { Check("the limit of the refresh exists", false); return; }
    int Limited(params string[] command) => Exit("/usr/bin/env", ["-i", "HOME=/var/empty", "DOTNET_EnableDiagnostics=0", "DOTNET_ROOT=" + runtime,
        "/usr/bin/sandbox-exec", "-f", mac.At.ListsLimit, mac.At.ListsProgram, .. command]);
    using (new FileStream(Path.Combine(mac.At.Lists, "refresh.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        Check("the real program starts inside the limit, and sees that another refresh runs", Limited(mac.At.Lists) == 3);
    Check("the real program refuses a missing folder inside the limit", Limited(mac.At.Lists + "x") == 2);

    void Try(string tool, params (string Name, bool Open, string[] Command)[] tries)
    {
        File.Copy(tool, mac.At.ListsProgram, overwrite: true);
        foreach (var (name, open, command) in tries)
        {
            Check($"the limit of the refresh {(open ? "allows" : "blocks")} {name}", Limited(command) == (open ? 0 : 1)); // 1 is EPERM.
            if (!open) Check($"without the limit nothing blocks {name}", Exit(tool, command) != 1);
        }
    }
    using var here = new TcpListener(IPAddress.Loopback, 0);
    here.Start();
    var host = MacTools.Run("/usr/sbin/scutil", "--get", "LocalHostName").Output.Trim() + ".local"; // macOS answers for its own name by itself.
    File.Delete(mac.At.GuardSocket);
    using var guard = Listener(mac.At.GuardSocket);
    // 192.0.2.1 is reserved for documentation, so nothing answers there.
    Try(probe, ("HTTPS", true, ["tcp", "192.0.2.1", "443"]), ("the plain HTTP of the lists", true, ["tcp", "192.0.2.1", "80"]), ("another port", false, ["tcp", "192.0.2.1", "22"]),
        ("a UDP packet", false, ["udp", "192.0.2.1", "53"]), ("a program on this Mac", false, ["tcp", "127.0.0.1", $"{((IPEndPoint)here.LocalEndpoint).Port}"]), ("HTTPS on this Mac", false, ["tcp", "127.0.0.1", "443"]),
        ("a listening port", false, ["listen", "127.0.0.1", $"{FreePort()}"]), ("the guard's socket", false, ["unix", mac.At.GuardSocket]), ("macOS's name lookup", true, ["name", host, ""]), ("another program", false, ["exec", "/usr/bin/true"]));
    string secret = Path.Combine(mac.At.SenderHome, "database-password"), key = Path.Combine(mac.At.GuardKey, "proof-key.pub");
    Try(fileProbe, ("a new file in the folder of the lists", true, ["write", Path.Combine(mac.At.Lists, "new")]), ("a new file beside it", false, ["write", Path.Combine(mac.At.Root, "new")]),
        ("a new file elsewhere", false, ["write", Path.Combine(mac.Home, "new")]), ("a change of its own rules", false, ["write", mac.At.ListsLimit]), ("reading a list", true, ["read", Path.Combine(mac.At.Lists, "new")]),
        ("reading the sender's password", false, ["read", secret]), ("reading the guard's key folder", false, ["read", key]), ("reading the Worker's token", false, ["read", mac.At.HandoffToken]),
        ("looking into the owners' home folders", false, ["read", "/Users"]));
    // It runs as root, so a program that took it over could otherwise do all of this.
    string list = Path.Combine(mac.At.Lists, "new"), ledger = mac.At.KeptLedger(Guid.NewGuid());
    File.WriteAllText(ledger, "");
    Try(fileProbe, ("reading a kept permit ledger", false, ["read", ledger]), ("reading macOS's settings", false, ["read", "/private/etc/hosts"]), ("looking into macOS's own data", false, ["read", "/private/var/db"]),
        ("looking into the accounts' temporary folders", false, ["read", "/private/var/folders"]), ("another way to the same data", false, ["read", "/System/Volumes/Data/private/etc/hosts"]),
        ("a signal to another program", false, ["signal", $"{Environment.ProcessId}"]), ("setting the clock", false, ["may", "system-set-time"]), ("changing a kernel setting", false, ["may", "sysctl-write"]),
        ("restarting the Mac", false, ["may", "system-reboot"]), ("opening a device driver", false, ["may", "iokit-open"]), ("changing the Mac's start settings", false, ["may", "nvram-set"]), ("facts about other programs", false, ["may", "process-info-pidinfo"]), ("a second process", false, ["may", "process-fork"]),
        ("a list that everyone may read", true, ["mode", list]), ("a program that runs as root for everyone", false, ["setuid", list]), ("a lock on a list", false, ["flags", list]),
        ("another mode of the folder", false, ["mode", mac.At.Lists]), ("a lock on the folder", false, ["flags", mac.At.Lists]), ("a link among the lists", false, ["link", list + "-link"]),
        ("a folder among the lists", false, ["folder", list + "-folder"]), ("removing an old list", true, ["remove", list]));
    foreach (var file in Directory.GetFileSystemEntries(mac.At.Lists)) if (Directory.Exists(file)) Directory.Delete(file); else File.Delete(file);
    Try(fileProbe, ("removing the folder of the lists", false, ["remove-folder", mac.At.Lists]));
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

// The setup's own trial, with macOS's real limit. It must notice every kind of hole.
void RealNetworkTrial()
{
    using var mac = NewMac();
    Works("a setup for the trial's check", () => mac.Setup().Install(request!));
    File.Delete(mac.At.GuardSocket);
    using var guard = Listener(mac.At.GuardSocket);
    var program = Path.Combine(AppContext.BaseDirectory, "Confluxor.SenderSetup");
    var limit = File.Exists(mac.At.NetworkLimit) ? File.ReadAllText(mac.At.NetworkLimit) : "";
    int Trial(string rules) => Exit("/usr/bin/env", "-i", "HOME=/var/empty", $"TMPDIR={mac.At.SenderTemporary}/", "DOTNET_EnableDiagnostics=0",
        "DOTNET_ROOT=" + Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "../../..")), "/usr/bin/sandbox-exec", "-p",
        rules + $"(allow process-exec (literal \"{program}\"))\n", program, "try-limit", mac.At.GuardSocket, $"{senderPort}", $"{databasePort}");
    Check("the trial accepts the setup's own network limit", Trial(limit) == 0);
    foreach (var (name, hole) in new[]
    {
        ("no limit at all", "(allow network*) (allow process-exec*)"), ("the internet", "(allow network-outbound (remote tcp \"*:443\"))"), ("UDP", "(allow network-outbound (remote udp \"*:*\"))"),
        ("the internet over IPv6", "(allow network-outbound (remote tcp6 \"*:443\"))"), ("another local port", "(allow network-outbound (remote tcp \"localhost:*\"))"),
        ("another local port over IPv6", "(allow network-outbound (remote tcp6 \"localhost:*\"))"), ("UDP on this Mac", "(allow network-outbound (remote udp \"localhost:*\"))"), ("another listening port", "(allow network-bind network-inbound (local tcp \"*:*\"))"),
        ("other private sockets", "(allow network-bind network-inbound (local unix-socket))"), ("other programs", "(allow process-exec*)")
    })
        Check("the trial notices a hole: " + name, Trial(limit + hole + "\n") == 1);
    guard.Close();
    Check("the trial notices that the guard cannot be reached", Trial(limit) == 1);
}

PretendMac NewMac() => new(Directory.CreateDirectory(Path.Combine(fixture, $"{++folders}")).FullName);
static string HashOf(string path) => File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : "";
static string Certificate(bool authority)
{
    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var made = new CertificateRequest("CN=made-up database", key, HashAlgorithmName.SHA256);
    made.CertificateExtensions.Add(new X509BasicConstraintsExtension(authority, false, 0, true));
    using var certificate = made.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    return certificate.ExportCertificatePem() + "\n";
}
bool Harmless(List<string> commands) => commands.All(command => command.StartsWith("/usr/bin/uname", StringComparison.Ordinal) ||
    command.StartsWith("/usr/bin/sw_vers", StringComparison.Ordinal) || command.Contains(" -list ", StringComparison.Ordinal) ||
    command.Contains(" -read ", StringComparison.Ordinal) || command.StartsWith("/bin/launchctl print", StringComparison.Ordinal));
// macOS keeps the folders that it locks. Everything else must be as before.
bool Same(PretendMac mac, string before) => Kept(mac.Picture()) == Kept(before);
static string Kept(string picture) => string.Join('\n', picture.Split('\n').Where(line => !line.EndsWith("locked", StringComparison.Ordinal)));
// macOS makes folders for the sender's account when its program first runs. Only the removal deletes them.
bool Restored(PretendMac mac, string before) => Same(mac, before) || Same(mac, string.Join('\n', before.Split('\n').Concat(mac.UserFolders.Where(folder => folder.Value == "499")
    .Select(folder => folder.Key)).Order(StringComparer.Ordinal)));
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
    catch (Exception error) when (error is NotImplementedException or IOException or UnauthorizedAccessException) { return false; } // An error without an explanation is no refusal.
}
static bool RefusedInTime(Action work, string pipe, string reason)
{
    var refusal = Task.Run(() => Refused(work, reason));
    if (refusal.Wait(TimeSpan.FromSeconds(10))) return refusal.Result;
    using (File.OpenWrite(pipe)) { } // Lets the waiting program go on, so that the checks can end.
    refusal.Wait();
    return false;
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
