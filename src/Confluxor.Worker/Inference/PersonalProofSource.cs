using System.Runtime.Versioning;

namespace Confluxor.Worker.Inference;

/// <summary>
/// The Worker's view of the personal ChatGPT route whose sender runs under its own account. Everything lasting comes from
/// the installer's public route, and everything current from the guard's latest general proof. Whoever asks the guard for
/// proofs passes them to <see cref="Accept"/>. Nothing in the product does that yet.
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

    /// <summary>Opens the route that an accepted Build names. It is current only while a proof is.</summary>
    internal QualifiedGateway Open(string stableRoute, Func<bool>? credentialEpoch, Func<TimeSpan, CancellationToken, Task<bool>>? renew = null,
        bool localRecoveryOnly = false)
    {
        if (route.StableRoute != stableRoute) throw Refused();
        return QualifiedGateway.FromPersonalCatalogue(route.Verified, clock, () => credentialEpoch?.Invoke() != false,
            () => Current() is { } proof ? (Time(proof.Facts.ObservedUnixMs), Time(proof.Facts.ExpiresUnixMs)) : null, renew, localRecoveryOnly,
            enrolledCertificate: route.EnrolledCertificateSha256,
            senderProof: () => Current()?.Envelope,
            authorityEnds: () => Current() is { } proof ? AuthorityEnds(proof.Facts) : null);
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
