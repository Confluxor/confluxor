using System.Net.Sockets;
using System.Runtime.Versioning;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Inference;

/// <summary>
/// Asks the guard for the proofs of one personal sender route: a new general proof before each call, and a new proof
/// for the same call while it runs. A proof is never extended, so a long call gets a new one before the last ends.
/// The numbers are the ones the guard and the Worker agreed: before a call the Worker asks when less than 40 seconds
/// are left, during a call it looks every second and asks when less than 30 seconds are left, and after a refusal it
/// waits 15 seconds, which is how often the guard asks ChatGPT. Nothing here decides whether a call may run: the
/// Build, the grant and the credential epoch stay in the Worker and in Core.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class PersonalProofRenewal(PersonalSenderRoute route, PersonalGuardProofs guard, PersonalGuardSignIn status,
    TimeProvider clock, Func<TimeSpan, CancellationToken, Task>? wait = null)
{
    /// <summary>How much of a general proof a call needs before it starts. A longer call gets new proofs while it runs.</summary>
    internal static readonly TimeSpan LaunchFloor = TimeSpan.FromSeconds(40);
    /// <summary>How much of a call proof must be left before the Worker asks for the next one.</summary>
    internal static readonly TimeSpan CallFloor = TimeSpan.FromSeconds(30);
    /// <summary>How often the Worker looks at the proofs of a running call.</summary>
    internal static readonly TimeSpan Look = TimeSpan.FromSeconds(1);
    /// <summary>How long the Worker waits before asking again after a refusal.</summary>
    internal static readonly TimeSpan AfterRefusal = TimeSpan.FromSeconds(15);
    /// <summary>One ask, then one more after a refusal: the guard needs a moment after a new sign-in.</summary>
    internal const int LaunchAsks = 2;

    /// <summary>The guard's own installed settings. The installer writes them and names them here; the route file holds
    /// no socket path and no account.</summary>
    internal const string ServiceFileVariable = "CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_SENDER_SERVICE_FILE";

    private readonly Func<TimeSpan, CancellationToken, Task> wait = wait ?? ((delay, token) => Task.Delay(delay, token));

    private readonly PersonalGuardSignIn signIn = status;

    internal SenderProofTrust Trust => route.Trust;

    /// <summary>
    /// The renewal of this route. The route file names the guard but not its socket or its accounts, so the Worker reads
    /// the guard's installed settings too. Both files have to describe one installation, one owner and one sender: a
    /// missing file or a difference is an installation error, not a pause, because asking another installation's guard
    /// would sign proofs about another route.
    /// </summary>
    internal static PersonalProofRenewal Connect(PersonalSenderRoute route, Func<string, string?> environment, TimeProvider clock,
        uint installer = 0)
    {
        if (!OperatingSystem.IsMacOS()) throw Invalid("The personal sender's guard settings are read on macOS only.");
        if (environment(ServiceFileVariable) is not { Length: > 0 } path)
            throw Invalid($"The personal sender route needs the guard's installed settings in {ServiceFileVariable}.");
        PersonalSenderService service;
        try { service = PersonalSenderService.Load(path, installer); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw Invalid($"The personal sender's guard settings in {path} are missing, unreadable or not installed by the installer.");
        }
        return From(route, service, clock, PosixPrivateStorage.User, path);
    }

    /// <summary>The renewal for settings that were read already, or the refusal that names what differs.</summary>
    internal static PersonalProofRenewal From(PersonalSenderRoute route, PersonalSenderService service, TimeProvider clock, uint user,
        string? source = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (Mismatch(service, route, user) is { } reason)
            throw Invalid("The guard's settings in " + (source ?? "the installed file") + " name another " + reason +
                " than the personal sender route.");
        return new(route, new PersonalGuardProofs(service.GuardSocket, service.GuardUserId),
            new PersonalGuardSignIn(new PersonalGuardClient(service), activationPending: false), clock);
    }

    /// <summary>Which part of the guard's settings differs from the route, or null when they describe one installation.
    /// The Worker runs as the owner, and the guard knows a caller by its account, so all four have to agree.</summary>
    internal static string? Mismatch(PersonalSenderService service, PersonalSenderRoute route, uint user)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(route);
        if (service.Deployment != route.Installation.Deployment) return "installation";
        if (service.Profile != route.Installation.Profile) return "profile";
        if (service.OwnerUserId != route.Sender.WorkerUid || user != service.OwnerUserId) return "owner account";
        if (service.SenderUserId != route.Sender.SenderUid) return "sender account";
        return null;
    }

    private static InvalidDataException Invalid(string message) => new(message);

    /// <summary>
    /// Makes the general proof last long enough to start a call of this length, and makes the whole call fit before the
    /// owner's confirmation ends. The 40 seconds are only about the proof: the confirmation is what bounds the call, so a
    /// Build pauses before the next call even while the current proof is still valid. Nothing is sent when this returns
    /// false; the work is kept and no cost is held.
    /// </summary>
    internal async Task<bool> EnsureLaunchWindowAsync(PersonalProofSource proofs, TimeSpan duration, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(proofs);
        var needed = duration < TimeSpan.FromMilliseconds(SenderProof.MaximumProofMs) ? duration : LaunchFloor;
        for (var ask = 0; ask < LaunchAsks; ask++)
        {
            token.ThrowIfCancellationRequested();
            if (Ready(proofs, needed, duration)) { Pause(null); return true; }
            if (ask > 0) await wait(AfterRefusal, token);
            try { proofs.Accept(await guard.RenewAsync(null, token)); }
            // The guard may refuse for a moment after a new sign-in. Anything else is not worth a second ask.
            catch (PersonalGuardProofRefusal refusal) when (refusal.Retryable) { }
            catch (PersonalGuardProofRefusal) { break; }
            catch (Exception error) when (error is IOException or SocketException or UnauthorizedAccessException) { break; }
        }
        if (Ready(proofs, needed, duration)) { Pause(null); return true; }
        // A pause has a reason, and the guard's own state is where it comes from.
        await ExplainAsync(duration, token);
        return false;
    }

    /// <summary>Why the Worker cannot start a call now, as far as the guard's own state says. Null when nothing is wrong.</summary>
    internal RenewalPending? Pending { get; private set; }

    /// <summary>
    /// Whether the owner has to be told now. The notice fires as soon as a pause begins, and once for that pause: the
    /// Build only retries within the stage's waiting time, so a late notice may leave the owner no time to confirm. The
    /// two shapes of one pause - the guard says `confirmation-needed`, or it still says `signed-in` while the whole call
    /// no longer fits before `confirmBy` - are the same pause, so the owner is told once. The guard's `revision` is not
    /// used for this: it also changes when the guard restarts or a request is opened.
    /// </summary>
    internal bool TakeNotice()
    {
        lock (noticed)
        {
            if (Pending is not { } pending || !noticed.Add(pending.Reason)) return false;
            return true;
        }
    }

    private readonly HashSet<string> noticed = [];

    // One pause, one notice. The pause ends only when the guard says signed-in and the whole call fits.
    private void Pause(RenewalPending? pending)
    {
        if (pending is null) lock (noticed) noticed.Clear();
        Pending = pending;
    }

    private bool Ready(PersonalProofSource proofs, TimeSpan needed, TimeSpan duration) =>
        proofs.LastsFor(needed) && ConfirmationCovers(proofs, duration);

    private bool ConfirmationCovers(PersonalProofSource proofs, TimeSpan duration) =>
        proofs.LastConfirmedUtc is { } confirmed &&
        clock.GetUtcNow() + duration <= confirmed.AddMilliseconds(SenderProof.MaximumConfirmationAgeMs);

    // The guard answers every renewal it will not explain with the same word, so the reason comes from the status the
    // portal shows. One reader for both: PersonalGuardSignIn.ReadAsync.
    private async Task ExplainAsync(TimeSpan duration, CancellationToken token)
    {
        ProviderSignInStatus status;
        try { status = await signIn.ReadAsync(token); }
        catch (Exception error) when (error is IOException or SocketException or UnauthorizedAccessException)
        {
            Pause(new(RenewalPending.Guard, null));
            return;
        }
        if (!status.Valid)
        {
            Pause(new(RenewalPending.Guard, null));
            return;
        }
        var pending = status.State switch
        {
            PersonalGuardProofs.Status.ConfirmationNeeded => new RenewalPending(RenewalPending.Confirmation, status.ConfirmByUtc),
            PersonalGuardProofs.Status.SignInNeeded or PersonalGuardProofs.Status.SignedOut or PersonalGuardProofs.Status.SigningOut =>
                new RenewalPending(RenewalPending.SignIn, status.ConfirmByUtc),
            // The confirmation still counts, but not for long enough: the owner has to confirm again before this call.
            PersonalGuardProofs.Status.SignedIn when status.ConfirmByUtc is { } until && clock.GetUtcNow() + duration > until =>
                new RenewalPending(RenewalPending.Confirmation, until),
            _ => new RenewalPending(RenewalPending.Guard, status.ConfirmByUtc)
        };
        if (Pending?.Reason != pending.Reason)
            Console.Error.WriteLine(FormattableString.Invariant($"Personal proof renewal: {pending.Reason}") +
                (pending.ConfirmsUntil is { } until ? FormattableString.Invariant($" until={until:O}") : ""));
        Pause(pending);
    }

    /// <summary>
    /// Announces one call to the guard, then follows it while it runs. A refusal means that the sender cannot open the
    /// call, so nothing was sent and the Build waits. The caller owns the answer.
    /// </summary>
    internal async Task<PersonalCallAuthority> OpenCallAsync(PersonalProofSource proofs, SenderProof.Call call, Func<bool> current,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(proofs);
        ArgumentNullException.ThrowIfNull(current);
        await guard.AnnounceAsync(call.Dispatch, call.PermitSha256,
            DateTimeOffset.FromUnixTimeMilliseconds(call.PermitDeadlineUnixMs), token);
        return new(this, proofs, call, current, clock);
    }

    /// <summary>The end of a call proof, when it names this call and has not ended. Otherwise null, and the call keeps
    /// the proof it has.</summary>
    internal DateTimeOffset? ReadCallProof(ReadOnlySpan<byte> envelope, SenderProof.Call call, DateTimeOffset now)
    {
        if (SenderProof.Open(envelope, Trust, out var facts) != SenderProof.Refusal.None || facts is not { Call: { } named } ||
            named != call || SenderProof.At(facts, now.ToUnixTimeMilliseconds()) != SenderProof.Refusal.None)
            return null;
        return DateTimeOffset.FromUnixTimeMilliseconds(facts.ExpiresUnixMs);
    }

    /// <summary>One ask of the guard. The owner of the call decides what a refusal means for the call.</summary>
    internal Task<byte[]> AskAsync(Guid? dispatch, CancellationToken token) => guard.RenewAsync(dispatch, token);

    /// <summary>One look of a running call, so a Build that stops cannot keep a timer alive.</summary>
    internal Task WaitAsync(CancellationToken token) => wait(Look, token);
}

