using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;

namespace Confluxor.Worker.Management;

/// <summary>Short-lived personal sessions bound to an enrolled local installation.</summary>
internal sealed class LocalPersonalIdentity : IApiIssuerAdapter, IApiIdentityLinks
{
    private const string NormalResource = "confluxor:local:management";
    private const string OwnerResource = "confluxor:local:owner";
    private const string NormalClient = "confluxor-local";
    private const string OwnerClient = "confluxor-local-owner";
    private const string UserPresenceContext = "confluxor:macos:protected-user-presence";
    private const string AccountContext = "confluxor:macos:protected-local-account";
    internal const string AccountCredentialFile = ".confluxor-account-proof";
    private const string Withdrawn = "withdrawn\n";
    private const int MaximumSessions = 64;
    private static readonly TimeSpan NormalLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan OwnerLifetime = TimeSpan.FromSeconds(60);
    private static readonly ImmutableArray<string> SessionScopes =
        ["identity:read", "workspace:read", "workspace:join", "workspace:admin", "question:read"];
    private static readonly ImmutableArray<string> EngineeringScopes = SessionScopes.Add("workflow:run").Add("question:answer");
    private readonly object sessionsLock = new();
    private readonly Dictionary<string, Session> sessions = new(StringComparer.Ordinal);
    private readonly Guid principal;
    private readonly byte[] enrollment;
    private readonly ECParameters? publicKey;
    private readonly Func<byte[]> readEnrollment;
    private readonly Func<string, string, CancellationToken, Task<string?>>? sign;
    private readonly string authenticationContext;
    private readonly TimeProvider clock;
    private bool withdrawn;

    private sealed record Session(VerifiedApiToken Claims, long Started, TimeSpan Lifetime);
    internal sealed record Grant(string AccessToken, int ExpiresIn);

