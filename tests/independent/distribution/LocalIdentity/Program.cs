using System.Security.Cryptography;
using System.Text;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Management;

if (OperatingSystem.IsWindows()) return 77;
if (args is ["--installed-console"])
{
    if (!OperatingSystem.IsMacOS()) return 77;
    const string origin = "https://127.0.0.1:8443";
    var installed = PosixPrivateStorage.InstalledConsoleRoot;
    try
    {
        // The installed public HTML must remain ineligible for the ordinary
        // deployment-file/credential reader on the admin-writable Mac layout.
        using var _ = PosixPrivateStorage.OpenDeploymentFile(Path.Combine(installed, "index.html"));
        throw new InvalidOperationException("The native asset exception leaked into the ordinary deployment boundary.");
    }
    catch (IOException) { }
    _ = new ConsolePortal(installed, null, origin, null);
    try
    {
        using var _ = PosixPrivateStorage.OpenInstalledConsoleAsset("/Applications/Confluxor/host/ConfluxorHost");
        throw new InvalidOperationException("The public asset exception escaped the console subtree.");
    }
    catch (IOException) { }
    Console.WriteLine("PASS installed Mac console loads while ordinary deployment and out-of-subtree reads remain denied");
    return 0;
}
var directory = Directory.CreateTempSubdirectory("identity-policy-");
var pin = Path.Combine(directory.FullName, "identity-public");
using var native = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var point = native.ExportParameters(false).Q;
var enrolled = Encoding.ASCII.GetBytes(Encode([4, ..point.X!, ..point.Y!]) + "\n");
using (var file = new FileStream(pin, new FileStreamOptions
{
    Mode = FileMode.CreateNew, Access = FileAccess.Write,
    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
}))
    file.Write(enrolled);

