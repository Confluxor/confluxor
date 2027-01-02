using System.Security.Cryptography;
using System.Text;

namespace Confluxor.CredentialGuard;

/// <summary>
/// What stays after a sign-out: which registration this installation has at OpenAI, and a hash of the account that it
/// belongs to. Without it, a sign-out followed by a sign-in could change the account unnoticed. <c>EndedAtProvider</c>
/// is whether OpenAI confirmed the end of the session at the last sign-out, until the next sign-in.
/// </summary>
internal sealed record GuardAccount(int Version, string Host, string? Client = null, string? AccountSha256 = null,
    Guid? UsedApproval = null, bool? EndedAtProvider = null)
{
    internal static GuardAccount New() => new(1, "urn:uuid:" + Guid.NewGuid().ToString("D"));

    internal static string Hash(string host, string client, string subject) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{host}\n{client}\n{subject}")));

    internal bool Valid => Version == 1 && GuardSession.Label(Host) && (Client is null || GuardSession.Label(Client)) &&
        (AccountSha256 is null || Client is not null && AccountSha256.Length == 64 && AccountSha256.All(char.IsAsciiHexDigitUpper));

    public override string ToString() => "ChatGPT account record";
}
