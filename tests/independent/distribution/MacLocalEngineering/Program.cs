using Confluxor.Worker.Management;

const string prefix = "CONFLUXOR_MANAGEMENT_";
var pin = new string('a', 64);
var count = 0;

Check("default startup has no engineering authority", () => Read() is null);
Check("diagnostics has no engineering authority", () => Read(admit: true, dispatch: true, diagnostics: "enabled") is null);
Denied("ordinary admission is closed without opt-in", () => Read(admit: true));
Denied("ordinary dispatch is closed without opt-in", () => Read(dispatch: true));
Denied("diagnostics cannot have an engineering catalog", () => Read(admit: true, dispatch: true, diagnostics: "enabled", catalog: "catalog.json"));
Denied("diagnostics cannot have an import source", () => Read(admit: true, dispatch: true, diagnostics: "enabled", setting: ("WORK_SOURCES", "github")));
Denied("native publication is closed", () => Read(publish: true));
Check("native can opt in with independent admission and dispatch controls", () =>
    Read(engineering: "enabled", catalog: "catalog.json", catalogPin: pin, projects: "personal-and-shared", policies: true,
        admit: true) is { AllowLocalApply: false } configured && configured.CatalogDigest == pin);
Check("guarded apply is separately selected", () =>
    Read(engineering: "enabled", catalog: "catalog.json", catalogPin: pin, projects: "personal-and-shared", policies: true,
        admit: true, dispatch: true, apply: "enabled") is { AllowLocalApply: true });
Denied("opt-in cannot select hosted publication", () => Configured(publish: true));
Denied("opt-in cannot select a hosted publication catalog", () => Configured(setting: ("GITHUB_PUBLICATION_FILE", "publisher.json")));
Denied("opt-in cannot select a remote source policy", () => Configured(setting: ("REMOTE_SOURCE_POLICY_DIR", "remote")));
Denied("opt-in does not apply to a managed issuer", () => Configured(native: false));
Denied("diagnostics and engineering are exclusive", () => Configured(diagnostics: "enabled"));
Denied("catalog pin is mandatory", () => Read(engineering: "enabled", catalog: "catalog.json",
    projects: "personal-and-shared", policies: true));
Denied("project profile policies are mandatory", () => Read(engineering: "enabled", catalog: "catalog.json",
    catalogPin: pin, projects: "personal-and-shared"));
Denied("a guard flag alone is invalid", () => Read(apply: "enabled"));
Denied("a personal gateway key requires an independent pin", () =>
    Configured(setting: ("ENGINEERING_GATEWAY_TRUST_KEY", "gateway-public.der")));
Denied("a personal gateway pin cannot select an absent key", () =>
    Configured(setting: ("LOCAL_ENGINEERING_GATEWAY_KEY_SHA256", pin)));
if (args is [var parent])
    await AccountSessionChecks.Run(parent, Check);
else if (args is [var nativeParent, "--native-listener"])
    AccountSessionChecks.VerifyNativeListener(nativeParent, Check);
else if (args.Length != 0)
    throw new ArgumentException("Supply one private scratch parent and optionally --native-listener.");
Console.WriteLine($"Native engineering composition: {count} passed, 0 failed, 0 skipped.");

LocalPersonalEngineering? Configured(bool native = true, bool publish = false, string? diagnostics = null,
    (string Key, string Value)? setting = null) =>
    Read(native, true, true, publish, diagnostics, "enabled", "catalog.json", pin, "personal-and-shared", true, setting: setting);

LocalPersonalEngineering? Read(bool native = true, bool admit = false, bool dispatch = false, bool publish = false,
    string? diagnostics = null, string? engineering = null, string? catalog = null, string? catalogPin = null,
    string? projects = null, bool policies = false, string? apply = null, (string Key, string Value)? setting = null)
{
    var values = new Dictionary<string, string?>
    {
        [prefix + "ADMISSION"] = admit ? "enabled" : "disabled",
        [prefix + "DISPATCH"] = dispatch ? "enabled" : "disabled",
        [prefix + "PUBLICATION"] = publish ? "enabled" : "disabled",
        [prefix + "LOCAL_ENGINEERING"] = engineering,
        [prefix + "LOCAL_ENGINEERING_CATALOG_SHA256"] = catalogPin,
        [prefix + "LOCAL_ENGINEERING_APPLY"] = apply,
    };
    if (setting is { } configured)
        values.Add(configured.Key == "ENGINEERING_GATEWAY_TRUST_KEY" ? "CONFLUXOR_" + configured.Key : prefix + configured.Key, configured.Value);
    string? Env(string key) => values.GetValueOrDefault(key);
    return LocalPersonalEngineering.Read(native, diagnostics, Env,
        ManagementOperationalConfiguration.Read(Env), projects, policies, catalog);
}

void Check(string name, Func<bool> predicate)
{
    if (!predicate()) throw new InvalidOperationException("Failed: " + name);
    count++;
    Console.WriteLine("PASS " + name);
}

void Denied(string name, Func<LocalPersonalEngineering?> request) => Check(name, () =>
{
    try { request(); }
    catch (InvalidOperationException) { return true; }
    return false;
});
