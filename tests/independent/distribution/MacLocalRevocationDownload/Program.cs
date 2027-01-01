using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using Confluxor.Host;
using Confluxor.Worker.Inference;

// Follows the choice from the pinned engineering selection to the installed Worker's service file, and then into the
// Worker's own transport. Made-up profile only: no launchd job, no network and no account.
if (!OperatingSystem.IsMacOS())
{
    Console.WriteLine("SKIP The installed Worker's service file exists only on macOS.");
    return 77;
}

const string Choice = "chatGptRevocationDownload";
const string Variable = "CONFLUXOR_CHATGPT_OAUTH_CRL_DOWNLOAD";
const string Catalogue = "personal-installed-subscription-catalogue-v1";
const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;
var custody = Environment.GetEnvironmentVariable("CONFLUXOR_ENGINEERING_CUSTODY") ?? "/private/tmp";
var root = Path.Combine(Path.GetFullPath(custody), "revocation-download-" + Guid.NewGuid().ToString("N"));
var engineering = Path.Combine(root, "profile", "engineering");
var deployment = Guid.NewGuid();
int passed = 0, failed = 0;
try
{
    foreach (var folder in new[] { root, Path.Combine(root, "profile"), engineering, Path.Combine(engineering, "senders"),
        Path.Combine(engineering, "senders", "subscription"), Path.Combine(engineering, "senders", "metered") })
        Directory.CreateDirectory(folder, Private | UnixFileMode.UserExecute);
    var catalog = Save("catalog.json", new { });
    var trustKey = Save("gateway-public.der", new { synthetic = true });
    var managed = Save("managed.json", new { INSTALLATION_GRANTS_FILE = "installation-grants.json" });
    var receiver = Save("senders/subscription/native-receiver.json", new { qualificationMode = Catalogue });
    var metered = Save("senders/metered/native-receiver.json", new { });

    Dictionary<string, object?> Selection(object? choice = null, bool chosen = true)
    {
        var selection = new Dictionary<string, object?>
        {
            ["version"] = 1, ["installation"] = deployment.ToString("D"), ["admission"] = false, ["dispatch"] = false,
            ["catalogSha256"] = catalog, ["profilePolicySha256"] = new string('a', 64), ["managedSha256"] = managed,
            ["gatewayTrustKeySha256"] = trustKey,
            ["personalSenders"] = new Dictionary<string, string> { ["subscription"] = receiver }
        };
        if (chosen) selection[Choice] = choice;
        return selection;
    }

    var unset = Try(() => Service(Selection(chosen: false)));
    var off = Try(() => Service(Selection(false)));
    var on = Try(() => Service(Selection(true)));

    Check("without the choice the service has no list download", unset is not null && !unset.Keys.Any(OAuth));
    Check("an explicit false gives the same service", off is not null && Same(off, unset));
    Check("the choice sets the Worker's own variable to enabled", on?.GetValueOrDefault(Variable) == "enabled");
    Check("the choice changes nothing else in the service", on is not null && on.Remove(Variable, out _) && Same(on, unset));
    Check("the other settings keep their names", unset is not null &&
        unset.GetValueOrDefault("CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY") == Path.Combine(engineering, "gateway-public.der") &&
        unset.Keys.Where(key => key != "CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY")
            .All(key => key.StartsWith("CONFLUXOR_MANAGEMENT_", StringComparison.Ordinal)));

    var chosenService = Try(() => Service(Selection(true)));
    Check("the Worker started with the choice checks the lists itself", chosenService is not null && ChecksLists(chosenService));
    Check("the Worker started without the choice keeps the platform check", unset is not null && !ChecksLists(unset));

    foreach (var (name, value) in new (string, object?)[] { ("text", "enabled"), ("a number", 1), ("null", null) })
        Check(name + " instead of true or false is refused", Refusal(Selection(value)) ==
            "Engineering selection field must be a boolean: " + Choice);

    const string NoReceiver = "The revocation list download requires the single personal catalogue receiver.";
    var none = Selection(true);
    none.Remove("personalSenders");
    Check("the choice without a receiver is refused", Refusal(none) == NoReceiver);
    var paid = Selection(true);
    paid["personalSenders"] = new Dictionary<string, string> { ["metered"] = metered };
    Check("the choice with only a metered receiver is refused", Refusal(paid) == NoReceiver);
    var both = Selection(true);
    both["personalSenders"] = new Dictionary<string, string> { ["subscription"] = receiver, ["metered"] = metered };
    Check("the choice with a second receiver is refused", Refusal(both) == NoReceiver);
    var other = Selection(true);
    other["personalSenders"] = new Dictionary<string, string>
        { ["subscription"] = Save("senders/subscription/native-receiver.json", new { qualificationMode = "another" }) };
    Check("the choice with a receiver that renews no sign-in is refused", Refusal(other) == NoReceiver);
    Save("senders/subscription/native-receiver.json", new { qualificationMode = Catalogue });
    Check("a choice added after the selection was pinned is refused",
        Refusal(Selection(true), pin: Digest(Selection(chosen: false))) ==
        "Engineering selection input does not match its approved SHA-256.");

    var before = Closed(chosenService);
    Check("a switch to Build keeps the choice", MacLocalInstallation.PersonalBuildTransitionAllowed(before, Build(before)));
    var added = Build(Closed(unset));
    added[Variable] = "enabled";
    Check("a switch to Build cannot turn the download on",
        !MacLocalInstallation.PersonalBuildTransitionAllowed(Closed(unset), added));
    var removed = Build(before);
    removed.Remove(Variable);
    Check("a switch to Build cannot turn the download off", before.ContainsKey(Variable) &&
        !MacLocalInstallation.PersonalBuildTransitionAllowed(before, removed));
}
finally
{
    if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
}
Console.WriteLine($"Installed Worker revocation download: {passed} passed, {failed} failed, 0 skipped.");
return failed == 0 ? 0 : 1;