var principal = Guid.NewGuid();
var clock = new FixtureTime();
var store = new Journal();
var mode = "correct";
string? old = null;
var challenges = new HashSet<string>();
var identity = NewIdentity();
try
{
    var console = Directory.CreateDirectory(Path.Combine(directory.FullName, "console"));
    var assets = Directory.CreateDirectory(Path.Combine(console.FullName, "assets"));
    File.WriteAllText(Path.Combine(console.FullName, "index.html"), "<title>Fixture</title>");
    var logoPath = Path.Combine(assets.FullName, "symbol-dark-abcdefgh.svg");
    File.WriteAllText(logoPath, "<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
    _ = new ConsolePortal(console.FullName, null, "https://127.0.0.1:8443", null);
    File.Move(logoPath, Path.Combine(assets.FullName, "unexpected-abcdefgh.svg"));
    try
    {
        _ = new ConsolePortal(console.FullName, null, "https://127.0.0.1:8443", null);
        throw new Exception("Unexpected SVG accepted by the static console.");
    }
    catch (InvalidOperationException) { }
    Pass("the static console accepts the fingerprinted brand symbol and rejects unrelated SVG files");

    var malformed = enrolled.ToArray();
    malformed[0] = (byte)'!';
    try { _ = new LocalPersonalIdentity(principal, malformed, pin, Read, Proof, clock); }
    catch (InvalidDataException) { goto MalformedDenied; }
    throw new InvalidOperationException("Malformed enrollment accepted.");

MalformedDenied:
    mode = "substitute";
    Require(await Request("bootstrap") is null && store.Fence is null && store.Last == SecurityDecision.AuthenticationDenied,
        "An unapproved key enrolled or bypassed the refusal audit.");
    mode = "dismiss";
    Require(await Request("session") is null && store.Fence is null, "A dismissed prompt issued a session.");
    Pass("malformed enrollment, foreign key and dismissed prompt denied");

    mode = "correct";
    store.AcceptJournal = false;
    try { _ = await Request("bootstrap"); }
    catch (IOException) { goto JournalDenied; }
    throw new InvalidOperationException("Missing audit acknowledgement accepted.");
JournalDenied:
    Require(store.Fence == null, "Owner fence advanced before audit acknowledgement.");
    store.AcceptJournal = true;
    var standard = await Request("session") ?? throw new InvalidOperationException("No ordinary session.");
    Require(store.Fence?.Owner == principal && store.Fence.Revision == identity.Digest, "Enrollment did not bind the stable principal and key.");
    var bearer = Header(standard);
    Require(identity.Identity.Authorize(bearer, "workspace:read", ApiIdentityKind.User, CryptoEvidence.VerifiedClassical)?.PrincipalId == principal,
        "Ordinary bearer failed current verified authentication.");
    Require(identity.Identity.Authorize(bearer, "workspace:read", ApiIdentityKind.User, CryptoEvidence.Unverified) == null &&
        identity.Identity.Authorize(bearer, "workflow:run", ApiIdentityKind.User, CryptoEvidence.VerifiedClassical) == null &&
        identity.Identity.ReauthenticatedOwner(bearer, CryptoEvidence.VerifiedClassical, "installation:bootstrap") == null,
        "Ordinary session crossed the transport, workflow or owner boundary.");
    Pass("durable audited enrollment, stable principal and ordinary scope separation");

    mode = "replay";
    Require(await Request("bootstrap") is null, "Prior proof accepted on a new server challenge.");
    mode = "correct";
    var elevated = await Request("bootstrap") ?? throw new InvalidOperationException("No owner session.");
    var receipt = store.Fence!.Receipt;
    using (var active = OwnerRevocationActivation.HoldCurrent(identity.Identity))
    {
        Require(active.Receipt.Id == receipt, "Enrollment receipt diverged from durable owner fence.");
        Require(identity.Identity.ReauthenticatedOwner(Header(elevated), CryptoEvidence.VerifiedClassical, "installation:bootstrap", active.Allows)?.PrincipalId == principal,
            "Fresh bootstrap authority failed.");
        Require(identity.Identity.ReauthenticatedOwner(Header(elevated), CryptoEvidence.VerifiedClassical, "governance:exception", active.Allows) == null,
            "Bootstrap token accepted for unrelated exception.");
    }
    Pass("fresh proof, one-time challenge and purpose-specific owner authority");

    clock.Now += TimeSpan.FromSeconds(61);
    Require(identity.VerifyAccessToken(elevated.AccessToken) is null &&
        identity.Identity.ReauthenticatedOwner(Header(elevated), CryptoEvidence.VerifiedClassical, "installation:bootstrap") is null,
        "Expired owner authority retained.");
    Require(identity.EndSession(standard.AccessToken) && identity.VerifyAccessToken(standard.AccessToken) is null &&
        !identity.EndSession(standard.AccessToken), "Session withdrawal failed.");
    Pass("expiry and explicit session withdrawal");

    var ordinary = await Request("session") ?? throw new InvalidOperationException("No replacement session.");
    Require(NewIdentity().VerifyAccessToken(ordinary.AccessToken) is null, "Restart resurrected process-local session.");
    File.WriteAllText(pin, "replacement\n");
    Require(identity.VerifyAccessToken(ordinary.AccessToken) is null && await Request("session") is null,
        "Changed enrollment restored a session.");
    File.WriteAllBytes(pin, enrolled);
    store.AcceptFence = false;
    store.Fence = store.Fence! with { Receipt = Guid.NewGuid() };
    try { _ = await Request("session"); }
    catch (InvalidDataException) { goto StaleDenied; }
    throw new InvalidOperationException("Stale enrollment fence was bypassed.");

StaleDenied:
    Pass("restart, enrollment file tampering and unrelated durable fence denied");

    if (OperatingSystem.IsMacOS())
    {
        store.Fence = store.Fence! with { Receipt = receipt };
        store.AcceptFence = true;
        Require(await Request("withdraw") is { ExpiresIn: 0 } && identity.VerifyAccessToken(ordinary.AccessToken) is null &&
            store.Fence?.Receipt != receipt && File.ReadAllText(pin) == "withdrawn\n",
            "Local owner withdrawal did not persist the superseding fence.");
        File.WriteAllBytes(pin, enrolled);
        try { _ = await NewIdentity().AuthorizeAsync("session", store, store, CancellationToken.None); }
        catch (InvalidDataException) { goto Retired; }
        throw new InvalidOperationException("Restoring old public bytes revived the withdrawn identity.");
Retired:
        Pass("owner withdrawal supersedes activation and denies restoration of old enrollment");
    }
    return 0;
}
finally { directory.Delete(recursive: true); }

LocalPersonalIdentity NewIdentity() => new(principal, enrolled, pin, Read, Proof, clock);
byte[] Read() => File.ReadAllBytes(pin);
Task<LocalPersonalIdentity.Grant?> Request(string purpose) => identity.AuthorizeAsync(purpose, store, store, CancellationToken.None);
Task<string?> Proof(string purpose, string challenge, CancellationToken token)
{
    Require(challenges.Add(challenge), "Server reused a challenge.");
    if (mode == "replay") return Task.FromResult(old);
    if (mode == "dismiss") return Task.FromResult<string?>(null);
    var key = mode == "substitute" ? other : native;
    var signature = Encode(key.SignData(Encoding.ASCII.GetBytes(challenge), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    if (mode == "correct") old = signature;
    return Task.FromResult<string?>(signature);
}
static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
static string Header(LocalPersonalIdentity.Grant grant) => "Bearer " + grant.AccessToken;
static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
static void Pass(string description) => Console.WriteLine("PASS " + description);

sealed class FixtureTime : TimeProvider
{
    internal DateTimeOffset Now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => Now;
}

sealed class Journal : IOwnerBootstrapFenceStore, IGovernanceDecisionJournal
{
    internal bool AcceptJournal = true;
    internal bool AcceptFence = true;
    internal OwnerBootstrapFence? Fence;
    internal SecurityDecision Last;
    public Task<Guid?> CurrentOwnerFenceAsync(Guid owner, CancellationToken token) => Task.FromResult(Fence?.Receipt);
    public Task<bool> AdvanceOwnerFenceAsync(OwnerBootstrapFence fence, CancellationToken token)
    {
        if (!AcceptFence || Fence?.Receipt != fence.Previous && Fence?.Receipt != fence.Receipt)
            return Task.FromResult(false);
        Fence = fence;
        return Task.FromResult(true);
    }
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token)
    {
        if (!AcceptJournal) throw new IOException("Fixture journal refused.");
        Last = classification;
        return Task.CompletedTask;
    }
}
