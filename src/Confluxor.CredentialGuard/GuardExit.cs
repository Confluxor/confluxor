using System.Net;
using System.Net.Sockets;

namespace Confluxor.CredentialGuard;

/// <summary>Says until when the current proof allows this call, or null when no call may start.</summary>
internal delegate DateTimeOffset? GuardAdmission(GuardPermit permit);

/// <summary>
/// The sender's only way out. The Worker announces a call and the sender names the same one. That opens one connection to
/// one fixed address. The guard passes the encrypted bytes on and cannot read them. It closes the connection as soon as
/// the call's proof is no longer valid.
/// </summary>
internal sealed class GuardExit(GuardAdmission admit, TimeProvider clock, Func<CancellationToken, Task<Socket>>? dial = null)
{
    internal const string Host = "api.openai.com";
    internal const int Port = 443;
    internal const int MaximumCalls = 4; // Fewer than the sender's places at the front door, so it can still ask for a token.
    internal const int MaximumWaiting = 16;
    internal const int RememberedPermits = 4096;
    private static readonly TimeSpan DialLimit = TimeSpan.FromSeconds(5), WaitingLimit = TimeSpan.FromSeconds(60);

    private sealed record Waiting(GuardPermit Permit, DateTimeOffset Announced, long Timestamp);

    private readonly Lock gate = new();
    private readonly Dictionary<Guid, GuardCall> open = [];
    private readonly Dictionary<Guid, DateTimeOffset> used = [];
    private readonly Dictionary<Guid, Waiting> waiting = []; // Only in memory: after a restart the Worker must announce again.
    private int signOuts;

    /// <summary>Handles the Worker's "announce". Without it, the sender cannot open the call.</summary>
    internal Task<GuardReply> AnnounceAsync(GuardRequest request, CancellationToken token) => Task.FromResult(
        GuardPermit.Announced(request.Details) is not { } permit ? GuardReply.Refused(GuardRefusal.InvalidRequest) :
        Announce(permit) is { } refusal ? GuardReply.Refused(refusal) : GuardReply.Done());

    /// <summary>Handles the sender's "connect". After the answer, the same connection carries the call.</summary>
    internal async Task<GuardReply> ConnectAsync(GuardRequest request, CancellationToken token)
    {
        if (GuardPermit.Asked(request.Details) is not { } asked) return GuardReply.Refused(GuardRefusal.InvalidRequest);
        if (Reserve(asked.Dispatch, asked.PermitSha256, out var call, out var announced, out var before) is { } refusal)
            return GuardReply.Refused(refusal);
        // The call is registered before the proof is checked, so a sign-out in between still ends it.
        Socket? provider = null;
        try
        {
            if (admit(call.Permit) is not { } until || !call.Extend(until))
            {
                Release(call);
                lock (gate)
                {
                    // Nothing was opened, so the call may ask again with a valid proof, unless the owner signed out.
                    used.Remove(asked.Dispatch);
                    if (before == signOuts) waiting.TryAdd(asked.Dispatch, announced);
                }
                return GuardReply.Refused(GuardRefusal.Unavailable);
            }
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token, call.Ended);
            limit.CancelAfter(DialLimit);
            provider = await (dial ?? DialProvider)(limit.Token);
            if (!call.Current) throw new OperationCanceledException();
            return GuardReply.Connected(new GuardTunnel(call, provider, () => Release(call)));
        }
        catch (Exception error)
        {
            provider?.Dispose();
            Release(call);
            if (error is SocketException or OperationCanceledException) return GuardReply.Refused(GuardRefusal.Unavailable);
            throw;
        }
    }

    /// <summary>Keeps an open call alive with a renewed proof. False when the call is unknown, ended or the proof is unusable.</summary>
    internal bool Extend(Guid dispatch, DateTimeOffset until)
    {
        GuardCall? call;
        lock (gate) if (!open.TryGetValue(dispatch, out call)) return false;
        return call.Extend(until);
    }

    /// <summary>The permit of a call that is still open. A renewed proof must name it.</summary>
    internal GuardPermit? Find(Guid dispatch)
    {
        lock (gate) return open.TryGetValue(dispatch, out var call) && call.Current ? call.Permit : null;
    }

    /// <summary>Ends every call at once and forgets the announced ones, for sign-out or withdrawal.</summary>
    internal void CloseAll()
    {
        GuardCall[] calls;
        lock (gate)
        {
            signOuts++;
            waiting.Clear();
            calls = [.. open.Values];
        }
        foreach (var call in calls) call.End();
    }

    /// <summary>Waits until no connection to the provider is left.</summary>
    internal async Task ClosedAsync()
    {
        while (true)
        {
            lock (gate) if (open.Count == 0) return;
            await Task.Delay(20);
        }
    }

    private GuardRefusal? Announce(GuardPermit permit)
    {
        lock (gate)
        {
            Forget();
            if (!permit.Current(clock.GetUtcNow()) || used.ContainsKey(permit.Dispatch) || waiting.ContainsKey(permit.Dispatch))
                return GuardRefusal.NotPermitted;
            if (waiting.Count >= MaximumWaiting || used.Count >= RememberedPermits) return GuardRefusal.Busy;
            waiting.Add(permit.Dispatch, new(permit, clock.GetUtcNow(), clock.GetTimestamp()));
            return null;
        }
    }

    private GuardRefusal? Reserve(Guid dispatch, string hash, out GuardCall call, out Waiting announced, out int before)
    {
        lock (gate)
        {
            (call, announced, before) = (null!, null!, signOuts);
            Forget();
            if (!waiting.TryGetValue(dispatch, out var found) || found.Permit.PermitSha256 != hash || !found.Permit.Current(clock.GetUtcNow()))
                return GuardRefusal.NotPermitted;
            if (open.Count >= MaximumCalls) return GuardRefusal.Busy;
            (call, announced) = (new(found.Permit, clock), found);
            waiting.Remove(dispatch);
            used.Add(dispatch, found.Permit.Deadline);
            open.Add(dispatch, call);
            return null;
        }
    }

    private void Forget()
    {
        var now = clock.GetUtcNow();
        // A used call is remembered until its announcement would be refused for its age anyway.
        foreach (var (dispatch, deadline) in used)
            if (deadline + GuardPermit.MaximumCall < now) used.Remove(dispatch);
        foreach (var (dispatch, entry) in waiting)
            if (now - entry.Announced >= WaitingLimit || clock.GetElapsedTime(entry.Timestamp) >= WaitingLimit) waiting.Remove(dispatch);
    }

    private void Release(GuardCall call)
    {
        lock (gate) open.Remove(call.Permit.Dispatch);
        call.End();
    }

    private static async Task<Socket> DialProvider(CancellationToken token)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new DnsEndPoint(Host, Port), token);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