    internal LocalPersonalIdentity(Guid principal, byte[] enrollment, string declaration, Func<byte[]> readEnrollment,
        Func<string, string, CancellationToken, Task<string?>>? sign, TimeProvider clock)
    {
        if (principal == Guid.Empty) throw new InvalidDataException("Local identity requires a stable installation principal.");
        this.principal = principal;
        this.enrollment = enrollment.ToArray();
        this.readEnrollment = readEnrollment;
        this.sign = sign;
        this.clock = clock;
        authenticationContext = sign is null ? AccountContext : UserPresenceContext;
        var serialized = Encoding.ASCII.GetString(enrollment);
        if (sign is null)
        {
            if (!ValidAccountProof(serialized))
                throw new InvalidDataException("A protected local account credential is required.");
        }
        else
        {
            if (!serialized.EndsWith('\n') || !Decode(serialized[..^1], 65, out var point) || point[0] != 4)
                throw new InvalidDataException("A current enrolled native public key is required.");
            publicKey = new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = point[1..33], Y = point[33..] } };
            using var validation = ECDsa.Create(publicKey.Value);
        }
        Issuer = $"https://127.0.0.1/confluxor-native/{principal:D}";
        Digest = Convert.ToHexStringLower(SHA256.HashData(enrollment));
        var boundary = new ScopedApiIdentity(this, new(NormalLifetime, CryptoRequirement.Classical, CryptoRequirement.Classical),
            clock, (token, actor) => actor == principal && token.SigningKeyId == Digest && Current());
        Identity = ManagementIdentity.CreateLocal(boundary, this, NormalResource,
            new(principal, Issuer, OwnerClient, OwnerResource, authenticationContext, (int)OwnerLifetime.TotalSeconds),
            declaration, OwnerDeclaration);
    }

    public string Issuer { get; }
    internal string Digest { get; }
    internal ManagementIdentity Identity { get; }
    internal Guid Principal => principal;
    internal bool AccountBacked => sign is null;

    [SupportedOSPlatform("macos")]
    internal static LocalPersonalIdentity Load(string directory, Guid principal, bool accountBacked = false)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.Arm64 || PosixPrivateStorage.User == 0)
            throw new InvalidDataException("Native identity requires the enrolled Apple Silicon desktop account.");
        using var parent = PosixPrivateStorage.OpenDirectory(directory);
        var name = accountBacked ? AccountCredentialFile : "identity-public";
        var declaration = Path.Combine(directory, name);
        if (accountBacked)
            return new(principal, Read(), declaration, Read, null, TimeProvider.System);

        var signer = PosixPrivateStorage.VerifyInstalledTool(Path.Combine(AppContext.BaseDirectory, "local-identity-signer"));
        return new(principal, Read(), declaration, Read, (purpose, challenge, token) =>
            AskSigner(signer, Path.Combine(directory, "identity-key"), purpose, challenge, token), TimeProvider.System);

        byte[] Read()
        {
            if (accountBacked)
            {
                var credential = new byte[65];
                try
                {
                    if (PostgreSqlMountedCredential.ReadListenerKey(declaration, credential) != 64)
                        throw new InvalidDataException("Invalid local account credential length.");
                    return credential[..64];
                }
                finally { CryptographicOperations.ZeroMemory(credential); }
            }

            using var folder = PosixPrivateStorage.OpenDirectory(directory);
            using var handle = PosixPrivateStorage.OpenReceipt(folder, name)
                ?? throw new InvalidDataException("Native owner enrollment is missing.");
            using var file = new FileStream(handle, FileAccess.Read);
            if (file.Length is < 1 or > 128) throw new InvalidDataException("Invalid native enrollment.");
            var bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            if (file.ReadByte() != -1) throw new InvalidDataException("Native enrollment changed during read.");
            return bytes;
        }
    }

    // A changed or withdrawn declaration takes effect before any existing session is accepted.
    internal bool Current()
    {
        lock (sessionsLock)
        {
            if (withdrawn) return false;
        }
        try
        {
            var current = readEnrollment();
            try { return CryptographicOperations.FixedTimeEquals(current, enrollment); }
            finally { if (AccountBacked) CryptographicOperations.ZeroMemory(current); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        { return false; }
    }

    private Func<VerifiedApiToken, Guid, bool> OwnerDeclaration(byte[] bytes)
    {
        if (bytes.AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(Withdrawn))) return (_, _) => false;
        if (!bytes.AsSpan().SequenceEqual(enrollment)) throw new InvalidDataException("Native owner declaration differs from enrollment.");
        return (token, actor) => actor == principal && token.Issuer == Issuer && token.SigningKeyId == Digest && Current();
    }

    public ApiIdentityLink? FindVerified(string issuer, string subject) =>
        issuer == Issuer && subject == principal.ToString("D") && Current() ? new(principal, ApiIdentityKind.User) : null;

    public bool IsVerifiedUser(Guid actor) => actor == principal && Current();

    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        if (!Decode(bearer, 32, out var token) || !Current()) return null;
        var key = HashToken(token);
        lock (sessionsLock)
        {
            return !withdrawn && sessions.TryGetValue(key, out var session) && CurrentSession(session) ? session.Claims : null;
        }
    }

    internal bool EndSession(string bearer)
    {
        if (!Decode(bearer, 32, out var token)) return false;
        var key = HashToken(token);
        lock (sessionsLock) return sessions.Remove(key, out var session) && CurrentSession(session);
    }

    private static string HashToken(byte[] token)
    {
        try { return Convert.ToHexString(SHA256.HashData(token)); }
        finally { CryptographicOperations.ZeroMemory(token); }
    }

    private bool CurrentSession(Session session) =>
        clock.GetUtcNow() < session.Claims.ExpiresAt && clock.GetElapsedTime(session.Started) < session.Lifetime;

    internal static bool IsPurpose(string? purpose) => purpose is "session" or "bootstrap" or "exception" or "withdraw";

    internal Task<Grant?> AuthorizeAsync(string purpose, IOwnerBootstrapFenceStore fence, IGovernanceDecisionJournal journal,
        CancellationToken token, bool engineeringEnabled = false) =>
        sign is not null && IsPurpose(purpose)
            ? AuthorizeCore(purpose, fence, journal, token, engineeringEnabled, () => VerifyPresence(purpose, token))
            : Task.FromResult<Grant?>(null);

    internal Task<Grant?> AuthorizeAccountAsync(string purpose, string? proof, IOwnerBootstrapFenceStore fence,
        IGovernanceDecisionJournal journal, CancellationToken token, bool engineeringEnabled = false, Func<string[]>? managedScopes = null) =>
        AccountBacked && purpose is "session" or "bootstrap"
            ? AuthorizeCore(purpose, fence, journal, token, engineeringEnabled, () => Task.FromResult(MatchesAccountProof(proof)), managedScopes)
            : Task.FromResult<Grant?>(null);

    internal bool MatchesAccountProof(string? proof)
    {
        if (!AccountBacked || !ValidAccountProof(proof))
            return false;
        var supplied = Encoding.ASCII.GetBytes(proof!);
        try { return CryptographicOperations.FixedTimeEquals(supplied, enrollment); }
        finally { CryptographicOperations.ZeroMemory(supplied); }
    }

    private static bool ValidAccountProof(string? proof) =>
        proof is { Length: 64 } && proof.All(char.IsAsciiHexDigitLower);

    private async Task<Grant?> AuthorizeCore(string purpose, IOwnerBootstrapFenceStore fence, IGovernanceDecisionJournal journal,
        CancellationToken token, bool engineeringEnabled, Func<Task<bool>> verify, Func<string[]>? managedScopes = null)
    {
        if (!Current()) return null;
        var request = Guid.NewGuid();
        if (!await verify() || !Current())
        {
            await Record(GovernanceOutcome.Denied, SecurityDecision.AuthenticationDenied);
            return null;
        }
        token.ThrowIfCancellationRequested();

        // Audit acknowledgement precedes issuing a session or changing the durable owner fence.
        await Record(GovernanceOutcome.Allowed, SecurityDecision.AuthorityAllowed);
        if (!Current()) return null;
        var previous = await fence.CurrentOwnerFenceAsync(principal, token);
        Guid receipt;
        if (previous is null)
        {
            // This profile can establish its first fence. Login never rotates or reactivates an existing owner.
            receipt = await OwnerRevocationActivation.Activate(Identity, InstallationGrantActivation.First, Digest, fence, token);
        }
        else
        {
            using var existing = OwnerRevocationActivation.HoldCurrent(Identity);
            if (existing.Receipt.Id != previous || existing.Receipt.Revision != Digest || !existing.Current())
                throw new InvalidDataException("Native enrollment differs from its acknowledged owner fence.");
            receipt = existing.Receipt.Id;
        }
        if (!Current()) return null;

        if (purpose == "withdraw")
        {
            await Withdraw(receipt, fence, token);
            await Record(GovernanceOutcome.Changed, SecurityDecision.AuthorityAllowed);
            return new("", 0);
        }

        var standard = purpose == "session";
        var lifetime = standard ? NormalLifetime : OwnerLifetime;
        var scopes = standard
            ? (engineeringEnabled ? EngineeringScopes : SessionScopes)
            : ImmutableArray.Create(purpose == "bootstrap" ? "installation:bootstrap" : "governance:exception");
        if (standard && engineeringEnabled && managedScopes is not null)
            scopes = scopes.AddRange(managedScopes());
        var bytes = RandomNumberGenerator.GetBytes(32);
        var bearer = Encode(bytes);
        var id = HashToken(bytes);
        var now = clock.GetUtcNow();
        var claims = new VerifiedApiToken(Issuer, principal.ToString("D"), standard ? NormalResource : OwnerResource,
            scopes, now, now, now + lifetime, CryptoEvidence.VerifiedClassical, Digest)
        {
            ClientId = standard ? NormalClient : OwnerClient,
            AuthenticationContext = authenticationContext,
            AuthenticatedAt = now,
        };
        lock (sessionsLock)
        {
            foreach (var expired in sessions.Where(pair => !CurrentSession(pair.Value)).Select(pair => pair.Key).ToArray())
                sessions.Remove(expired);
            if (withdrawn || sessions.Count >= MaximumSessions) return null;
            sessions.Add(id, new(claims, clock.GetTimestamp(), lifetime));
        }
        return new(bearer, (int)lifetime.TotalSeconds);

        Task Record(GovernanceOutcome outcome, SecurityDecision classification) => journal.RecordGovernanceDecisionAsync(
            new(GovernanceRule.WorkspaceAuthorization, outcome, request,
                outcome == GovernanceOutcome.Denied ? null : principal, PolicyDigest: Digest, Deployment: principal), classification, token);
    }

    private async Task<bool> VerifyPresence(string purpose, CancellationToken token)
    {
        var challenge = Encode(RandomNumberGenerator.GetBytes(32));
        var reply = await sign!(purpose, challenge, token);
        using var verifier = ECDsa.Create(publicKey!.Value);
        return reply is not null && Decode(reply, 64, out var signature) &&
            verifier.VerifyData(Encoding.ASCII.GetBytes(challenge), signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    private async Task Withdraw(Guid receipt, IOwnerBootstrapFenceStore fence, CancellationToken token)
    {
        if (!OperatingSystem.IsMacOS()) throw new InvalidOperationException("Withdrawal requires the installed native profile.");
        lock (sessionsLock)
        {
            withdrawn = true;
            sessions.Clear();
        }
        var declaration = Identity.OwnerRevocationFile!;
        using var directory = PosixPrivateStorage.OpenDirectory(Path.GetDirectoryName(declaration)!);
        var staged = declaration + "." + Guid.NewGuid().ToString("N");
        var bytes = Encoding.ASCII.GetBytes(Withdrawn);
        try
        {
            using (var output = new FileStream(staged, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            }))
            {
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            File.Move(staged, declaration, overwrite: true);
            PosixPrivateStorage.Sync(directory);
            await OwnerRevocationActivation.Activate(Identity, receipt.ToString("D"),
                Convert.ToHexStringLower(SHA256.HashData(bytes)), fence, token);
        }
        finally { File.Delete(staged); }
    }

    private static async Task<string?> AskSigner(string signer, string key, string purpose, string challenge, CancellationToken token)
    {
        var start = new ProcessStartInfo(signer)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        start.Environment.Clear();
        start.ArgumentList.Add("sign");
        start.ArgumentList.Add(key);
        start.ArgumentList.Add(purpose);
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Native signer unavailable.");
        try
        {
            var errors = child.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
            await child.StandardInput.WriteLineAsync(challenge.AsMemory(), token);
            child.StandardInput.Close();
            var output = new char[128];
            var length = await child.StandardOutput.ReadBlockAsync(output.AsMemory(), token);
            if (length == output.Length) return null;
            await child.WaitForExitAsync(token);
            await errors;
            return child.ExitCode == 0 && length > 1 && output[length - 1] == '\n' ? new(output, 0, length - 1) : null;
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
        }
    }

    private static string Encode(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool Decode(string text, int length, out byte[] bytes)
    {
        bytes = [];
        if (text.Length != (length * 8 + 5) / 6 || text.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_')))
            return false;
        bytes = Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/').PadRight((text.Length + 3) / 4 * 4, '='));
        return bytes.Length == length && Encode(bytes) == text;
    }
}
