using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Confluxor.CredentialGuard;

/// <summary>
/// The owner's approval with Touch ID. The guard asks one question at a time and accepts one signed answer to exactly
/// that question, once and for at most two minutes. The installer fixed the public key of the owner's helper.
/// The question is only in memory. The caller makes sure that only one thread is here at a time.
/// </summary>
internal sealed class GuardOwnerApproval
{
    internal const string SignIn = "sign-in", Confirm = "confirm";
    private const string Purpose = "confluxor-chatgpt-owner-approval-v1";
    private static readonly TimeSpan Life = TimeSpan.FromMinutes(2);
    private static readonly JsonSerializerOptions Exact = new()
        { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal sealed record Challenge(int Version, string Purpose, string Approval, Guid Installation, string? Account, string? Email, int Text,
        string Nonce, long IssuedUnixMs, long ExpiresUnixMs);
    private sealed record Answer(int Version, string Algorithm, byte[] Payload, byte[] Signature);

    private readonly ECDsa owner;
    private readonly Guid installation;
    private readonly TimeProvider clock;
    private (byte[] Payload, Challenge Asked, long Counter)? waiting;

    /// <param name="publicKey">The helper's P-256 key: the uncompressed point of 65 bytes as base64url.</param>
    internal GuardOwnerApproval(string publicKey, Guid installation, TimeProvider clock)
    {
        (this.installation, this.clock) = (installation, clock);
        try
        {
            var point = Base64Url.DecodeFromChars(publicKey);
            if (point.Length != 65 || point[0] != 4 || installation == Guid.Empty) throw new FormatException();
            owner = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new() { X = point[1..33], Y = point[33..] } });
        }
        catch (Exception error) when (error is FormatException or CryptographicException)
        {
            throw new InvalidDataException("The owner's public key is invalid.", error);
        }
    }

    /// <summary>The exact bytes that the helper reads, shows and signs.</summary>
    internal static byte[] Write(Challenge challenge) => JsonSerializer.SerializeToUtf8Bytes(challenge, Exact);

    /// <summary>Makes a new question. It replaces an earlier one.</summary>
    internal byte[] Issue(string approval, string? account, string? email)
    {
        var now = clock.GetUtcNow();
        return Wait(new(1, Purpose, approval, installation, account, email, 1, Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)),
            now.ToUnixTimeMilliseconds(), (now + Life).ToUnixTimeMilliseconds()));
    }

    internal byte[] Wait(Challenge asked)
    {
        var payload = Write(asked);
        waiting = (payload, asked, clock.GetTimestamp());
        return payload;
    }

    /// <summary>When the approved question was asked, or null for anything but the owner's answer to the waiting question.</summary>
    internal DateTimeOffset? Take(JsonElement? details)
    {
        if (waiting is not var (payload, asked, counter) || GuardMessages.Details<Answer>(details) is not { Version: 1, Algorithm: "ES256" } answer ||
            !answer.Payload.AsSpan().SequenceEqual(payload) ||
            !owner.VerifyData(payload, answer.Signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            return null;
        waiting = null; // Before anything happens, so that the same answer never counts twice.
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        return now >= asked.IssuedUnixMs && now < asked.ExpiresUnixMs && clock.GetElapsedTime(counter) < Life
            ? DateTimeOffset.FromUnixTimeMilliseconds(asked.IssuedUnixMs) : null;
    }

    /// <summary>Whether this is the waiting question, which the owner refused. It then no longer waits.</summary>
    internal bool Decline(string nonce)
    {
        if (waiting?.Asked.Nonce != nonce) return false;
        waiting = null;
        return true;
    }

    internal void Clear() => waiting = null;
}
