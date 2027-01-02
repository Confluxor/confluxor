using System.Text.Json;

namespace Confluxor.CredentialGuard;

/// <summary>
/// The facts of one permitted call. The Worker announces them and the sender names the same call, so the guard never
/// receives the permit itself, which contains the prompt.
/// </summary>
internal sealed record GuardPermit(Guid Dispatch, string PermitSha256, DateTimeOffset Deadline)
{
    internal static readonly TimeSpan MaximumCall = TimeSpan.FromSeconds(900);

    private sealed record Announcement(Guid Dispatch, string PermitSha256, long PermitDeadlineUnixMs);
    private sealed record Name(Guid Dispatch, string PermitSha256);

    internal bool Current(DateTimeOffset now) => now < Deadline && Deadline - now <= MaximumCall;

    /// <summary>Reads the Worker's "announce", or null when it is malformed.</summary>
    internal static GuardPermit? Announced(JsonElement? details)
    {
        try
        {
            return details?.Deserialize<Announcement>(GuardMessages.Json) is { } read && Named(read.Dispatch, read.PermitSha256)
                ? new(read.Dispatch, read.PermitSha256, DateTimeOffset.FromUnixTimeMilliseconds(read.PermitDeadlineUnixMs)) : null;
        }
        catch (Exception error) when (error is JsonException or ArgumentOutOfRangeException) { return null; }
    }

    /// <summary>Reads the sender's "connect", or null when it is malformed.</summary>
    internal static (Guid Dispatch, string PermitSha256)? Asked(JsonElement? details)
    {
        try
        {
            return details?.Deserialize<Name>(GuardMessages.Json) is { } read && Named(read.Dispatch, read.PermitSha256)
                ? (read.Dispatch, read.PermitSha256) : null;
        }
        catch (JsonException) { return null; }
    }

    private static bool Named(Guid dispatch, string hash) =>
        dispatch != Guid.Empty && hash.Length == 64 && hash.All(char.IsAsciiHexDigitUpper);
}
