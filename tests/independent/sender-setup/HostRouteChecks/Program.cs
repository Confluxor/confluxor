using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Confluxor.Host;
using Confluxor.SenderSetup;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

[assembly: UnsupportedOSPlatform("windows")]

if (args is not ([_] or [_, "without-platform"]) || Directory.EnumerateFileSystemEntries(args[0]).Any())
    return 1;

var home = args[0];
var path = Path.Combine(home, "route.json");
var me = PosixPrivateStorage.User;
var deployment = Guid.Parse("11111111-1111-1111-1111-111111111111");
var epoch = Guid.Parse("22222222-2222-2222-2222-222222222222");
const string profile = "chatgpt";
string permit = new('A', 64), grant = new('B', 64), enrolled = new('C', 64), handoff = new('D', 64);
var installation = $$"""{"deployment":"{{deployment}}","profile":"{{profile}}"}""";
var good = $$"""
    {
      "version":1,"purpose":"confluxor-personal-sender-route-v1",
      "installation":{{installation}},"authorityEpoch":"{{epoch}}","port":5002,
      "qualifiedSince":"2026-01-01T00:00:00Z","listenerCertificate":"AQ==",
      "sender":{
        "workerUid":501,"senderUid":502,"personalInstallation":{{installation}},
        "route":{"id":"chatgpt-direct","model":"model-1"},
        "authorizationKeySha256":"{{permit}}","subscriptionGrantBindingSha256":"{{grant}}",
        "permitLedgerIdentity":"ledger-1"
      },
      "proofKey":"Ag==","proofKeySha256":"{{permit}}","guardSha256":"{{permit}}",
      "senderSha256":"{{permit}}","tlsHelperSha256":"{{permit}}","networkLimitSha256":"{{permit}}",
      "enrolledReceiverSettingsSha256":"{{enrolled}}","enrolledCertificateSha256":"{{permit}}",
      "handoffTokenSha256":"{{handoff}}"
    }
    """;
int passed = 0, failed = 0, skipped = 0;
void Check(string name, Func<bool> test)
{
    try
    {
        if (test()) { passed++; return; }
        Console.WriteLine("FAIL " + name);
    }
    catch (Exception error) { Console.WriteLine($"FAIL {name} ({error.GetType().Name})"); }
    failed++;
}

MacLocalPersonalRoute Read() => MacLocalPersonalRoute.Read(path, deployment, profile, 501, me);
bool Refused(Func<MacLocalPersonalRoute> read)
{
    try { read(); return false; }
    catch (LocalSetupException error) { return error.Message == "The installed sender route is unavailable or invalid." && error.InnerException is null; }
}

File.WriteAllText(path, good);
Check("all route facts and only the three Worker settings", () =>
{
    // Independent SHA-256 of the compact installer identity using Python json and hashlib.
    const string digest = "FD42CA8031501D1411929079FDD503988DF9EC24627109C35BDA99DF87B19D6D";
    var route = Read();
    return route == new MacLocalPersonalRoute(path, deployment, profile, 501, 502, "chatgpt-direct", "model-1", epoch, 5002, digest, enrolled, handoff, permit)
        && route.WorkerSettings is { Count: 3 } settings && settings["LOCAL_PERSONAL_SENDER_ROUTE_FILE"] == path
        && settings["LOCAL_PERSONAL_CATALOGUE_SETTINGS_SHA256"] == enrolled
        && settings["LOCAL_PERSONAL_SENDER_SERVICE_FILE"] == Path.Combine(home, "service.json")
        // On a real Mac, both paths must be the ones that the setup writes.
        && (route with { File = MacLocalPersonalRoute.InstalledFile }).WorkerSettings is var installed
        && installed["LOCAL_PERSONAL_SENDER_ROUTE_FILE"] == new SetupLayout().Route
        && installed["LOCAL_PERSONAL_SENDER_SERVICE_FILE"] == new SetupLayout().SenderSettings
        && new SetupLayout().SenderSettings == "/Library/Confluxor/ChatGPT/settings/service.json";
});

void Reject(string name, string json)
{
    File.WriteAllText(path, json);
    Check(name, () => Refused(Read));
}
Reject("installation", good.Replace("\"installation\":" + installation, "\"installation\":" + installation.Replace($"{deployment}", $"{epoch}")));
Reject("profile", good.Replace("\"installation\":" + installation, "\"installation\":" + installation.Replace(profile, "other")));
Reject("owner", good.Replace("501", "503"));
Reject("root sender", good.Replace("502", "0"));
Reject("owner as sender", good.Replace("502", "501"));
Reject("version", good.Replace("\"version\":1", "\"version\":2"));
Reject("purpose", good.Replace("route-v1", "route-v2"));
Reject("extra field", good.Insert(1, "\"extra\":1,"));
Reject("missing field", good.Replace("\"proofKey\":\"Ag==\",", ""));
Reject("duplicate", good.Insert(1, "\"version\":1,"));
Reject("nested duplicate", good.Replace("\"workerUid\"", "\"workerUid\":501,\"workerUid\""));
Reject("depth above eight", good.Replace("\"Ag==\"", "[[[[[[[[1]]]]]]]]"));
Reject("number for text", good.Replace("\"model-1\"", "1"));
Reject("empty epoch", good.Replace($"{epoch}", $"{Guid.Empty}"));
Reject("low port", good.Replace("5002", "1023"));
Reject("high port", good.Replace("5002", "65536"));
Reject("quoted provider", good.Replace("chatgpt-direct", "chatgpt'direct"));
Reject("empty model", good.Replace("model-1", ""));
Reject("leading punctuation", good.Replace("model-1", "-model"));
Reject("slash in provider", good.Replace("chatgpt-direct", "chatgpt/direct"));
Reject("slash in model", good.Replace("model-1", "a/model"));
Reject("long provider", good.Replace("chatgpt-direct", new string('x', 129)));
Reject("lowercase digest", good.Replace(enrolled, enrolled.ToLowerInvariant()));
Reject("short digest", good.Replace(handoff, handoff[1..]));
Reject("missing nested field", good.Replace("\"model\"", "\"other\""));
Reject("personal installation", good.Replace("\"personalInstallation\":" + installation, "\"personalInstallation\":" + installation.Replace(profile, "other")));
Reject("broken JSON", good[..^1]);
Reject("empty", "");
Reject("oversize", good.PadRight(65537));

