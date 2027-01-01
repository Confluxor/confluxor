using System.Buffers.Binary;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Confluxor.Worker.Management;
using Microsoft.Win32.SafeHandles;

namespace Confluxor.CredentialGuard;

internal delegate Task<GuardReply> GuardHandler(GuardRequest request, CancellationToken token);

/// <summary>
/// The guard's only entrance: one private socket. The kernel says which account is calling, and that account decides
/// what may be asked. Any account may connect, because the socket's permissions are not the control.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class GuardFrontDoor : IAsyncDisposable
{
    internal const string SocketName = "guard.sock";
    internal const int ConnectionsPerCaller = 8;
    private const UnixFileMode WritableByOthers = UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;
    private const UnixFileMode Everyone = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead |
        UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite;

    private readonly SafeFileHandle folder;
    private readonly Socket listener;
    private readonly GuardCallers callers;
    private readonly IReadOnlyDictionary<GuardOperation, GuardHandler> handlers;
    private readonly TimeSpan messageLimit;
    private readonly CallerSlots slots = new(ConnectionsPerCaller);
    private readonly CancellationTokenSource stopping = new();
    private readonly HashSet<Task> serving = [];
    private readonly Task accepting;

    private GuardFrontDoor(SafeFileHandle folder, Socket listener, GuardCallers callers,
        IReadOnlyDictionary<GuardOperation, GuardHandler> handlers, TimeSpan messageLimit)
    {
        this.folder = folder;
        this.listener = listener;
        this.callers = callers;
        this.handlers = handlers;
        this.messageLimit = messageLimit;
        accepting = Accept();
    }

    /// <summary>Opens the entrance, or throws <see cref="IOException"/> when any part of it cannot be trusted.</summary>
    internal static GuardFrontDoor Open(string directory, GuardCallers callers,
        IReadOnlyDictionary<GuardOperation, GuardHandler> handlers, TimeSpan? messageLimit = null)
    {
        if (!callers.Valid) throw Refused();
        var folder = PosixPrivateStorage.OpenDirectory(directory, requirePrivate: false);
        Socket? listener = null;
        try
        {
            // The shared check accepts a root-owned sticky folder such as /tmp. Here anyone could take the name first.
            if ((File.GetUnixFileMode(folder) & WritableByOthers) != 0 || !PosixPrivateStorage.TryLock(folder)) throw Refused();
            var path = Path.Combine(directory, SocketName);
            File.Delete(path); // Only root and the guard can write here, and the lock shows that no other guard is running.
            listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(path));
            File.SetUnixFileMode(path, Everyone);
            listener.Listen(64);
            return new(folder, listener, callers, handlers, messageLimit ?? TimeSpan.FromSeconds(5));
        }
        catch (Exception error)
        {
            listener?.Dispose();
            folder.Dispose();
            if (error is SocketException or UnauthorizedAccessException or ArgumentException) throw Refused();
            throw;
        }
    }

    private async Task Accept()
    {
        await Task.Yield();
        while (!stopping.IsCancellationRequested)
        {
            Socket connection;
            try { connection = await listener.AcceptAsync(stopping.Token); }
            catch (OperationCanceledException) { return; }
            catch (SocketException)
            {
                // For example, no free descriptors. Wait a little instead of failing or spinning.
                try { await Task.Delay(100, stopping.Token); } catch (OperationCanceledException) { return; }
                continue;
            }
            // Only a known account with a free place gets a task, so a flood of connections cannot pile up in the guard.
            if (Enter(connection) is not { } caller)
            {
                connection.Dispose();
                continue;
            }
            var task = Serve(connection, caller);
            lock (serving) serving.Add(task);
            _ = task.ContinueWith(done => { lock (serving) serving.Remove(done); }, TaskScheduler.Default);
        }
    }

    private GuardCaller? Enter(Socket connection)
    {
        try
        {
            if (PeerIdentity.User(connection) is not { } user || callers.Identify(user) is not { } caller) return null;
            if (slots.TryEnter(caller)) return caller;
            connection.Blocking = false; // The short answer fits into a new connection. Nobody waits for a caller here.
            connection.Send(Frame(GuardReply.Refused(GuardRefusal.Busy)));
        }
        catch (SocketException) { }
        return null;
    }

    private async Task Serve(Socket connection, GuardCaller caller)
    {
        await Task.Yield();
        using (connection)
        {
            try
            {
                var reply = await Answer(caller, await Receive(connection));
                using var tunnel = reply.Tunnel;
                await Send(connection, reply);
                if (tunnel is not null) await tunnel.RunAsync(connection, stopping.Token);
            }
            catch (Exception error) when (error is SocketException or EndOfStreamException or OperationCanceledException) { }
            finally { slots.Leave(caller); }
        }
    }

    private async Task<GuardReply> Answer(GuardCaller caller, GuardRequest? request)
    {
        if (request is null) return GuardReply.Refused(GuardRefusal.InvalidRequest);
        if (!GuardCallers.MayAsk(caller, request.Operation)) return GuardReply.Refused(GuardRefusal.NotPermitted);
        if (!handlers.TryGetValue(request.Operation, out var handler)) return GuardReply.Refused(GuardRefusal.Unavailable);
        try { return await handler(request, stopping.Token); }
        catch (Exception error)
        {
            // The message could contain private data, so only the kind of failure is recorded.
            if (error is not OperationCanceledException)
                Console.Error.WriteLine($"Credential guard operation {request.Operation} failed: {error.GetType().Name}.");
            return GuardReply.Refused(GuardRefusal.Unavailable);
        }
    }

    // One time limit covers the whole request, so sending it slowly does not extend it.
    private async Task<GuardRequest?> Receive(Socket connection)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
        limit.CancelAfter(messageLimit);
        var length = new byte[4];
        await Fill(connection, length, limit.Token);
        var size = BinaryPrimitives.ReadUInt32BigEndian(length);
        if (size == 0 || size > GuardMessages.MaximumBytes) return null;
        var message = new byte[size];
        await Fill(connection, message, limit.Token);
        return GuardMessages.ReadRequest(message);
    }

    private static async Task Fill(Socket connection, Memory<byte> buffer, CancellationToken token)
    {
        while (!buffer.IsEmpty)
        {
            var count = await connection.ReceiveAsync(buffer, token);
            if (count == 0) throw new EndOfStreamException();
            buffer = buffer[count..];
        }
    }

    private async Task Send(Socket connection, GuardReply reply)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
        limit.CancelAfter(messageLimit);
        var frame = Frame(reply);
        for (var sent = 0; sent < frame.Length;) sent += await connection.SendAsync(frame.AsMemory(sent), limit.Token);
    }

    private static byte[] Frame(GuardReply reply)
    {
        var message = GuardMessages.Write(reply);
        var frame = new byte[message.Length + 4];
        BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)message.Length);
        message.CopyTo(frame, 4);
        return frame;
    }

    public async ValueTask DisposeAsync()
    {
        await stopping.CancelAsync();
        await accepting;
        Task[] remaining;
        lock (serving) remaining = [.. serving];
        await Task.WhenAll(remaining);
        listener.Dispose(); // Also removes the socket's file.
        folder.Dispose();
        stopping.Dispose();
    }

    private static IOException Refused() => new("The credential guard's private socket cannot be opened safely.");
}
