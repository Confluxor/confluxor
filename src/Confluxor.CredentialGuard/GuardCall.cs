namespace Confluxor.CredentialGuard;

/// <summary>
/// How long one call may stay connected. It ends at the first of its proof's expiry, its permit's deadline or a
/// sign-out, and never comes back. Two clocks are used, because each has a gap: the wall clock can be set back, and the
/// elapsed-time counter stands still while a Mac sleeps. The call ends when either one says so.
/// </summary>
internal sealed class GuardCall
{
    internal static readonly TimeSpan MaximumProof = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(250);
    private readonly Lock gate = new();
    private readonly CancellationTokenSource ended = new(); // Never disposed: a sign-out may still be using it.
    private readonly TimeProvider clock;
    private readonly long opened;
    private readonly TimeSpan longest;
    private DateTimeOffset until;
    private TimeSpan elapsedLimit;
    private bool started, over;

    internal GuardPermit Permit { get; }
    internal CancellationToken Ended { get; }

    internal GuardCall(GuardPermit permit, TimeProvider clock)
    {
        Permit = permit;
        this.clock = clock;
        opened = clock.GetTimestamp();
        longest = permit.Deadline - clock.GetUtcNow();
        if (longest > GuardPermit.MaximumCall) longest = GuardPermit.MaximumCall; // The clock may have been set back since the announcement.
        Ended = ended.Token;
    }

    internal bool Current { get { lock (gate) return started && StillCurrent(clock.GetUtcNow()); } }

    /// <summary>Accepts a proof that is valid until the given time. The first one starts the call.</summary>
    internal bool Extend(DateTimeOffset proofExpires)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            if (over || started && !StillCurrent(now) || proofExpires <= now || proofExpires - now > MaximumProof) return false;
            var end = proofExpires < Permit.Deadline ? proofExpires : Permit.Deadline;
            var limit = clock.GetElapsedTime(opened) + (end - now);
            if (limit > longest) limit = longest;
            if (end > until) until = end;
            if (limit > elapsedLimit) elapsedLimit = limit;
            started = true;
            return StillCurrent(now);
        }
    }

    internal void End()
    {
        lock (gate) over = true;
        ended.Cancel();
    }

    /// <summary>Returns when the call must stop.</summary>
    internal async Task WatchAsync(CancellationToken token)
    {
        while (Current) await Task.Delay(Look, token);
        End();
    }

    // The first look that finds the call over ends it for good, so a clock that is set back cannot revive it.
    private bool StillCurrent(DateTimeOffset now)
    {
        if (now >= until || clock.GetElapsedTime(opened) >= elapsedLimit) over = true;
        return !over;
    }
}