/// <summary>Why the Worker cannot start a call: the guard's own state, never a guess from its refusal.</summary>
internal sealed record RenewalPending(string Reason, DateTimeOffset? ConfirmsUntil)
{
    /// <summary>The owner has to confirm the app limit and "credits off" again.</summary>
    internal const string Confirmation = "confirmation-needed";
    /// <summary>The owner has to sign in again.</summary>
    internal const string SignIn = "sign-in-needed";
    /// <summary>The guard gave no usable answer, so the reason is unknown.</summary>
    internal const string Guard = "guard-unavailable";
}

/// <summary>
/// Keeps one call's authority alive while it runs. Every second it reads the newest general proof, so an expired proof
/// is renewed rather than mistaken for withdrawn authority, and it asks for a new proof of the call itself before the
/// last one ends. A refused renewal does not end the call by itself: the call ends when its last good proof does, or at
/// once when the owner's authority or the Build ends. Only <see cref="PersonalProofRenewal.OpenCallAsync"/> creates it.
/// </summary>
internal sealed class PersonalCallAuthority : IDisposable
{
    private readonly PersonalProofRenewal renewal;
    private readonly PersonalProofSource proofs;
    private readonly SenderProof.Call call;
    private readonly Func<bool> current;
    private readonly TimeProvider clock;
    private readonly CancellationTokenSource stopping = new();
    private readonly Lock gate = new();
    private DateTimeOffset until, generalDue, callDue;
    private Task? keeping;