// The Worker's environment exactly as macOS would read it from the service file.
Dictionary<string, string> Service(Dictionary<string, object?> selection, string? pin = null)
{
    var written = Save("selection.json", selection);
    var installation = new MacLocalInstallation(root, "/Applications/Confluxor", 501, "fixture");
    var settings = Call("ReadEngineeringSettings", installation,
        [Path.Combine(engineering, "selection.json"), pin ?? written, deployment, null]);
    var environment = (Dictionary<string, string>)Call("WorkerEnvironment", null, [settings]);
    var service = XDocument.Parse(MacLocalInstallation.BuildLaunchAgent(root, "org.confluxor.local.named.fixture.management",
        ["/Applications/Confluxor/Confluxor.Worker", "manage"], environment).ToString());
    return service.Root!.Element("dict")!.Elements("key").Single(key => key.Value == "EnvironmentVariables")
        .ElementsAfterSelf().First().Elements("key").ToDictionary(key => key.Value, key => key.ElementsAfterSelf().First().Value);
}

static object Call(string name, object? target, object?[] arguments)
{
    var method = typeof(MacLocalInstallation).GetMethod(name,
        BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance) ?? throw new MissingMethodException(name);
    try { return method.Invoke(target, arguments)!; }
    catch (TargetInvocationException error) when (error.InnerException is not null)
    {
        ExceptionDispatchInfo.Capture(error.InnerException).Throw();
        throw;
    }
}

static bool ChecksLists(Dictionary<string, string> service)
{
    using var handler = (SocketsHttpHandler)ChatGptOAuthTransport.Configure(service.GetValueOrDefault,
        (_, _) => throw new InvalidOperationException("No list may be read before a connection."))(ChatGptRegistration.TokenEndpoint);
    return handler.SslOptions.RemoteCertificateValidationCallback is not null;
}

static Dictionary<string, string> Closed(Dictionary<string, string>? service) => new(service ?? [])
{
    ["CONFLUXOR_MANAGEMENT_LOCAL_IDENTITY_MODE"] = "account",
    ["CONFLUXOR_MANAGEMENT_LOCAL_ENGINEERING_PRE_SUBMIT"] = "enabled",
    ["CONFLUXOR_MANAGEMENT_PUBLICATION"] = "disabled"
};

static Dictionary<string, string> Build(Dictionary<string, string> closed)
{
    var next = new Dictionary<string, string>(closed) { ["CONFLUXOR_MANAGEMENT_LOCAL_BUILD_FILE"] = "/engineering/build.json" };
    next.Remove("CONFLUXOR_MANAGEMENT_LOCAL_ENGINEERING_PRE_SUBMIT");
    return next;
}

string? Refusal(Dictionary<string, object?> selection, string? pin = null)
{
    try { Service(selection, pin); return null; }
    catch (Exception error) when (error.GetType().Name == "LocalSetupException") { return error.Message; }
    catch (MissingMethodException) { return null; }
}

Dictionary<string, string>? Try(Func<Dictionary<string, string>> service)
{
    try { return service(); }
    catch (Exception error) when (error is MissingMethodException || error.GetType().Name == "LocalSetupException")
    {
        Console.WriteLine($"     {error.GetType().Name}: {error.Message}");
        return null;
    }
}

string Save(string name, object value)
{
    var path = Path.Combine(engineering, name);
    File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(value));
    File.SetUnixFileMode(path, Private);
    return Digest(value);
}

static string Digest(object value) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

static bool OAuth(string key) => key.StartsWith("CONFLUXOR_CHATGPT_", StringComparison.Ordinal);

static bool Same(Dictionary<string, string> left, Dictionary<string, string>? right) => right is not null &&
    left.OrderBy(pair => pair.Key, StringComparer.Ordinal).SequenceEqual(right.OrderBy(pair => pair.Key, StringComparer.Ordinal));

void Check(string name, bool ok)
{
    if (ok) passed++; else failed++;
    Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
}
