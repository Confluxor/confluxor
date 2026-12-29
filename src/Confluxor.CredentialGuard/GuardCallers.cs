namespace Confluxor.CredentialGuard;

internal enum GuardCaller { Owner, Sender }

/// <summary>The three accounts of one installation. The Worker and the owner's tools both run as the owner.</summary>
internal sealed record GuardCallers(uint Owner, uint Sender, uint Guard)
{
    internal bool Valid => Owner != 0 && Sender != 0 && Guard != 0 && Owner != Sender && Owner != Guard && Sender != Guard;

    internal GuardCaller? Identify(uint user) =>
        user == Owner ? GuardCaller.Owner : user == Sender ? GuardCaller.Sender : null;

    // The owner's account must never receive the access token or the way out. The sender must never manage the sign-in.
    internal static bool MayAsk(GuardCaller caller, GuardOperation operation) => operation switch
    {
        GuardOperation.Announce or GuardOperation.Renew or GuardOperation.SignIn or GuardOperation.Status or GuardOperation.SignOut or
            GuardOperation.Cancel or GuardOperation.Confirm or GuardOperation.Challenge or GuardOperation.Approve or GuardOperation.Decline =>
            caller == GuardCaller.Owner,
        GuardOperation.Token or GuardOperation.Connect => caller == GuardCaller.Sender,
        _ => false
    };
}

/// <summary>Separate places for each caller, so that requests from one account cannot shut out the other.</summary>
internal sealed class CallerSlots(int perCaller)
{
    private int owner, sender;

    internal bool TryEnter(GuardCaller caller)
    {
        ref var used = ref Used(caller);
        if (Interlocked.Increment(ref used) <= perCaller) return true;
        Interlocked.Decrement(ref used);
        return false;
    }

    internal void Leave(GuardCaller caller) => Interlocked.Decrement(ref Used(caller));

    private ref int Used(GuardCaller caller)
    {
        if (caller == GuardCaller.Owner) return ref owner;
        return ref sender;
    }
}