    internal PersonalCallAuthority(PersonalProofRenewal renewal, PersonalProofSource proofs, SenderProof.Call call,
        Func<bool> current, TimeProvider clock)
    {
        this.renewal = renewal;
        (this.proofs, this.call, this.current, this.clock) = (proofs, call, current, clock);
        // The general proof that the Worker sent beside the permit covers the start of the call. Nothing else does yet.
        until = proofs.LastExpiresUtc ?? clock.GetUtcNow();
        generalDue = until - PersonalProofRenewal.LaunchFloor;
        callDue = until - PersonalProofRenewal.CallFloor;
    }

    /// <summary>Why the Worker stopped keeping this call alive, or null while it does.</summary>
    internal string? Stopped { get { lock (gate) return stopped; } }
    private string? stopped;

    /// <summary>The end of the last proof that covers this call, as the Worker knows it.</summary>
    internal DateTimeOffset Until { get { lock (gate) return until; } }

    /// <summary>False from the moment that the Worker knows the call must stop.</summary>
    internal bool Keeping => Stopped is null;

    /// <summary>Follows the call in the background. <paramref name="lost"/> ends the send, whose outcome is then unknown.</summary>
    internal void Start(Action lost)
    {
        ArgumentNullException.ThrowIfNull(lost);
        keeping = KeepAsync(lost);
    }

