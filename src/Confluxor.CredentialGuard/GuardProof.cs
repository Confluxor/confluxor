using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Worker.Inference;

namespace Confluxor.CredentialGuard;

/// <summary>What the installer fixes for the proofs. The guard measures the files itself.</summary>
internal sealed record GuardProofSettings(Guid Deployment, string Provider, string Model, string RouteSha256, string Destination,
    string SenderDirectory, string TlsHelperFile, string NetworkLimitFile, string? Profile = null);

/// <summary>
/// Signs the short proof that the sender is still trustworthy, and lets calls out only while such a proof is valid. It
/// signs facts that it measured or that the installer fixed. A caller can only name a call that is already open.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class GuardProof
{
    private static readonly TimeSpan Life = TimeSpan.FromMilliseconds(SenderProof.MaximumProofMs);
    private static readonly TimeSpan ConfirmationLife = TimeSpan.FromMilliseconds(SenderProof.MaximumConfirmationAgeMs);

    private sealed record Continued(Guid Dispatch);
    private sealed record Files(string Guard, string Sender, string TlsHelper, string NetworkLimit);
    private sealed record Allowed(int SignIn, DateTimeOffset Expires, long Counter, TimeSpan Left);

    private readonly SemaphoreSlim turn = new(1); // One proof at a time, in the order of the requests.
    private readonly GuardProofSettings settings;
    private readonly string guardDirectory;
    private readonly GuardProofKey key;
    private readonly GuardSignIn signIn;
    private readonly GuardModelCheck check;
    private readonly Func<int, DateTimeOffset?> confirmed;
    private readonly TimeProvider clock;
    private (GuardObservation For, Files Files)? measured;
    private volatile Allowed? general;

    /// <summary>The way out that these proofs open.</summary>
    internal GuardExit Exit { get; }

    /// <param name="confirmed">When the owner confirmed the app limit and "credits off" for this sign-in, or null.</param>
    internal GuardProof(GuardProofSettings settings, string guardDirectory, GuardProofKey key, GuardSignIn signIn,
        Func<int, DateTimeOffset?> confirmed, TimeProvider clock, Func<HttpMessageHandler>? transport = null,
        Func<CancellationToken, Task<Socket>>? dial = null)
    {
        (this.settings, this.guardDirectory, this.key, this.signIn, this.confirmed, this.clock) =
            (settings, guardDirectory, key, signIn, confirmed, clock);
        check = new(signIn, settings.Model, clock, transport);
        Exit = new(Admit, clock, dial);
        // The verifier's own rules decide whether the settings can make a proof. The account comes later.
        var trust = new SenderProofTrust(key.PublicKey, Convert.ToHexString(SHA256.HashData(key.PublicKey)), Bind(Measure(), new('0', 64)));
        if (!GuardSession.Label(settings.Provider) || !SenderProof.ValidTrust(trust) ||
            new Uri(settings.Destination) is not { Host: GuardExit.Host, Port: GuardExit.Port })
            throw new InvalidDataException("The settings for the sender proof are invalid.");
    }

    /// <summary>
    /// Handles the Worker's "renew". Without details the proof allows calls to start. With a dispatch it continues that
    /// open call and starts none.
    /// </summary>
    internal async Task<GuardReply> RenewAsync(GuardRequest request, CancellationToken token)
    {
        GuardPermit? call = null;
        if (request.Details is { } details)
        {
            if (Named(details) is not { } dispatch) return GuardReply.Refused(GuardRefusal.InvalidRequest);
            if ((call = Exit.Find(dispatch)) is null) return GuardReply.Refused(GuardRefusal.NotPermitted);
        }
        await turn.WaitAsync(token);
        try
        {
            // Inside the turn, so that an older check never gets a higher number or replaces a later one.
            return await check.ObserveAsync(token) is { } seen && Sign(call, seen) is { } proof ? GuardReply.Done(JsonSerializer.SerializeToElement(new { proof }))
                : GuardReply.Refused(GuardRefusal.Unavailable);
        }
        finally { turn.Release(); }
    }

    private byte[]? Sign(GuardPermit? call, GuardObservation seen)
    {
        if (measured is not var (known, files) || known != seen) measured = (seen, files = Measure()); // Again for each new check.
        if (confirmed(seen.SignIn) is not { } confirmation || signIn.AccountBinding(seen.SignIn, settings.Provider, settings.Model) is not { } account)
            return null;

        var (now, observed) = (clock.GetUtcNow(), Whole(seen.At));
        if (confirmation > now || observed > now) return null; // The clock may have been set back since the check.
        var expires = Earlier(observed + Life, Whole(confirmation) + ConfirmationLife);
        if (call is not null) expires = Earlier(expires, call.Deadline);
        var left = Shorter(expires - now, Life - clock.GetElapsedTime(seen.Counter));
        if (left <= TimeSpan.Zero || call is not null && Exit.Find(call.Dispatch) is null) return null; // Before a number is used.
        var proof = key.Sign(new(1, SenderProof.Purpose, Bind(files, account), confirmation.ToUnixTimeMilliseconds(), key.Next(),
            observed.ToUnixTimeMilliseconds(), expires.ToUnixTimeMilliseconds(),
            call is null ? null : new(call.Dispatch, call.PermitSha256, call.Deadline.ToUnixTimeMilliseconds())));

        // The guard's own connection follows the proof, on both clocks. A sign-out in between has already ended the call.
        if (call is null) general = new(seen.SignIn, expires, clock.GetTimestamp(), left);
        else if (!Exit.Extend(call.Dispatch, now + left)) return null;
        return proof;
    }

    /// <summary>A call may start with the last general proof. Its token must last until the permit's deadline.</summary>
    private DateTimeOffset? Admit(GuardPermit permit)
    {
        if (general is not { } proof || !signIn.IsCurrent(proof.SignIn) || !signIn.Covers(permit.Deadline)) return null;
        var now = clock.GetUtcNow();
        var left = Shorter(proof.Expires - now, proof.Left - clock.GetElapsedTime(proof.Counter));
        return left > TimeSpan.Zero ? now + left : null;
    }

    private Files Measure() => new(GuardInstalledFiles.Folder(guardDirectory), GuardInstalledFiles.Folder(settings.SenderDirectory),
        GuardInstalledFiles.File(settings.TlsHelperFile), GuardInstalledFiles.File(settings.NetworkLimitFile));

    private SenderProof.Binding Bind(Files files, string account) => new(settings.Deployment, settings.Profile, settings.RouteSha256,
        account, settings.Model, settings.Destination, files.Guard, files.Sender, files.TlsHelper, files.NetworkLimit);

    private static Guid? Named(JsonElement details)
    {
        try { return details.Deserialize<Continued>(GuardMessages.Json) is { } read && read.Dispatch != Guid.Empty ? read.Dispatch : null; }
        catch (JsonException) { return null; }
    }

    // The proof has whole milliseconds.
    private static DateTimeOffset Whole(DateTimeOffset time) => DateTimeOffset.FromUnixTimeMilliseconds(time.ToUnixTimeMilliseconds());
    private static DateTimeOffset Earlier(DateTimeOffset first, DateTimeOffset second) => first < second ? first : second;
    private static TimeSpan Shorter(TimeSpan first, TimeSpan second) => first < second ? first : second;
}
