using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Confluxor.Worker.Inference;

/// <summary>Version 1 of the short proof that the guard signs for the personal ChatGPT sender.
/// Format and duties: docs/implementation/personal-sender-proof-v1.md. The guard compiles this same file,
/// so it uses only the .NET base library. No installed route reads these proofs yet.</summary>
internal static class SenderProof
{
    internal const string Purpose = "confluxor-personal-sender-proof-v1";
    internal const int MaximumEnvelopeBytes = 4096;
    internal const int MaximumPayloadBytes = 2048;
    internal const long MaximumProofMs = 60_000;
    internal const long MaximumCallMs = 900_000;
    internal const long MaximumConfirmationAgeMs = 30L * 86_400_000;
    private const long MaximumSequence = 9_007_199_254_740_991; // Exact in every JSON reader.
    private const long MaximumUnixMs = 253_402_300_799_999; // End of year 9999, so differences cannot overflow.
    private const string P256 = "1.2.840.10045.3.1.7";

    internal enum Refusal
    {
        None, Disabled, Malformed, Signature, Binding, Duration, NotYetValid, Expired, OwnerConfirmation, Sequence, Call, Lapsed
    }

    // The declared order of these members is the signed byte order.
    internal sealed record Binding(Guid Deployment, string? Profile, string RouteSha256, string AccountSha256, string Model,
        string Destination, string GuardSha256, string SenderSha256, string TlsHelperSha256, string NetworkLimitSha256);
    internal sealed record Call(Guid Dispatch, string PermitSha256, long PermitDeadlineUnixMs);
    internal sealed record Payload(int Version, string Purpose, Binding Binding, long OwnerConfirmedUnixMs, long Sequence,
        long ObservedUnixMs, long ExpiresUnixMs, Call? Call);
    private sealed record Envelope(int Version, string Algorithm, byte[] Payload, byte[] Signature);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    internal static byte[] Encode(Payload payload) => JsonSerializer.SerializeToUtf8Bytes(payload, Json);

    /// <summary>For the guard only. Refuses values that no verifier would accept.</summary>
    internal static byte[] Sign(Payload payload, ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(key);
        // A confirmation may be newer than a shared ChatGPT check, but some moment must exist at which all rules hold.
        if (!WellFormed(payload) || !ValidDuration(payload) || payload.OwnerConfirmedUnixMs >= payload.ExpiresUnixMs ||
            payload.ObservedUnixMs - payload.OwnerConfirmedUnixMs > MaximumConfirmationAgeMs)
            throw new ArgumentException("The sender proof has invalid values.", nameof(payload));
        if (key.ExportParameters(false).Curve.Oid?.Value != P256)
            throw new ArgumentException("The sender proof needs a P-256 key.", nameof(key));
        var body = Encode(payload);
        return JsonSerializer.SerializeToUtf8Bytes(new Envelope(1, "ES256", body,
            key.SignData(body, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)), Json);
    }

    internal static bool ValidTrust(SenderProofTrust trust)
    {
        if (trust is not { PublicKey: not null, Binding: not null } || !WellFormed(trust.Binding) ||
            Convert.ToHexString(SHA256.HashData(trust.PublicKey)) != trust.PublicKeySha256)
            return false;
        try
        {
            using var key = Import(trust.PublicKey);
            return key.ExportParameters(false).Curve.Oid?.Value == P256 &&
                key.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(trust.PublicKey);
        }
        catch (Exception error) when (error is CryptographicException or PlatformNotSupportedException) { return false; }
    }

