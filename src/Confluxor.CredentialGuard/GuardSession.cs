namespace Confluxor.CredentialGuard;

/// <summary>
/// The ChatGPT sign-in as the guard keeps it. <c>Renewing</c> is saved before a renewal is sent, because OpenAI may
/// already have used up the refresh token when no answer arrives. Such a sign-in is never used or renewed again.
/// <c>Email</c> is only shown to the owner. <c>Confirmed</c> is when the owner confirmed the app limit and "credits off".
/// </summary>
internal sealed record GuardSession(int Version, string Host, string Client, string Subject, string AccessToken,
    string RefreshToken, DateTimeOffset Issued, DateTimeOffset Expires, string[] Scopes, bool Renewing = false,
    string? Email = null, DateTimeOffset? Confirmed = null)
{
    internal const int MaximumBytes = 64 * 1024;
    // The longest call, the time to settle it, and some time to start it.
    private static readonly TimeSpan Cover = TimeSpan.FromSeconds(900 + 10 + 20);
    private static readonly string[] Needed = ["offline_access", "resource.invoke", "chatgpt.tokens.use.direct"];

    internal bool Valid => Version == 1 && Label(Host) && Label(Client) && Label(Subject) && Opaque(AccessToken) &&
        Opaque(RefreshToken) && (Email is null || Shown(Email)) && Issued < Expires && Expires - Issued <= TimeSpan.FromDays(1) && Needed.All(Scopes.Contains);

    internal string Account => GuardAccount.Hash(Host, Client, Subject);

    /// <summary>When to renew. A token that never lasts long is renewed at half its life, not for every request.</summary>
    internal DateTimeOffset RenewAt => Expires - (Cover < (Expires - Issued) / 2 ? Cover : (Expires - Issued) / 2);

    public override string ToString() => "ChatGPT sign-in"; // Never the tokens or the account.

    internal static bool Label(string text) => text.Length is > 0 and <= 256 && !text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c));
    /// <summary>What the owner's helper can show without any doubt.</summary>
    private static bool Shown(string email) => email.Length is > 0 and <= 254 && email.All(c => c is > ' ' and <= '~' and not ('"' or '\\'));
    private static bool Opaque(string text) => text.Length is > 0 and <= 16384 && text.All(c => c is >= '!' and <= '~');
}
