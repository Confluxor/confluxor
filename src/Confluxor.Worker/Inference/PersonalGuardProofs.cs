using System.Buffers.Binary;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Confluxor.Worker.Inference;

/// <summary>The guard answered, but it did not sign a proof. The reason is one of the guard's own fixed words, and it
/// never contains text from the guard.</summary>
internal sealed class PersonalGuardProofRefusal(string reason) : IOException("The personal credential guard signed no proof: " + reason + ".")
{
    internal const string InvalidRequest = "guard-invalid-request", NotPermitted = "guard-not-permitted", Busy = "guard-busy",
        Unavailable = "guard-unavailable", Outdated = "guard-outdated", Conflict = "guard-conflict",
        Unreachable = "guard-unreachable", OtherAccount = "guard-account", Timeout = "guard-timeout", InvalidAnswer = "guard-answer";
    internal string Reason { get; } = reason;

    /// <summary>A later request may succeed, so the Worker waits and asks again instead of reporting an error. After a new
    /// sign-in the guard can refuse for up to 15 seconds, and a call proof needs the call to be open already.</summary>
    internal bool Retryable => Reason is NotPermitted or Unavailable or Busy;
}

/// <summary>
/// The owner's side of the guard's private socket. The Worker announces each call before it is sent, and asks for the
/// proof that lets the call start and for the new proofs that let it go on. The sender's side, which asks for the
/// token and for the connection, is <see cref="PersonalGuardClient"/>. The guard tells the two apart by the account
/// that connects, so the Worker can only use the two operations below.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class PersonalGuardProofs(string socketPath, uint guardUser, TimeSpan? askLimit = null)
{
    internal const int MaximumMessageBytes = 32 * 1024;
    // The guard may need 10 seconds to renew the sign-in and 5 seconds to reach ChatGPT.
    private readonly TimeSpan askLimit = askLimit ?? TimeSpan.FromSeconds(20);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8, AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private sealed record Request(int Version, string Provider, string Operation, object? Details = null);
    private sealed record Announcement(Guid Dispatch, string PermitSha256, long PermitDeadlineUnixMs);
    private sealed record Continued(Guid Dispatch);
    private sealed record Answer(int Version, string? Refused = null, JsonElement Details = default);
    private sealed record Signed(string Proof);

    /// <summary>Names one call to the guard. The sender cannot open a call that the guard was not told about, and the
    /// guard signs only calls that the Worker announced. A refusal here means that nothing was sent.</summary>
    internal async Task AnnounceAsync(Guid dispatch, string permitSha256, DateTimeOffset deadline, CancellationToken token)
    {
        if (dispatch == Guid.Empty || permitSha256 is not { Length: 64 } || !permitSha256.All(char.IsAsciiHexDigitUpper))
            throw new ArgumentException("A dispatch and its permit hash are required.");
        var (connection, details) = await AskAsync(new(1, "chatgpt", "announce",
            new Announcement(dispatch, permitSha256, deadline.ToUnixTimeMilliseconds())), token);
        connection.Dispose();
        if (details.ValueKind != JsonValueKind.Undefined) throw new PersonalGuardProofRefusal(PersonalGuardProofRefusal.InvalidAnswer);
    }

    /// <summary>
    /// What the guard says about the sign-in and the owner's confirmation. The guard answers every renewal it will not
    /// explain with the same word, so this is how the Worker tells "the owner has to confirm" from "something is wrong".
    /// </summary>
    internal sealed record Status(string Revision, string State, long? ConfirmBy = null, JsonElement? Attempt = null,
        JsonElement? LastAttempt = null, string? RemoteSignOut = null)
    {
        internal const string SignedOut = "signed-out", SignedIn = "signed-in", ConfirmationNeeded = "confirmation-needed",
            SignInNeeded = "sign-in-needed", SigningOut = "signing-out";
        internal static readonly string[] States = [SignedOut, SignedIn, ConfirmationNeeded, SignInNeeded, SigningOut];

        /// <summary>Until when the owner's confirmation counts, or null when there is none.</summary>
        internal DateTimeOffset? ConfirmsUntil => ConfirmBy is { } at and > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(at) : null;
    }

    /// <summary>The guard's present state. It holds no token and no file path, so it is safe to read before a pause.</summary>
    internal async Task<Status> StatusAsync(CancellationToken token)
    {
        var (connection, details) = await AskAsync(new(1, "chatgpt", "status"), token);
        connection.Dispose();
        try
        {
            if (details.ValueKind == JsonValueKind.Object && details.Deserialize<Status>(Json) is
                    { Revision.Length: 64, State.Length: > 0 } status && Status.States.Contains(status.State, StringComparer.Ordinal))
                return status;
        }
        catch (JsonException) { }
        throw new PersonalGuardProofRefusal(PersonalGuardProofRefusal.InvalidAnswer);
    }

    /// <summary>Asks for a proof. Without a dispatch it is general, and a call may start with it. With one, it continues
    /// that open call and starts none. A proof is never extended: every request is a new proof with a new number.</summary>
    internal async Task<byte[]> RenewAsync(Guid? dispatch, CancellationToken token)
    {
        var (connection, details) = await AskAsync(new(1, "chatgpt", "renew",
            dispatch is { } call ? new Continued(call) : null), token);
        connection.Dispose();
        try
        {
            if (details.ValueKind == JsonValueKind.Object && details.Deserialize<Signed>(Json) is { Proof.Length: > 0 } signed)
            {
                var envelope = Convert.FromBase64String(signed.Proof);
                if (envelope.Length is > 0 and <= SenderProof.MaximumEnvelopeBytes) return envelope;
            }
        }
        catch (Exception error) when (error is JsonException or FormatException) { }
        throw new PersonalGuardProofRefusal(PersonalGuardProofRefusal.InvalidAnswer);
    }

    // One limit covers the whole exchange, so a slow answer does not extend it.
    private async Task<(Socket Connection, JsonElement Details)> AskAsync(Request request, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(askLimit);
        var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await connection.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), deadline.Token);
            if (PeerUser(connection) != guardUser) throw new PersonalGuardProofRefusal(PersonalGuardProofRefusal.OtherAccount);
            var message = JsonSerializer.SerializeToUtf8Bytes(request, Json);
            var frame = new byte[message.Length + 4];
            BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)message.Length);
            message.CopyTo(frame, 4);
            for (var sent = 0; sent < frame.Length;) sent += await connection.SendAsync(frame.AsMemory(sent), deadline.Token);
            return (connection, Read(await ReceiveAsync(connection, deadline.Token)));
        }
        catch (Exception error)
        {
            connection.Dispose();
            // A caller that stopped is not a guard that timed out. The renewal must end with its Build.
            if (error is OperationCanceledException && !token.IsCancellationRequested)
                throw new PersonalGuardProofRefusal(PersonalGuardProofRefusal.Timeout);
            if (error is SocketException or ArgumentException) throw new PersonalGuardProofRefusal(PersonalGuardProofRefusal.Unreachable);
            throw;
        }
    }

    // Reads exactly the answer. No proof travels after it, so the connection is not used again.
    private static async Task<byte[]> ReceiveAsync(Socket connection, CancellationToken token)
    {
        var length = new byte[4];
        await Fill(length);
        var size = BinaryPrimitives.ReadUInt32BigEndian(length);
        if (size is 0 or > MaximumMessageBytes) throw new PersonalGuardProofRefusal(PersonalGuardProofRefusal.InvalidAnswer);
        var message = new byte[size];
        await Fill(message);
        return message;

        async Task Fill(Memory<byte> buffer)
        {
            while (!buffer.IsEmpty)
            {
                var count = await connection.ReceiveAsync(buffer, token);
                if (count == 0) throw new PersonalGuardProofRefusal(PersonalGuardProofRefusal.InvalidAnswer);
                buffer = buffer[count..];
            }
        }
    }

    private static JsonElement Read(byte[] message)
    {
        try
        {
            if (JsonSerializer.Deserialize<Answer>(message, Json) is { Version: 1 } answer)
            {
                if (answer.Refused is null) return answer.Details; // Each operation checks its own details.
                if (answer.Refused is "invalid-request" or "not-permitted" or "busy" or "unavailable" or "outdated" or "conflict" &&
                    answer.Details.ValueKind == JsonValueKind.Undefined)
                    throw new PersonalGuardProofRefusal("guard-" + answer.Refused);
            }
        }
        catch (JsonException) { }
        throw new PersonalGuardProofRefusal(PersonalGuardProofRefusal.InvalidAnswer);
    }

    /// <summary>The account that listens on the other side, as the kernel recorded it. The same rule as the sender's
    /// client: another program that listens on this path receives nothing.</summary>
    private static uint? PeerUser(Socket socket)
    {
        if (OperatingSystem.IsMacOS())
        {
            var handle = socket.SafeHandle;
            var held = false;
            try
            {
                handle.DangerousAddRef(ref held);
                return GetPeerId(handle.DangerousGetHandle().ToInt32(), out var user, out _) == 0 ? user : null;
            }
            finally { if (held) handle.DangerousRelease(); }
        }
        if (!OperatingSystem.IsLinux()) return null;
        Span<byte> credentials = stackalloc byte[12]; // struct ucred: process, user, group
        return socket.GetRawSocketOption(1, 17, credentials) == credentials.Length // SOL_SOCKET, SO_PEERCRED
            ? MemoryMarshal.Read<uint>(credentials[4..]) : null;
    }

    [DllImport("libc", EntryPoint = "getpeereid")]
    private static extern int GetPeerId(int descriptor, out uint user, out uint group);
}
