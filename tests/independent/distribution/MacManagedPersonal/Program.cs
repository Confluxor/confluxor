using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Worker.Management;

var parent = args is [var supplied] ? supplied : Path.GetTempPath();
if (args.Length > 1 || !Path.IsPathFullyQualified(parent) || !Directory.Exists(parent) || !OperatingSystem.IsMacOS())
    throw new ArgumentException("Use an existing private macOS test directory.");

var grantedProfile = new Dictionary<string, string>
{
    ["LOCAL_ENGINEERING"] = "enabled",
    ["LOCAL_ENGINEERING_CATALOG_SHA256"] = new string('a', 64),
    ["ADMISSION"] = "enabled",
    ["DISPATCH"] = "enabled",
    ["PUBLICATION"] = "enabled",
    ["INSTALLATION_GRANTS_FILE"] = "grants.json",
    ["GITHUB_PUBLICATION_FILE"] = "publisher.json",
    ["REMOTE_SOURCE_POLICY_DIR"] = "sources",
    ["WORK_SOURCES"] = "[]"
};
Reject("the historical local opt-in still refuses managed effects", () => Read());
grantedProfile["LOCAL_ENGINEERING_MANAGED"] = "enabled";
Check("explicit opt-in composes managed source and draft policies", Read() is { Managed: true, AllowLocalApply: false });
Reject("managed personal mode cannot replace an external identity", () => Read(native: false));
Reject("managed personal mode cannot run with diagnostics", () => Read(diagnostics: "enabled"));
grantedProfile["GITHUB_TRIGGER_FILE"] = "hook.json";
Reject("the private personal service still refuses public webhook setup", () => Read());
grantedProfile.Remove("GITHUB_TRIGGER_FILE");
grantedProfile.Remove("GITHUB_PUBLICATION_FILE");
Reject("publication still requires the deployed publisher policy", () => Read());
grantedProfile["PUBLICATION"] = "disabled";
grantedProfile.Remove("INSTALLATION_GRANTS_FILE");
Reject("managed startup requires an explicit installation grant declaration", () => Read());

var scratch = Path.Combine(parent, "managed-personal-" + Guid.NewGuid().ToString("N"));
const UnixFileMode privateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
Directory.CreateDirectory(scratch, privateFile | UnixFileMode.UserExecute);
var installation = Guid.NewGuid();
var other = Guid.NewGuid();
var proof = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
var declaration = Path.Combine(scratch, LocalPersonalIdentity.AccountCredentialFile);
File.WriteAllText(declaration, proof);
File.SetUnixFileMode(declaration, privateFile);
var grants = Path.Combine(scratch, "grants.json");
var data = JsonSerializer.SerializeToUtf8Bytes(new
{
    Version = 1,
    Deployment = installation,
    Grants = new[]
    {
        new { Principal = installation, Operation = "installation.finance.read" },
        new { Principal = other, Operation = "installation.providers.read" }
    }
}, new JsonSerializerOptions(JsonSerializerDefaults.Web));
File.WriteAllBytes(grants, data);
File.SetUnixFileMode(grants, privateFile);
var revision = Convert.ToHexStringLower(SHA256.HashData(data));
InstallationGrantActivation.Activate(grants, installation, InstallationGrantActivation.First, revision);
string[] Scopes() => InstallationManagementApi.PersonalManagedScopes(grants, installation, installation);
Check("only the current installation owner's activated grants are mapped", Scopes().SequenceEqual(["platform:finance:read"]));

var identity = LocalPersonalIdentity.Load(scratch, installation, accountBacked: true);
var store = new Journal();
var denied = await identity.AuthorizeAccountAsync("session", null, store, store, CancellationToken.None,
    engineeringEnabled: true, managedScopes: Scopes);
Check("managed grants cannot bypass the local account proof", denied is null);
var bootstrap = await identity.AuthorizeAccountAsync("bootstrap", proof, store, store, CancellationToken.None,
    engineeringEnabled: true, managedScopes: Scopes);
Check("bootstrap does not acquire the managed scope", !Has(bootstrap, "platform:finance:read"));
var session = await identity.AuthorizeAccountAsync("session", proof, store, store, CancellationToken.None,
    engineeringEnabled: true, managedScopes: Scopes);
Check("the enrolled owner's session can read its approved finance view", Has(session, "platform:finance:read"));
Check("the owner cannot inherit another principal's grants or mutate funding from a read grant",
    !Has(session, "platform:providers:read") && !Has(session, "platform:finance:manage"));
Check("installation grants cannot mint exception or publication authority",
    !Has(session, "governance:exception") && !Has(session, "workflow:approve-publication"));
File.WriteAllText(grants, "{\"version\":1,\"deployment\":\"" + installation.ToString("D") + "\",\"grants\":[]}");
Reject("a substituted declaration without matching activation cannot supply scopes", () => Scopes());
File.Delete(declaration);
Check("withdrawing the account proof invalidates the existing managed bearer", !Has(session, "platform:finance:read"));

LocalPersonalEngineering? Read(bool native = true, string? diagnostics = null)
{
    string? Env(string key) => grantedProfile.GetValueOrDefault(key.Replace("CONFLUXOR_MANAGEMENT_", "", StringComparison.Ordinal));
    return LocalPersonalEngineering.Read(native, diagnostics, Env, ManagementOperationalConfiguration.Read(Env),
        "personal-and-shared", true, "catalog.json");
}

bool Has(LocalPersonalIdentity.Grant? grant, string scope) => grant is not null &&
    identity.Identity.Authorize("Bearer " + grant.AccessToken, scope, ApiIdentityKind.User, CryptoEvidence.VerifiedClassical) != null;

static void Reject(string name, Func<object?> action)
{
    try { _ = action(); }
    catch (Exception error) when (error is InvalidOperationException or InvalidDataException)
    {
        Check(name, true);
        return;
    }
    Check(name, false);
}

static void Check(string name, bool ok)
{
    if (!ok) throw new InvalidOperationException("Failed: " + name);
    Console.WriteLine("PASS " + name);
}

sealed class Journal : IOwnerBootstrapFenceStore, IGovernanceDecisionJournal
{
    private OwnerBootstrapFence? fence;
    public Task<Guid?> CurrentOwnerFenceAsync(Guid owner, CancellationToken token) => Task.FromResult(fence?.Receipt);
    public Task<bool> AdvanceOwnerFenceAsync(OwnerBootstrapFence value, CancellationToken token)
    {
        if (fence?.Receipt != value.Previous && fence?.Receipt != value.Receipt)
            return Task.FromResult(false);
        fence = value;
        return Task.FromResult(true);
    }

    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token) =>
        Task.CompletedTask;
}
