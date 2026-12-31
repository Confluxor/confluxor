using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace Confluxor.Worker.Inference;

/// <summary>
/// The sender's side of a call that goes through the guard. The order is fixed: check the proof, ask for the token, ask
/// for the connection. The scheduler's fence and the one-use claim come afterwards, so a refusal here leaves the permit
/// unused. The sender's program has one proof checker, which remembers the last proof. Every request goes through it once, and
/// the route's state and the start of a call both read from it.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class PersonalGuardedRoute(PersonalSenderService service, SenderProof.Binding binding, SenderProofVerifier proofs,
    PersonalGuardClient guard, Func<Socket, Uri, HttpMessageHandler> transport)
{
    internal const string ProofHeader = DedicatedSubscriptionHandoff.ProofHeader;

    internal PersonalSenderService Service => service;

    // Keep a local refusal or outcome read from fencing a call before it reaches the ledger.
    private readonly HashSet<Guid> running = [];

    internal IDisposable? TakeTurn(Guid work)
    {
        lock (running) return running.Add(work) ? new Turn(running, work) : null;
    }

    private sealed class Turn(HashSet<Guid> running, Guid work) : IDisposable
    {
        private bool released;

        public void Dispose()
        {
            lock (running)
            {
                if (released) return;
                running.Remove(work);
                released = true;
            }
        }
    }

    /// <summary>The proof that the Worker sent beside the permit, or null unless there is exactly one of an allowed size.</summary>
    internal static byte[]? ReadProof(IHeaderDictionary headers) =>
        headers.TryGetValue(ProofHeader, out var values) && values is [{ Length: > 0 and <= SenderProof.MaximumEnvelopeBytes } proof] &&
        proof.All(c => c is >= ' ' and <= '~') ? Encoding.ASCII.GetBytes(proof) : null;

    /// <summary>Whether the configuration is the one that proofs speak about. It must not name a saved token.</summary>
    internal bool Matches(DedicatedProviderSender.Configuration sender) =>
        sender.Route.Protocol == NativeInferenceRoute.ChatGpt && sender.TransportPolicy == "tls13" &&
        sender.SubscriptionCredentialSha256 is null && sender.SubscriptionGrantBindingSha256 == binding.AccountSha256 &&
        sender.Route.Model == binding.Model && sender.Route.Endpoint.AbsoluteUri == binding.Destination &&
        service.Deployment == binding.Deployment && service.Profile == binding.Profile;

    /// <summary>Checks the proof of an arriving request. This happens once per request, whatever its permit says.</summary>
    internal SenderProof.Refusal Accept(ReadOnlySpan<byte> proof) => proofs.Verify(proof);

    /// <summary>Returns this call's token and connection. The caller disposes it. Any refusal means that the provider
    /// received nothing. <paramref name="proof"/> is the answer to this request's proof, or null without one.</summary>
    internal async Task<PersonalGuardedCall> OpenAsync(SenderProof.Refusal? proof, SenderProof.Call call, Func<bool> current, CancellationToken token)
    {
        if (proof is not { } refusal) throw new PersonalGuardRefusal("proof-missing");
        if (refusal != SenderProof.Refusal.None) throw new PersonalGuardRefusal("proof-" + refusal.ToString().ToLowerInvariant());
        var started = proofs.StartCall(call) ?? throw new PersonalGuardRefusal("proof-not-usable");
        var access = await guard.TokenAsync(token);
        if (access.Expires.ToUnixTimeMilliseconds() < call.PermitDeadlineUnixMs) throw new PersonalGuardRefusal("guard-token-expires");
        // The guard may have needed seconds for the token.
        if (!current() || !started.Current) throw new PersonalGuardRefusal("no-longer-current");
        // The claim checks again that the call is still current, so nothing has to follow this answer here.
        return new(started, access, await guard.ConnectAsync(call.Dispatch, call.PermitSha256, token), transport);
    }
}

/// <summary>The token and the open connection of one call. The connection is closed here, unless the send takes it.</summary>
internal sealed class PersonalGuardedCall(SenderProofCall proof, PersonalGuardToken token, Socket connection,
    Func<Socket, Uri, HttpMessageHandler> transport) : IDisposable
{
    private const long MinimumStartMs = 15_000;
    private Socket? connection = connection;

    internal PersonalGuardToken Token => token;

    /// <summary>False once the proof has ended or the permit's deadline has passed, whatever the clock says.</summary>
    internal bool Current => proof.Current;

    /// <summary>False when the start took so long that the proof could end before the Worker has renewed it once.</summary>
    internal bool LongEnoughToStart => proof.LastsFor(MinimumStartMs);

    /// <summary>Gives the connection to the transport, which then has to close it. This works once.</summary>
    internal HttpMessageHandler Transport(Uri endpoint)
    {
        var taken = Interlocked.Exchange(ref connection, null) ?? throw new InvalidOperationException("The call's connection was already used.");
        try { return transport(taken, endpoint); }
        catch
        {
            taken.Dispose();
            throw;
        }
    }

    public void Dispose() => Interlocked.Exchange(ref connection, null)?.Dispose();
}
