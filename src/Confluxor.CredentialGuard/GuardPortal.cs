using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;

namespace Confluxor.CredentialGuard;

/// <summary>
/// Handles the owner's requests: those that the Worker sends for the portal, and those of the owner's helper. The portal's
/// answers hold only the status. The sign-in link goes only to the helper, after the owner's approval.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class GuardPortal(GuardSignIn kept, GuardNewSignIn fresh, GuardOwnerApproval approval, TimeProvider clock) : IDisposable
{
    internal const int RememberedRequests = 256;
    private static readonly TimeSpan ApprovalLimit = TimeSpan.FromMinutes(3), ConfirmationLife = TimeSpan.FromDays(30);
    // "null" fields are part of the agreed status.
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private sealed record Change(Guid Operation, string Revision);
    private sealed record Named(Guid Operation);
    private sealed record Question(string Approval, Guid Operation);
    private sealed record Refusal(string Nonce);
    private sealed record Finished(string Kind, Guid Operation, string Result);
    private sealed record Status(string Revision, string State, long? ConfirmBy, object? Attempt, Finished? LastAttempt, string? RemoteSignOut);

    // What a revision stands for. A renewed token is not part of it.
    private sealed record Facts(string State, int SignIn, DateTimeOffset? Confirmed, Guid? Attempt, long? Deadline, Finished? Last, bool? EndedAtProvider);

    /// <summary>The one open request that waits for the owner, and after a sign-in's approval for the browser.</summary>
    private sealed class Attempt(Guid operation, string kind, int signIn, TimeProvider clock)
    {
        private DateTimeOffset began = clock.GetUtcNow();
        private long counter = clock.GetTimestamp();
        private TimeSpan limit = ApprovalLimit;
        internal Guid Operation => operation;
        internal string Kind => kind;
        internal int SignIn => signIn;
        internal GuardReturn? Browser { get; private set; }
        internal long Deadline => (began + limit).ToUnixTimeMilliseconds();
        internal bool Over => clock.GetUtcNow() - began >= limit || clock.GetElapsedTime(counter) >= limit;

        internal void WaitFor(GuardReturn browser) =>
            (Browser, began, counter, limit) = (browser, clock.GetUtcNow(), clock.GetTimestamp(), GuardReturn.Life);
    }

    private readonly Lock gate = new();
    private readonly Dictionary<Guid, GuardOperation> known = [];
    private readonly Queue<Guid> order = [];
    private Attempt? open;
    private Finished? last;
    private Facts? facts;
    private string revision = ""; // 32 random bytes as lowercase hex, the form that the Worker and the portal accept.

    internal Task<GuardReply> HandleAsync(GuardRequest request, CancellationToken token)
    {
        lock (gate)
        {
            if (open is { Over: true }) Finish("timed-out");
            // Without its sign-in a confirmation cannot succeed, and it must not keep the owner from signing in again.
            if (open is { Kind: GuardOwnerApproval.Confirm } && kept.View() is var view && (view.Email is null || view.Change != open.SignIn)) Finish("failed");
            return Task.FromResult(request.Operation switch
            {
                GuardOperation.Status => request.Details is null ? Current() : GuardReply.Refused(GuardRefusal.InvalidRequest),
                GuardOperation.SignIn or GuardOperation.Confirm or GuardOperation.SignOut => Begin(request),
                GuardOperation.Cancel => Cancel(request.Details),
                GuardOperation.Challenge => Ask(request.Details),
                GuardOperation.Approve => Approve(request.Details),
                GuardOperation.Decline => Decline(request.Details),
                _ => GuardReply.Refused(GuardRefusal.Unavailable)
            });
        }
    }

    private GuardReply Begin(GuardRequest request)
    {
        if (GuardMessages.Details<Change>(request.Details) is not { Revision.Length: 64 } change ||
            change.Operation == Guid.Empty || !change.Revision.All(char.IsAsciiHexDigitLower)) return GuardReply.Refused(GuardRefusal.InvalidRequest);
        if (known.TryGetValue(change.Operation, out var earlier))
            return earlier == request.Operation ? Current() : GuardReply.Refused(GuardRefusal.Conflict);
        var now = Look();
        if (change.Revision != revision) return GuardReply.Refused(GuardRefusal.Outdated);
        if (now.State == GuardSignIn.SigningOut) return GuardReply.Refused(GuardRefusal.Conflict);
        if (request.Operation == GuardOperation.SignOut)
        {
            if (open is not null) Finish("cancelled");
            if (now.State != GuardSignIn.SignedOut) _ = kept.SignOut(); // It goes on by itself. The status tells when it is done.
        }
        else
        {
            if (open is not null) return GuardReply.Refused(GuardRefusal.Conflict);
            var confirm = request.Operation == GuardOperation.Confirm;
            if (confirm && now.State is GuardSignIn.SignedOut or GuardSignIn.SignInNeeded) return GuardReply.Refused(GuardRefusal.Conflict);
            open = new(change.Operation, confirm ? GuardOwnerApproval.Confirm : GuardOwnerApproval.SignIn, now.SignIn, clock);
        }
        // The oldest number may be forgotten: its revision is long gone, so the request would be refused anyway.
        if (order.Count == RememberedRequests) known.Remove(order.Dequeue());
        order.Enqueue(change.Operation);
        known.Add(change.Operation, request.Operation);
        return Current();
    }

    private GuardReply Cancel(JsonElement? details)
    {
        if (GuardMessages.Details<Named>(details) is not { } named || named.Operation == Guid.Empty) return GuardReply.Refused(GuardRefusal.InvalidRequest);
        // Only a sign-in can be cancelled. A confirmation ends by itself, by a decline or by a sign-out.
        if (!known.TryGetValue(named.Operation, out var kind) || kind != GuardOperation.SignIn) return GuardReply.Refused(GuardRefusal.Conflict);
        if (named.Operation == open?.Operation) Finish("cancelled");
        return Current();
    }

    /// <summary>Gives the helper the question for the owner. Only for the open request, and only until it is approved.</summary>
    private GuardReply Ask(JsonElement? details)
    {
        if (GuardMessages.Details<Question>(details) is not { } question) return GuardReply.Refused(GuardRefusal.InvalidRequest);
        if (open is not { Browser: null } attempt || attempt.Operation != question.Operation || attempt.Kind != question.Approval)
            return GuardReply.Refused(GuardRefusal.NotPermitted);
        var view = kept.View();
        var confirm = attempt.Kind == GuardOwnerApproval.Confirm;
        // The owner must see which account they confirm.
        if (confirm && (view.Email is null || view.Change != attempt.SignIn)) return GuardReply.Refused(GuardRefusal.Unavailable);
        return Done(new { payload = approval.Issue(attempt.Kind, view.Account, confirm ? view.Email : null) });
    }

    private GuardReply Approve(JsonElement? details)
    {
        if (open is not { Browser: null } attempt || approval.Take(details) is not { } asked) return GuardReply.Refused(GuardRefusal.NotPermitted);
        if (attempt.Kind == GuardOwnerApproval.Confirm)
        {
            var saved = kept.Confirm(attempt.SignIn, asked);
            Finish(saved ? "completed" : "failed");
            return saved ? GuardReply.Done() : GuardReply.Refused(GuardRefusal.Unavailable);
        }
        // The address is open before the helper has the link, so no other program can take it first.
        var browser = new GuardReturn();
        try
        {
            var link = fresh.Begin(browser.Port);
            attempt.WaitFor(browser);
            _ = browser.RunAsync(returned => Complete(attempt, returned));
            return Done(new { link = link.AbsoluteUri });
        }
        catch
        {
            browser.Dispose();
            Finish("failed");
            throw;
        }
    }

    private GuardReply Decline(JsonElement? details)
    {
        if (GuardMessages.Details<Refusal>(details) is not { } refusal) return GuardReply.Refused(GuardRefusal.InvalidRequest);
        if (open is null || !approval.Decline(refusal.Nonce)) return GuardReply.Refused(GuardRefusal.NotPermitted);
        Finish("declined");
        return GuardReply.Done();
    }

    private async Task<NewSignInResult> Complete(Attempt attempt, Uri returned)
    {
        var result = await fresh.CompleteAsync(returned, (session, since) =>
        {
            // One step with the end of the request: a cancelled sign-in is never kept, and a kept one is never "cancelled".
            lock (gate)
            {
                if (open != attempt || attempt.Over) return NewSignInResult.Failed;
                var accepted = kept.Accept(session, since);
                if (accepted == NewSignInResult.Done) Finish("completed");
                return accepted;
            }
        });
        lock (gate)
            if (open == attempt && result != NewSignInResult.Ignored)
                Finish(result switch
                {
                    NewSignInResult.AnotherAccount => "different-account", NewSignInResult.Declined => "declined",
                    _ => attempt.Over ? "timed-out" : "failed"
                });
        return result;
    }

    private void Finish(string result)
    {
        last = new(open!.Kind, open.Operation, result);
        open.Browser?.Dispose();
        open = null;
        approval.Clear();
    }

    private GuardReply Current()
    {
        var now = Look();
        return Done(new Status(revision, now.State, now.State == GuardSignIn.SignedIn ? (now.Confirmed + ConfirmationLife)?.ToUnixTimeMilliseconds() : null,
            open is null ? null : new { kind = open.Kind, operation = open.Operation, deadline = open.Deadline }, last,
            now.EndedAtProvider switch { true => "confirmed", false => "unconfirmed", null => null }));
    }

    /// <summary>What is true now. Whenever that differs from the last time, there is a new revision.</summary>
    private Facts Look()
    {
        var view = kept.View();
        var now = clock.GetUtcNow();
        var state = view.State == GuardSignIn.SignedIn && !(view.Confirmed <= now && now < view.Confirmed + ConfirmationLife) ? "confirmation-needed" : view.State;
        var seen = new Facts(state, view.Change, view.Confirmed, open?.Operation, open?.Deadline, last, view.EndedAtProvider);
        if (seen != facts) (facts, revision) = (seen, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)));
        return seen;
    }

    private static GuardReply Done(object details) => GuardReply.Done(JsonSerializer.SerializeToElement(details, Json));

    /// <summary>Ends an open request. A browser that comes back later finds nothing.</summary>
    public void Dispose()
    {
        lock (gate) if (open is not null) Finish("cancelled");
    }
}