File.WriteAllText(path, good);
bool InvalidPath(string file) => Refused(() => MacLocalPersonalRoute.Read(file, deployment, profile, 501, me));
Check("missing", () => InvalidPath(path + ".missing"));
File.CreateSymbolicLink(path + ".link", path);
Check("link", () => InvalidPath(path + ".link"));
var mode = File.GetUnixFileMode(path);
File.SetUnixFileMode(path, mode | UnixFileMode.GroupWrite);
Check("group write", () => InvalidPath(path));
File.SetUnixFileMode(path, mode);
var folder = Directory.CreateDirectory(Path.Combine(home, "folder")).FullName;
File.Copy(path, Path.Combine(folder, "route.json"));
File.SetUnixFileMode(folder, File.GetUnixFileMode(folder) | UnixFileMode.OtherWrite);
Check("writable parent", () => InvalidPath(Path.Combine(folder, "route.json")));
Check("parent traversal", () => InvalidPath(Path.Combine(folder, "..", "route.json")));
Check("default installer", () => Refused(() => MacLocalPersonalRoute.Read(path, deployment, profile, 501)));

if (args.Length == 2 || !OperatingSystem.IsMacOS()) skipped = 8;
else
{
    try { PlatformChecks(); }
    catch (Exception error) { failed++; Console.WriteLine($"FAIL platform fixture ({error.GetType().Name})"); }
}
Console.WriteLine($"Host route: {passed} passed, {failed} failed, {skipped} skipped.");
return failed == 0 ? 0 : 1;

void PlatformChecks()
{
    Environment.SetEnvironmentVariable("HOME", home);
    var profiles = Path.Combine(home, ".confluxor-local-profiles");
    var root = Path.Combine(profiles, profile);
    const UnixFileMode ownerOnly = (UnixFileMode)0b111_000_000;
    Directory.CreateDirectory(profiles, ownerOnly);
    Directory.CreateDirectory(root, ownerOnly);
    var mark = Path.Combine(root, "installation");
    File.WriteAllText(mark, $"named-v1:{profile}:{deployment:D}\n");
    File.SetUnixFileMode(mark, UnixFileMode.UserRead | UnixFileMode.UserWrite);

    using var proof = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var request = new SetupRequest(me, deployment, profile, "chatgpt-direct", "model-1", "", 5002, 5001);
    var files = SenderFiles.Make(new(new SetupLayout(home), request, me + 1, grant, "ledger-1",
        proof.ExportSubjectPublicKeyInfo(), permit, permit, permit, permit, [1], [2], [3], DateTimeOffset.UtcNow));
    Check("database host matches the Host certificate", () =>
    {
        MacLocalInstallation.WriteCertificate(home, "postgres");
        using var certificate = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(
            File.ReadAllText(Path.Combine(home, "postgres.pem")));
        var receiver = files.Private.Single(file => file.Name == "native-receiver.json");
        return certificate.MatchesHostname(JsonNode.Parse(receiver.Contents)!["databaseHost"]!.GetValue<string>());
    });
    File.WriteAllBytes(path, files.Route);
    MacLocalPersonalRoute Host() => MacLocalPersonalRoute.Read(path, deployment, profile, me, me);
    string Worker() => PersonalSenderRoute.Load(path, me).StableRoute.ToUpperInvariant();
    Check("installer, Host and Worker agree", () => Host().RouteSha256 == files.RouteSha256 && Worker() == files.RouteSha256);
    const string prefix = "CONFLUXOR_MANAGEMENT_";
    PersonalCatalogueSelection? Launch(bool change)
    {
        var environment = Host().WorkerSettings.ToDictionary(pair => prefix + pair.Key, pair => pair.Value);
        environment[prefix + "LOCAL_IDENTITY_DIRECTORY"] = Path.Combine(root, "profile");
        if (change) environment[prefix + "LOCAL_PERSONAL_CATALOGUE_SETTINGS_SHA256"] = enrolled;
        return PersonalCatalogueSelection.ReadLaunch(environment.GetValueOrDefault, deployment, me);
    }
    Check("Worker launch", () => Launch(false) is { SenderRoute: not null } selection && selection.SettingsPin == files.SettingsSha256);
    Check("wrong launch hash", () =>
    {
        try { Launch(true); return false; }
        catch (InvalidDataException) { return true; }
    });
    void Changed(string name, Action<JsonNode> change) => Check(name, () =>
    {
        var json = JsonNode.Parse(files.Route)!;
        change(json);
        File.WriteAllText(path, json.ToJsonString());
        var digest = Host().RouteSha256;
        return digest != files.RouteSha256 && digest == Worker();
    });
    Changed("port", j => j["port"] = 5003);
    Changed("epoch", j => j["authorityEpoch"] = epoch);
    Changed("model", j => j["sender"]!["route"]!["model"] = "model-2");
    Changed("permit key", j => j["sender"]!["authorizationKeySha256"] = permit);
}
