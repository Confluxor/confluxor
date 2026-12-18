using System.Text;
using System.Text.Json;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;

if (!OperatingSystem.IsMacOS() || PosixPrivateStorage.User == 0) return 2;
const UnixFileMode DirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
const UnixFileMode FileModePrivate = UnixFileMode.UserRead | UnixFileMode.UserWrite;
var parent = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".confluxor-local-profiles");
var name = "test-output-" + Guid.NewGuid().ToString("N")[..12];
var root = Directory.CreateDirectory(Path.Combine(parent, name), DirectoryMode);
try
{
    var profile = Directory.CreateDirectory(Path.Combine(root.FullName, "profile"), DirectoryMode).FullName;
    var engineering = Directory.CreateDirectory(Path.Combine(profile, "engineering"), DirectoryMode).FullName;
    var senders = Directory.CreateDirectory(Path.Combine(engineering, "senders"), DirectoryMode).FullName;
    var receiver = Directory.CreateDirectory(Path.Combine(senders, "subscription"), DirectoryMode).FullName;
    var grant = Directory.CreateDirectory(Path.Combine(profile, "chatgpt-registration"), DirectoryMode).FullName;
    var ledger = Directory.CreateDirectory(Path.Combine(profile, "ledger"), DirectoryMode).FullName;
    var installation = new PersonalSenderInstallation(Guid.NewGuid(), name);
    Store(Path.Combine(root.FullName, "installation"), Encoding.UTF8.GetBytes($"named-v1:{name}:{installation.Deployment:D}\n"));
    var route = new NativeInferenceRoute("fixture-provider", NativeInferenceRoute.ChatGpt, "fixture-model", "registered-oauth", 4096, 1024, 30);
    var session = new ChatGptRegistration.Session(route.Id, route.Model, "fixture-host", "fixture-issued-client",
        "fixture-subject", "fixture-access", "fixture-refresh", DateTimeOffset.UtcNow.AddMinutes(10),
        ["offline_access", "resource.invoke", "chatgpt.tokens.use.direct"]);
    Store(Path.Combine(grant, "host.json"), JsonSerializer.SerializeToUtf8Bytes(session.HostId));
    Store(Path.Combine(grant, route.CredentialVariable + ".json"), JsonSerializer.SerializeToUtf8Bytes(session, QualifiedGateway.Json));
    Store(Path.Combine(grant, ".registration.lock"), []);
    using var ledgerHandle = PosixPrivateStorage.OpenDirectory(ledger);
    using var claim = PosixPrivateStorage.CreateExclusiveDirectory(ledgerHandle, "original.inference-permit");
    var config = new DedicatedProviderSender.Configuration(1, PosixPrivateStorage.User, PosixPrivateStorage.User,
        route, new string('A', 64), 4096, null, "fixture-price-v1", null, null,
        SubscriptionGrantBindingSha256: SenderSubscriptionActivation.Binding(session),
        PermitLedgerDirectory: ledger, PermitLedgerIdentity: PosixPrivateStorage.Identity(ledgerHandle), RequireCommittedHandoff: true)
    { PersonalInstallation = installation };
    var bytes = JsonSerializer.SerializeToUtf8Bytes(config, QualifiedGateway.Json);
    var pin = DedicatedProviderSender.Digest(bytes);
    var path = Path.Combine(receiver, "configuration.json");
    Store(path, bytes);
    RequireRefused(1025, pin, "refuses a raise");
    RequireRefused(1024, pin, "refuses an unchanged initial limit");
    var narrowed = SenderSubscriptionActivation.Activate(receiver, grant, pin, TimeProvider.System, 600);
    var changedBytes = File.ReadAllBytes(path);
    var changed = JsonSerializer.Deserialize<DedicatedProviderSender.Configuration>(changedBytes, QualifiedGateway.Json)!;
    if (narrowed == pin || changed != config with { Route = route with { OutputTokens = 600 },
        SubscriptionCredentialSha256 = changed.SubscriptionCredentialSha256 } ||
        !Directory.Exists(Path.Combine(ledger, "original.inference-permit")))
        throw new InvalidOperationException("Narrowing changed unrelated sender bindings or original claims.");
    Console.WriteLine("PASS reduced the personal route limit and retained the original claim");
    RequireRefused(700, narrowed, "refuses raising the narrowed limit");

    void RequireRefused(int tokens, string expected, string description)
    {
        var before = File.ReadAllBytes(path);
        try { SenderSubscriptionActivation.Activate(receiver, grant, expected, TimeProvider.System, tokens); }
        catch (InvalidDataException) when (before.SequenceEqual(File.ReadAllBytes(path)))
        {
            Console.WriteLine("PASS " + description);
            return;
        }
        throw new InvalidOperationException(description);
    }
}
finally { root.Delete(recursive: true); }
return 0;

static void Store(string path, byte[] bytes)
{
    using var file = new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write,
        UnixCreateMode = FileModePrivate });
    file.Write(bytes);
}
