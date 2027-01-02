using System.Buffers.Binary;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Confluxor.Worker.Inference;

/// <summary>The guard gave no usable answer, so nothing was sent to the provider. The reason is one of the fixed words
/// below and never contains text from the guard.</summary>
internal sealed class PersonalGuardRefusal(string reason) : IOException("The personal credential guard did not allow the call: " + reason + ".")
{
    internal const string Unreachable = "guard-unreachable", OtherAccount = "guard-account", Timeout = "guard-timeout",
        InvalidAnswer = "guard-answer";
    internal string Reason { get; } = reason;
}

/// <summary>The current ChatGPT access token for one send. It stays in memory and is never written to disk.</summary>
internal sealed record PersonalGuardToken(string AccessToken, DateTimeOffset Expires)
{
    public override string ToString() => "ChatGPT access token";
}

/// <summary>
/// The sender's side of the guard's private socket. One connection carries one request and one answer, each as a 4-byte
/// big-endian length and UTF-8 JSON. The kernel says which account runs the guard, so another program that listens on
/// the same path receives nothing. A failed request is never repeated here.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class PersonalGuardClient(string socketPath, uint guardUser, TimeSpan? tokenLimit = null, TimeSpan? connectLimit = null)
{
    internal const int MaximumMessageBytes = 32 * 1024;
    // The guard may need 10 seconds to renew the sign-in, and 5 seconds to reach the provider.
    private readonly TimeSpan tokenLimit = tokenLimit ?? TimeSpan.FromSeconds(20), connectLimit = connectLimit ?? TimeSpan.FromSeconds(10);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8, AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private sealed record Request(int Version, string Provider, string Operation, object? Details = null);
    private sealed record Call(Guid Dispatch, string PermitSha256);
    private sealed record Answer(int Version, string? Refused = null, JsonElement Details = default);
    private sealed record Token(string AccessToken, long ExpiresUnixMs);

    internal PersonalGuardClient(PersonalSenderService service) : this(service.GuardSocket, service.GuardUserId) { }

    internal async Task<PersonalGuardToken> TokenAsync(CancellationToken token)
    {
        var (connection, details) = await AskAsync(new(1, "chatgpt", "token"), tokenLimit, token);
        connection.Dispose();
        try
        {
            if (details.ValueKind == JsonValueKind.Object && details.Deserialize<Token>(Json) is { } answer &&
                GatewayInferenceProvider.ValidToken(answer.AccessToken) &&
                answer.ExpiresUnixMs > 0)
                return new(answer.AccessToken, DateTimeOffset.FromUnixTimeMilliseconds(answer.ExpiresUnixMs));
        }
        catch (Exception error) when (error is JsonException or ArgumentOutOfRangeException) { }
        throw new PersonalGuardRefusal(PersonalGuardRefusal.InvalidAnswer);
    }

    /// <summary>Asks for this one call's connection. The returned socket leads through the guard to the provider and is
    /// ready for TLS. The caller owns it.</summary>
    internal async Task<Socket> ConnectAsync(Guid dispatch, string permitSha256, CancellationToken token)
    {
        if (dispatch == Guid.Empty || permitSha256 is not { Length: 64 } || !permitSha256.All(char.IsAsciiHexDigitUpper))
            throw new ArgumentException("A dispatch and its permit hash are required.");
        var (connection, details) = await AskAsync(new(1, "chatgpt", "connect", new Call(dispatch, permitSha256)), connectLimit, token);
        if (details.ValueKind == JsonValueKind.Undefined) return connection;
        connection.Dispose();
        throw new PersonalGuardRefusal(PersonalGuardRefusal.InvalidAnswer);
    }

    /// <summary>One of the owner's requests: the status of the sign-in, or a change to it. Every answer is the guard's
    /// status. A stale revision or a conflicting request is refused as "guard-outdated" or "guard-conflict".</summary>
    internal async Task<JsonElement> OwnerAsync(string operation, object? details, TimeSpan limit, CancellationToken token)
    {
        var (connection, answer) = await AskAsync(new(1, "chatgpt", operation, details), limit, token);
        connection.Dispose();
        return answer;
    }

    // One limit covers the whole exchange, so a slow answer does not extend it.
    private async Task<(Socket Connection, JsonElement Details)> AskAsync(Request request, TimeSpan limit, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(limit);
        var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await connection.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), deadline.Token);
            if (PeerUser(connection) != guardUser) throw new PersonalGuardRefusal(PersonalGuardRefusal.OtherAccount);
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
            if (error is OperationCanceledException && !token.IsCancellationRequested)
                throw new PersonalGuardRefusal(PersonalGuardRefusal.Timeout);
            if (error is SocketException or ArgumentException) throw new PersonalGuardRefusal(PersonalGuardRefusal.Unreachable);
            throw;
        }
    }

    // Reads exactly the answer. After "connect", the next bytes already belong to the call.
    private static async Task<byte[]> ReceiveAsync(Socket connection, CancellationToken token)
    {
        var length = new byte[4];
        await Fill(length);
        var size = BinaryPrimitives.ReadUInt32BigEndian(length);
        if (size is 0 or > MaximumMessageBytes) throw new PersonalGuardRefusal(PersonalGuardRefusal.InvalidAnswer);
        var message = new byte[size];
        await Fill(message);
        return message;

        async Task Fill(Memory<byte> buffer)
        {
            while (!buffer.IsEmpty)
            {
                var count = await connection.ReceiveAsync(buffer, token);
                if (count == 0) throw new PersonalGuardRefusal(PersonalGuardRefusal.InvalidAnswer);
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
                    throw new PersonalGuardRefusal("guard-" + answer.Refused);
            }
        }
        catch (JsonException) { }
        throw new PersonalGuardRefusal(PersonalGuardRefusal.InvalidAnswer);
    }

    /// <summary>The account that listens on the other side, as the kernel recorded it.</summary>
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
