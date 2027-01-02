using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text.Json;
using Confluxor.CredentialGuard;

namespace Confluxor.SenderSetup;

/// <summary>What the guard answered: a refusal's name, or the details.</summary>
internal sealed record GuardAnswer(string? Refused, JsonElement Details);

/// <summary>
/// Asks the guard as the current account, with one request on each connection. The kernel names the program behind the socket
/// before anything is sent.
/// </summary>
internal sealed class GuardClient(string socket, uint guardUser)
{
    private const int MaximumBytes = 32 * 1024;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal GuardAnswer Ask(string operation, object? details = null)
    {
        var message = details is null ? JsonSerializer.SerializeToUtf8Bytes(new { Version = 1, Provider = "chatgpt", Operation = operation }, Json)
            : JsonSerializer.SerializeToUtf8Bytes(new { Version = 1, Provider = "chatgpt", Operation = operation, Details = details }, Json);
        try
        {
            using var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            connection.SendTimeout = connection.ReceiveTimeout = (int)Patience.TotalMilliseconds;
            connection.Connect(new UnixDomainSocketEndPoint(socket));
            if (PeerIdentity.User(connection) != guardUser) throw new SetupException("Another program answers in the guard's place. Nothing was sent to it.");
            using var stream = new NetworkStream(connection);
            var length = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32BigEndian(length, message.Length);
            stream.Write([.. length, .. message]);
            stream.ReadExactly(length);
            if (BinaryPrimitives.ReadInt32BigEndian(length) is not (> 0 and <= MaximumBytes and var size)) throw new IOException();
            var answer = new byte[size];
            stream.ReadExactly(answer);
            using var document = JsonDocument.Parse(answer);
            var root = document.RootElement;
            if (root.GetProperty("version").GetInt32() != 1) throw new IOException();
            return new(root.TryGetProperty("refused", out var refused) ? refused.GetString() ?? throw new IOException() : null,
                root.TryGetProperty("details", out var found) ? found.Clone() : default);
        }
        catch (Exception error) when (error is SocketException or IOException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { throw new SetupException("The guard does not answer. Run sender-setup status. If the guard is not loaded, restart the Mac."); }
    }
}
