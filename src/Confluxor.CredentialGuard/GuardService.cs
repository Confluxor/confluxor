using System.Runtime.Versioning;
using Confluxor.CertificateLists;

namespace Confluxor.CredentialGuard;

/// <summary>
/// The guard's parts, put together as its settings say. Every connection that the guard itself makes uses the same rules,
/// with the stored revocation lists when the settings name their folder.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class GuardService : IDisposable
{
    private readonly GuardProofKey? proofKey;
    private readonly GuardSignIn? signIn;
    private readonly GuardPortal? portal;

    /// <summary>What each request does. An operation that is not listed is answered with "unavailable".</summary>
    internal Dictionary<GuardOperation, GuardHandler> Handlers { get; } = [];

    /// <param name="connect">Leads the connections to another address. Only checks use it and <paramref name="trust"/>.</param>
    /// <param name="trust">Adds a made-up issuer to a connection's rules.</param>
    internal GuardService(GuardConfiguration configuration, string guardDirectory,
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? connect = null, Action<SocketsHttpHandler>? trust = null)
    {
        // Refuses a missing folder, and one that its group or others may write.
        var stored = configuration.RevocationListDirectory is { } folder ? new StoredCertificateLists(folder) : null;
        HttpMessageHandler Transport()
        {
            var handler = GuardRenewal.Transport(connect, stored is null ? null : stored.Read);
            trust?.Invoke(handler);
            return handler;
        }
        if (configuration.SignInDirectory is not { } home) return;
        try
        {
            GuardExit? exit = null; // A sign-out ends its calls.
            proofKey = new(configuration.ProofKeyDirectory!);
            signIn = new(home, TimeProvider.System, Transport, signedOut: () => exit?.CloseAll(), callsClosed: () => exit?.ClosedAsync() ?? Task.CompletedTask);
            portal = new(signIn, new(signIn, TimeProvider.System, Transport),
                new(configuration.OwnerApprovalKey!, configuration.Proof!.Deployment, TimeProvider.System), TimeProvider.System);
            var proof = new GuardProof(configuration.Proof, guardDirectory, proofKey, signIn, signIn.Confirmed, TimeProvider.System, Transport);
            exit = proof.Exit;
            Handlers[GuardOperation.Token] = signIn.TokenAsync;
            Handlers[GuardOperation.Announce] = exit.AnnounceAsync;
            Handlers[GuardOperation.Connect] = exit.ConnectAsync;
            Handlers[GuardOperation.Renew] = proof.RenewAsync;
            foreach (var operation in new[] { GuardOperation.Status, GuardOperation.SignIn, GuardOperation.Confirm, GuardOperation.Cancel,
                GuardOperation.SignOut, GuardOperation.Challenge, GuardOperation.Approve, GuardOperation.Decline })
                Handlers[operation] = portal.HandleAsync;
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        portal?.Dispose();
        signIn?.Dispose();
        proofKey?.Dispose();
    }
}