    /// <summary>Checks everything that depends only on the proof and the pinned trust. The time comes next, in <see cref="At"/>.</summary>
    internal static Refusal Open(ReadOnlySpan<byte> envelope, SenderProofTrust trust, out Payload? opened)
    {
        opened = null;
        if (!ValidTrust(trust)) return Refusal.Disabled;
        if (envelope.Length > MaximumEnvelopeBytes) return Refusal.Malformed;
        Payload? payload;
        try
        {
            if (JsonSerializer.Deserialize<Envelope>(envelope, Json) is not
                { Version: 1, Algorithm: "ES256", Signature.Length: 64, Payload.Length: > 0 and <= MaximumPayloadBytes } signed)
                return Refusal.Malformed;
            using (var key = Import(trust.PublicKey))
                if (!key.VerifyData(signed.Payload, signed.Signature, HashAlgorithmName.SHA256,
                        DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                    return Refusal.Signature;
            payload = JsonSerializer.Deserialize<Payload>(signed.Payload, Json);
            if (payload is null || !WellFormed(payload) || !Encode(payload).AsSpan().SequenceEqual(signed.Payload))
                return Refusal.Malformed;
        }
        catch (JsonException) { return Refusal.Malformed; }
        if (payload.Binding != trust.Binding) return Refusal.Binding;
        if (!ValidDuration(payload)) return Refusal.Duration;
        opened = payload;
        return Refusal.None;
    }

    internal static Refusal At(Payload payload, long now)
    {
        if (payload.ObservedUnixMs > now || payload.OwnerConfirmedUnixMs > now) return Refusal.NotYetValid;
        if (now >= payload.ExpiresUnixMs) return Refusal.Expired;
        return now - payload.OwnerConfirmedUnixMs > MaximumConfirmationAgeMs ? Refusal.OwnerConfirmation : Refusal.None;
    }

    /// <summary>The same proof may be read again. Anything else must be newer than the last accepted proof. Only the
    /// guard's durable sequence decides that: after a clock correction a newer proof can carry an earlier time.</summary>
    internal static bool Follows(Payload next, Payload previous) => next == previous || next.Sequence > previous.Sequence;

    internal static bool WellFormed(Call call) => call.Dispatch != Guid.Empty && Hash(call.PermitSha256) &&
        Time(call.PermitDeadlineUnixMs);

    private static bool WellFormed(Payload p) => p.Version == 1 && p.Purpose == Purpose && WellFormed(p.Binding) &&
        p.Sequence is >= 1 and <= MaximumSequence && Time(p.OwnerConfirmedUnixMs) && Time(p.ObservedUnixMs) &&
        Time(p.ExpiresUnixMs) && (p.Call is null || WellFormed(p.Call));

    private static bool WellFormed(Binding b) => b.Deployment != Guid.Empty &&
        (b.Profile is null || b.Profile.Length is >= 1 and <= 32 &&
            b.Profile.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-')) &&
        Hash(b.RouteSha256) && Hash(b.AccountSha256) && Hash(b.GuardSha256) && Hash(b.SenderSha256) &&
        Hash(b.TlsHelperSha256) && Hash(b.NetworkLimitSha256) &&
        b.Model is { Length: >= 1 and <= 128 } && b.Model.All(c => char.IsAsciiLetterOrDigit(c) || "-._:/".Contains(c)) &&
        b.Destination is { Length: <= 256 } && b.Destination.All(c => char.IsAsciiLetterOrDigit(c) || "-._~:/%".Contains(c)) &&
        Uri.TryCreate(b.Destination, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.AbsoluteUri == b.Destination;

    private static bool ValidDuration(Payload p) => p.ExpiresUnixMs > p.ObservedUnixMs &&
        p.ExpiresUnixMs - p.ObservedUnixMs <= MaximumProofMs &&
        (p.Call is null || p.ExpiresUnixMs <= p.Call.PermitDeadlineUnixMs);

    private static bool Hash(string value) => value is { Length: 64 } &&
        value.All(c => char.IsAsciiDigit(c) || c is >= 'A' and <= 'F');

    private static bool Time(long value) => value is > 0 and <= MaximumUnixMs;

    private static ECDsa Import(byte[] publicKey)
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(publicKey, out _);
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }
}

/// <summary>The guard's public key, its independently pinned digest and the facts that every proof must name.
/// All of it must come from installer-owned configuration.</summary>
internal sealed record SenderProofTrust(byte[] PublicKey, string PublicKeySha256, SenderProof.Binding Binding);

/// <summary>A time in Unix milliseconds and the running-time counter at that moment. Time read from it never goes back:
/// the counter covers a clock that is set back, and the clock covers Mac sleep, which the counter misses.</summary>
internal readonly record struct SenderProofMoment(long UnixMs, long Stamp)
{
    internal static SenderProofMoment Now(TimeProvider clock) =>
        new(clock.GetUtcNow().ToUnixTimeMilliseconds(), clock.GetTimestamp());

    /// <summary>The time now, and the moment to keep. It moves only when the clock is ahead of the counter, so that
    /// noticed sleep is never forgotten and rounding cannot add up.</summary>
    internal SenderProofMoment Read(TimeProvider clock, out long now)
    {
        var shown = Now(clock);
        now = UnixMs + (long)clock.GetElapsedTime(Stamp, shown.Stamp).TotalMilliseconds;
        if (shown.UnixMs <= now) return this;
        now = shown.UnixMs;
        return shown;
    }
}

/// <summary>Accepts general proofs, which allow a call to start. Without trust it is disabled and refuses everything.</summary>
internal sealed class SenderProofVerifier
{
    private readonly Lock gate = new();
    private readonly SenderProofTrust? trust;
    private readonly TimeProvider clock;
    private readonly List<SenderProofCall> running = [];
    // Never emptied, because any clock can be corrected. An entry is only a dispatch ID and lasts until a restart.
    private readonly HashSet<Guid> spent = [];
    private SenderProof.Payload? last;
    private SenderProofMoment accepted;
    private long now; // By the last accepted proof, or by the clock alone before the first one.
    private long highestExpired;

    internal SenderProofVerifier(SenderProofTrust? trust, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        // Own copy: the caller cannot change the pinned key afterwards.
        if (trust is { PublicKey: not null }) trust = trust with { PublicKey = [.. trust.PublicKey] };
        if (trust is not null && !SenderProof.ValidTrust(trust))
            throw new InvalidDataException("The sender proof trust configuration is invalid.");
        (this.trust, this.clock) = (trust, clock);
    }

    internal SenderProof.Refusal Verify(ReadOnlySpan<byte> envelope)
    {
        if (trust is null) return SenderProof.Refusal.Disabled;
        lock (gate)
        {
            Notice(); // First, so that even a refused proof does not hide sleep from the last accepted one.
            var refusal = SenderProof.Open(envelope, trust, out var proof);
            if (proof is null) return refusal;
            // A proof from the same ChatGPT check keeps running from its first acceptance. Another check uses
            // the clock as it is now, so a corrected clock does not block the route.
            var (moment, time) = (accepted, now);
            if (proof.ObservedUnixMs != last?.ObservedUnixMs)
            {
                moment = SenderProofMoment.Now(clock);
                time = moment.UnixMs;
            }
            var timing = SenderProof.At(proof, time);
            if (timing is SenderProof.Refusal.Expired or SenderProof.Refusal.OwnerConfirmation && proof.Call is null)
                highestExpired = Math.Max(highestExpired, proof.Sequence);
            if (timing != SenderProof.Refusal.None) return timing;
            if (proof.Call is not null) return SenderProof.Refusal.Call;
            if (last is not null && !SenderProof.Follows(proof, last)) return SenderProof.Refusal.Sequence;
            // Once a proof was seen expired, setting the clock back revives neither it nor an older one.
            if (proof.Sequence <= highestExpired) return SenderProof.Refusal.Expired;
            (last, accepted) = (proof, moment);
            return SenderProof.Refusal.None;
        }
    }

    /// <summary>Binds a starting call to the last accepted general proof. Returns null when that proof is no longer
    /// current, the permit is unusable, or the dispatch already started or was seen past its deadline here.</summary>
    internal SenderProofCall? StartCall(SenderProof.Call call)
    {
        if (trust is null || !SenderProof.WellFormed(call)) return null;
        lock (gate)
        {
            Notice();
            if (now >= call.PermitDeadlineUnixMs)
            {
                spent.Add(call.Dispatch);
                return null;
            }
            if (last is null || last.Sequence <= highestExpired || SenderProof.At(last, now) != SenderProof.Refusal.None ||
                call.PermitDeadlineUnixMs - now > SenderProof.MaximumCallMs || !spent.Add(call.Dispatch))
                return null;
            var started = new SenderProofCall(trust, clock, call, last, accepted, gate, Notice);
            running.Add(started);
            return started;
        }
    }

    // Under the gate. Whoever reads the time, the last accepted proof and every running call keep what it showed.
    private void Notice()
    {
        if (last is null) now = SenderProofMoment.Now(clock).UnixMs;
        else accepted = accepted.Read(clock, out now);
        running.RemoveAll(call => !call.StillCurrent(out _));
    }
}

/// <summary>Follows the proofs of one started call. Once its last good proof expires, the call can never be revived.
/// Only <see cref="SenderProofVerifier.StartCall"/> creates it.</summary>
internal sealed class SenderProofCall(SenderProofTrust trust, TimeProvider clock, SenderProof.Call call,
    SenderProof.Payload launch, SenderProofMoment start, Lock gate, Action notice)
{
    private SenderProof.Payload last = launch;
    private SenderProofMoment moment = start;

    internal SenderProof.Call Call => call;

    /// <summary>False from the moment that the call must stop.</summary>
    internal bool Current
    {
        get
        {
            lock (gate)
            {
                notice();
                return StillCurrent(out _);
            }
        }
    }

    /// <summary>Whether the call is current and its last good proof covers this much more time, or all the time up to the
    /// permit's deadline when that is sooner. A call that would end at once should not start.</summary>
    internal bool LastsFor(long milliseconds)
    {
        lock (gate)
        {
            notice();
            return StillCurrent(out var now) &&
                SenderProof.At(last, Math.Min(now + milliseconds, call.PermitDeadlineUnixMs) - 1) == SenderProof.Refusal.None;
        }
    }

    /// <summary>A refusal keeps the last good proof, so the call still ends when that proof expires.</summary>
    internal SenderProof.Refusal Renew(ReadOnlySpan<byte> envelope)
    {
        lock (gate)
        {
            notice();
            if (!StillCurrent(out var now)) return SenderProof.Refusal.Lapsed;
            var refusal = SenderProof.Open(envelope, trust, out var proof);
            if (proof is null) return refusal;
            if (SenderProof.At(proof, now) is not SenderProof.Refusal.None and var timing) return timing;
            if (proof.Call != call) return SenderProof.Refusal.Call;
            if (!SenderProof.Follows(proof, last)) return SenderProof.Refusal.Sequence;
            last = proof;
            return SenderProof.Refusal.None;
        }
    }

    // Under the gate. The time never goes back and only a current call takes a renewal, so an ended call stays ended.
    internal bool StillCurrent(out long now)
    {
        moment = moment.Read(clock, out now);
        return SenderProof.At(last, now) == SenderProof.Refusal.None && now < call.PermitDeadlineUnixMs;
    }
}
