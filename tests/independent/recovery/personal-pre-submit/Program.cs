using Confluxor.Worker.Management;

const string Prefix = "CONFLUXOR_MANAGEMENT_";
var settings = new Dictionary<string, string>(StringComparer.Ordinal)
{
    ["LOCAL_ENGINEERING"] = "enabled",
    ["LOCAL_ENGINEERING_MANAGED"] = "enabled",
    ["LOCAL_ENGINEERING_PRE_SUBMIT"] = "enabled",
    ["LOCAL_ENGINEERING_CATALOG_SHA256"] = new('a', 64),
    ["ADMISSION"] = "disabled",
    ["DISPATCH"] = "disabled",
    ["PUBLICATION"] = "disabled",
    ["INSTALLATION_GRANTS_FILE"] = "grants",
    ["LOCAL_SOURCE_ARTIFACT_DIR"] = "artifacts",
    ["REMOTE_SOURCE_POLICY_DIR"] = "sources",
    ["GITHUB_PUBLICATION_FILE"] = "publication",
    ["LOCAL_PERSONAL_CATALOGUE_DIRECTORY"] = "receiver",
    ["LOCAL_PROVISIONING_FILE"] = "provisioning",
};

LocalPersonalEngineering? Read(bool native)
{
    string? Environment(string key) => key.StartsWith(Prefix, StringComparison.Ordinal)
        ? settings.GetValueOrDefault(key[Prefix.Length..]) : null;
    return LocalPersonalEngineering.Read(native, null, Environment,
        ManagementOperationalConfiguration.Read(Environment), "personal-and-shared", true, "catalog");
}

void Denied(bool native, string description)
{
    try { Read(native); }
    catch (InvalidOperationException) { return; }
    throw new InvalidOperationException(description);
}

if (Read(true) is not { Managed: true, PreSubmit: true, AllowLocalApply: false })
    throw new InvalidOperationException("The explicit pre-submit selection was refused.");
Denied(false, "Managed deployment accepted personal pre-submit.");
foreach (var name in new[] { "ADMISSION", "DISPATCH", "PUBLICATION", "LOCAL_ENGINEERING_APPLY",
    "LOCAL_BUILD_FILE", "LOCAL_BUILD_SHA256", "LOCAL_SOURCE_POLICY_DIR" })
{
    var previous = settings.GetValueOrDefault(name);
    settings[name] = "enabled";
    Denied(true, $"Pre-submit accepted {name}.");
    if (previous is null) settings.Remove(name);
    else settings[name] = previous;
}
foreach (var name in new[] { "REMOTE_SOURCE_POLICY_DIR", "GITHUB_PUBLICATION_FILE",
    "LOCAL_SOURCE_ARTIFACT_DIR", "LOCAL_PERSONAL_CATALOGUE_DIRECTORY", "LOCAL_PROVISIONING_FILE" })
{
    var previous = settings[name];
    settings.Remove(name);
    Denied(true, $"Pre-submit accepted missing {name}.");
    settings[name] = previous;
}

settings.Remove("LOCAL_ENGINEERING_PRE_SUBMIT");
if (Read(true) is not { Managed: true, PreSubmit: false })
    throw new InvalidOperationException("The existing personal profile no longer loads.");
Console.WriteLine("Passed 15 personal pre-submit configuration checks.");
