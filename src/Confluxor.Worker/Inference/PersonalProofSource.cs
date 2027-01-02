using System.Runtime.Versioning;

namespace Confluxor.Worker.Inference;

/// <summary>
/// The Worker's view of the personal ChatGPT route whose sender runs under its own account. Everything lasting comes from
/// the installer's public route, and everything current from the guard's latest general proof. Whoever asks the guard for
/// proofs passes them to <see cref="Accept"/>; that is <see cref="PersonalProofRenewal"/>.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class PersonalProofSource
{
    private readonly Lock gate = new();
    private readonly PersonalSenderRoute route;
    private readonly SenderProofTrust trust;
    private readonly TimeProvider clock;
    private readonly SenderProofVerifier proofs;
    private byte[]? last;

    internal PersonalProofSource(PersonalSenderRoute route, TimeProvider clock)
    {
        if (!route.Valid) throw Refused();
        (this.route, trust, this.clock) = (route, route.Trust, clock);
        proofs = new(trust, clock);
    }

    /// <summary>The one checker of this route. Whoever starts calls must use it too, or it would forget what this one saw.</summary>
    internal SenderProofVerifier Verifier => proofs;

    /// <summary>Takes a new general proof. A refused one leaves the last good proof in place.</summary>
    internal SenderProof.Refusal Accept(ReadOnlySpan<byte> envelope)
    {
        // The proof later travels in a request header, so spaces between lines or other characters are not allowed.
        foreach (var value in envelope)
            if (value is < (byte)' ' or > (byte)'~') return SenderProof.Refusal.Malformed;
        lock (gate)
        {
            var refusal = proofs.Verify(envelope);
            if (refusal == SenderProof.Refusal.None) last = envelope.ToArray();
            return refusal;
        }
    }

    /// <summary>When the last accepted general proof ends, or null when none is current. A call may start only on it.</summary>
    internal DateTimeOffset? LastExpiresUtc
    {
        get { lock (gate) return Current() is { } proof ? Time(proof.Facts.ExpiresUnixMs) : null; }
    }

    /// <summary>Whether the last accepted general proof is current and covers this much more time.</summary>
    internal bool LastsFor(TimeSpan duration) => LastExpiresUtc is { } ends && clock.GetUtcNow() + duration <= ends;

    /// <summary>When the owner last confirmed the app limit and "credits off", from the last accepted general proof. A
    /// call may only start while its whole length fits before this confirmation ends.</summary>
    internal DateTimeOffset? LastConfirmedUtc
    {
        get { lock (gate) return Current() is { } proof ? Time(proof.Facts.OwnerConfirmedUnixMs) : null; }
    }

    /// <summary>Opens the route that an accepted Build names. It is current only while a proof is.</summary>
    internal QualifiedGateway Open(string stableRoute, Func<bool>? credentialEpoch, Func<TimeSpan, CancellationToken, Task<bool>>? renew = null,
        bool localRecoveryOnly = false,
        Func<SenderProof.Call, Func<bool>, CancellationToken, Task<PersonalCallAuthority>>? callAuthority = null)
    {
        if (route.StableRoute != stableRoute) throw Refused();
        return QualifiedGateway.FromPersonalCatalogue(route.Verified, clock, () => credentialEpoch?.Invoke() != false,
            () => Current() is { } proof ? (Time(proof.Facts.ObservedUnixMs), Time(proof.Facts.ExpiresUnixMs)) : null, renew, localRecoveryOnly,
            enrolledCertificate: route.EnrolledCertificateSha256,
            senderProof: () => Current()?.Envelope,
            authorityEnds: () => Current() is { } proof ? AuthorityEnds(proof.Facts) : null,
            callAuthority: callAuthority is null ? null : (call, current, token) => callAuthority(call, current, token));
    }

    // The owner's confirmation or the sender's certificate, whichever ends first.
    private DateTimeOffset AuthorityEnds(SenderProof.Payload facts)
    {
        var confirmation = Time(facts.OwnerConfirmedUnixMs + SenderProof.MaximumConfirmationAgeMs);
        return confirmation < route.ListenerEnds ? confirmation : route.ListenerEnds;
    }

    // Reading the same proof again is allowed. The verifier counts its time from the first reading, whatever the clock says.
    private (byte[] Envelope, SenderProof.Payload Facts)? Current()
    {
        lock (gate)
            return last is not null && route.ListenerCurrent(clock.GetUtcNow()) && proofs.Verify(last) == SenderProof.Refusal.None &&
                SenderProof.Open(last, trust, out var facts) == SenderProof.Refusal.None ? ([.. last], facts!) : null;
    }

    private static DateTimeOffset Time(long unixMs) => DateTimeOffset.FromUnixTimeMilliseconds(unixMs);
    private static InvalidDataException Refused() => new("The personal sender's installed route does not match this Build.");
}