    private async Task KeepAsync(Action lost)
    {
        var last = clock.GetUtcNow();
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                await renewal.WaitAsync(stopping.Token);
                // A wait that returns without any time passing must not turn this into a busy loop that starves the
                // threads the send needs.
                if (clock.GetUtcNow() <= last) await Task.Yield();
                last = clock.GetUtcNow();
                if (!await LookAsync(stopping.Token)) { lost(); return; }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>One look. False when the call must stop, which is also recorded in <see cref="Stopped"/>.</summary>
    internal async Task<bool> LookAsync(CancellationToken token)
    {
        var now = clock.GetUtcNow();
        if (now >= DateTimeOffset.FromUnixTimeMilliseconds(call.PermitDeadlineUnixMs)) return Stop("deadline");
        // The Build, the grant and the credential epoch decide this. An expired proof does not: it is renewed below.
        if (!current()) return Stop("authority");
        if (now >= Until) return Stop("lapsed");
        if (now >= generalDue) await RenewGeneralAsync(token);
        if (clock.GetUtcNow() >= callDue) await RenewCallAsync(token);
        return clock.GetUtcNow() < Until || Stop("lapsed");
    }

    // The general proof belongs to the route, not to this call, so a refusal here never ends the call.
    private async Task RenewGeneralAsync(CancellationToken token)
    {
        var now = clock.GetUtcNow();
        try
        {
            if (proofs.Accept(await renewal.AskAsync(null, token)) == SenderProof.Refusal.None && proofs.LastExpiresUtc is { } ends)
                Set(general: ends - PersonalProofRenewal.LaunchFloor);
            else Set(general: now + PersonalProofRenewal.AfterRefusal);
        }
        catch (Exception error) when (error is PersonalGuardProofRefusal or IOException or SocketException or UnauthorizedAccessException)
        {
            Set(general: now + PersonalProofRenewal.AfterRefusal);
        }
    }

    // Only a proof that names this call counts, so a late answer for another call cannot extend this one.
    private async Task RenewCallAsync(CancellationToken token)
    {
        var now = clock.GetUtcNow();
        try
        {
            var envelope = await renewal.AskAsync(call.Dispatch, token);
            if (renewal.ReadCallProof(envelope, call, clock.GetUtcNow()) is { } ends)
            {
                lock (gate) if (ends > until) until = ends;
                // Near the end of the owner's confirmation a proof cannot last long, and that is not an error. Asking
                // again the next second would change nothing, so the next ask waits like one after a refusal.
                var due = Until - PersonalProofRenewal.CallFloor;
                Set(call: due > now + PersonalProofRenewal.AfterRefusal ? due : now + PersonalProofRenewal.AfterRefusal);
            }
            else Set(call: now + PersonalProofRenewal.AfterRefusal);
        }
        catch (Exception error) when (error is PersonalGuardProofRefusal or IOException or SocketException or UnauthorizedAccessException)
        {
            Set(call: now + PersonalProofRenewal.AfterRefusal);
        }
    }

    private void Set(DateTimeOffset? general = null, DateTimeOffset? call = null)
    {
        lock (gate)
        {
            if (general is { } next) generalDue = next;
            if (call is { } later) callDue = later;
        }
    }

    private bool Stop(string reason)
    {
        lock (gate) stopped ??= reason;
        return false;
    }

    public void Dispose()
    {
        try { stopping.Cancel(); } catch (ObjectDisposedException) { }
        try { keeping?.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
        stopping.Dispose();
    }
}
