using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Orchestrator.Providers.Codex;

internal interface ICodexRpc
{
    event Action<string, JsonElement, DateTimeOffset>? NotificationReceived;

    /// <summary>Projects a response on the reader before dispatching subsequent notifications.</summary>
    Task<T> RequestAsync<T>(
        string method, object? parameters, Func<JsonElement, T> project, CancellationToken cancellationToken) =>
        RequestAsync(method, parameters, (result, _) => project(result), cancellationToken);

    Task<T> RequestAsync<T>(
        string method, object? parameters, Func<JsonElement, DateTimeOffset, T> project, CancellationToken cancellationToken);
}

internal sealed class CodexJsonRpcClient : ICodexRpc, IAsyncDisposable
{
    private readonly Process process;
    private readonly CodexOptions options;
    private readonly ILogger logger;
    private readonly CancellationTokenSource lifetime = new();
    private readonly CancellationToken lifetimeToken;
    private readonly SemaphoreSlim writeLock = new(1);
    private readonly ConcurrentDictionary<long, IPendingRequest> pending = new();
    private readonly Lock disposeLock = new();
    private readonly Task reader;
    private readonly Task stderr;
    private readonly Task exitMonitor;
    private Task? shutdown;
    private CodexProtocolException? terminal;
    private long nextId;

    private CodexJsonRpcClient(Process process, CodexOptions options, ILogger logger)
    {
        this.process = process;
        this.options = options;
        this.logger = logger;
        lifetimeToken = lifetime.Token;
        stderr = DrainStderrAsync();
        reader = ReadAsync();
        exitMonitor = MonitorExitAsync();
    }

    public event Action<string, JsonElement, DateTimeOffset>? NotificationReceived;

    internal static async Task<CodexJsonRpcClient> ConnectAsync(
        CodexOptions options, ILogger logger, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var startInfo = CodexProcess.CreateStartInfo(options.ExecutablePath);
        startInfo.ArgumentList.Add("app-server");
        startInfo.ArgumentList.Add("--listen");
        startInfo.ArgumentList.Add("stdio://");
        CodexProcess.AddSubscriptionConfiguration(startInfo);
        var process = CodexProcess.Start(startInfo);
        var client = new CodexJsonRpcClient(process, options, logger);

        try
        {
            await client.RequestAsync(
                "initialize",
                new
                {
                    clientInfo = new
                    {
                        name = "engineering_orchestrator",
                        title = "Engineering Orchestrator",
                        version = "0.1.0"
                    },
                    capabilities = new { explicitGatewayOauth = true }
                },
                result =>
                {
                    _ = CodexJson.RequiredString(result, "userAgent");
                    _ = CodexJson.RequiredString(result, "platformFamily");
                    _ = CodexJson.RequiredString(result, "platformOs");
                    _ = CodexJson.Required(result, "codexHome", JsonValueKind.String);
                    return true;
                },
                cancellationToken).ConfigureAwait(false);
            using var writeTimeout = new CancellationTokenSource(options.RequestTimeout);
            using var writeCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                writeTimeout.Token, cancellationToken, client.lifetimeToken);
            try
            {
                await client.WriteAsync(new { method = "initialized" }, writeCancellation.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw Volatile.Read(ref client.terminal) ?? TimedOut();
            }

            logger.LogInformation("Codex app-server initialized");
            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public Task<T> RequestAsync<T>(
        string method, object? parameters, Func<JsonElement, T> project, CancellationToken cancellationToken) =>
        RequestAsync(method, parameters, (result, _) => project(result), cancellationToken);

    public async Task<T> RequestAsync<T>(
        string method, object? parameters, Func<JsonElement, DateTimeOffset, T> project, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfClosed();
        using var timeout = new CancellationTokenSource(options.RequestTimeout);
        using var writeCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            timeout.Token, cancellationToken, lifetimeToken);
        using var waitCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            timeout.Token, cancellationToken);
        var id = Interlocked.Increment(ref nextId);
        var request = new PendingRequest<T>(project);
        pending[id] = request;

        try
        {
            var envelope = new Dictionary<string, object?> { ["id"] = id, ["method"] = method };
            if (parameters is not null)
                envelope["params"] = parameters;

            await WriteAsync(envelope, writeCancellation.Token).ConfigureAwait(false);
            logger.LogDebug("Sent Codex app-server request {RequestId}", id);
            return await request.Task.WaitAsync(waitCancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (timeout.IsCancellationRequested)
                throw TimedOut();

            ThrowIfClosed();
            throw;
        }
        finally
        {
            pending.TryRemove(id, out _);
            request.Abandon();
            // A write failure or cancellation may win the race with a failed response.
            if (request.Task.IsFaulted)
                _ = request.Task.Exception;
        }
    }

    private async Task WriteAsync(object message, CancellationToken cancellationToken)
    {
        var line = JsonSerializer.Serialize(message);
        await writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfClosed();
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await process.StandardInput.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // An interrupted write may have left a partial JSONL frame on the pipe.
                EndConnection(new(CodexProtocolError.ConnectionLost, "A Codex app-server write was interrupted."));
                throw;
            }
            catch (IOException)
            {
                var failure = new CodexProtocolException(
                    CodexProtocolError.ConnectionLost, "Could not write to the Codex app-server.");
                throw EndConnection(failure);
            }
        }
        finally
        {
            writeLock.Release();
        }
    }

    private async Task ReadAsync()
    {
        try
        {
            while (await process.StandardOutput.ReadLineAsync(lifetimeToken).ConfigureAwait(false) is { } line)
            {
                var receivedAt = options.TimeProvider.GetUtcNow();
                using var document = JsonDocument.Parse(line);
                await DispatchAsync(document.RootElement, receivedAt).ConfigureAwait(false);
            }

            await CodexProcess.WaitForExitAsync(process, options.ShutdownTimeout).ConfigureAwait(false);
            EndConnection(ProcessExited());
        }
        catch (JsonException)
        {
            EndConnection(InvalidMessage());
        }
        catch (CodexProtocolException failure)
        {
            EndConnection(failure);
        }
        catch (OperationCanceledException) when (lifetimeToken.IsCancellationRequested)
        {
            // Closing the connection interrupts the reader and any in-flight writes.
        }
        catch (Exception error) when (error is IOException or OperationCanceledException)
        {
            EndConnection(new(CodexProtocolError.ConnectionLost, "Codex app-server stdout closed unexpectedly."));
        }
    }

    private async Task DispatchAsync(JsonElement message, DateTimeOffset receivedAt)
    {
        if (message.ValueKind != JsonValueKind.Object)
            throw InvalidMessage();

        var hasId = message.TryGetProperty("id", out var id);
        var hasResult = message.TryGetProperty("result", out var result);
        var hasError = message.TryGetProperty("error", out var error);
        if (message.TryGetProperty("method", out var method))
        {
            if (method.ValueKind != JsonValueKind.String || hasResult || hasError)
                throw InvalidMessage();

            if (hasId)
            {
                if (!IsRequestId(id))
                    throw InvalidMessage();

                // This client only discovers metadata. It never grants server requests or approvals.
                using var timeout = new CancellationTokenSource(options.RequestTimeout);
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, lifetimeToken);
                await WriteAsync(new
                {
                    id,
                    error = new { code = -32601, message = "Client method not available" }
                }, cancellation.Token).ConfigureAwait(false);
                return;
            }

            message.TryGetProperty("params", out var parameters);
            try
            {
                NotificationReceived?.Invoke(method.GetString()!, parameters, receivedAt);
            }
            catch (CodexProtocolException failure) when (failure.Kind == CodexProtocolError.InvalidPayload)
            {
                logger.LogWarning("Discarded an invalid Codex app-server notification");
            }
            return;
        }

        if (!hasId || !IsRequestId(id) || hasResult == hasError)
            throw InvalidMessage();

        long? code = null;
        if (hasError)
        {
            if (error.ValueKind != JsonValueKind.Object
                || !error.TryGetProperty("code", out var rpcCode)
                || rpcCode.ValueKind != JsonValueKind.Number
                || !rpcCode.TryGetInt64(out var parsedCode)
                || !error.TryGetProperty("message", out var rpcMessage)
                || rpcMessage.ValueKind != JsonValueKind.String)
                throw InvalidMessage();

            code = parsedCode;
        }

        // Requests created by this client always have numeric IDs.
        if (id.ValueKind != JsonValueKind.Number || !pending.TryRemove(id.GetInt64(), out var request))
            return;

        if (code is long remoteCode)
            request.Fail(new(CodexProtocolError.RemoteError, "Codex app-server returned an RPC error.", remoteCode));
        else
            request.Complete(result, receivedAt);
    }

    private async Task DrainStderrAsync()
    {
        try
        {
            await CodexProcess.DrainAsync(process.StandardError, lifetimeToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (lifetimeToken.IsCancellationRequested)
        {
        }
        catch (IOException)
        {
            logger.LogDebug("Could not continue draining Codex app-server stderr");
        }
    }

    private async Task MonitorExitAsync()
    {
        await process.WaitForExitAsync().ConfigureAwait(false);
        try
        {
            // Allow buffered responses to arrive before failing outstanding requests.
            await reader.WaitAsync(options.ShutdownTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            EndConnection(ProcessExited());
        }
    }

    private CodexProtocolException ProcessExited() =>
        new(CodexProtocolError.ProcessExited, "Codex app-server exited.", exitCode: process.ExitCode);

    private CodexProtocolException EndConnection(CodexProtocolException failure)
    {
        var previous = Interlocked.CompareExchange(ref terminal, failure, null);
        if (previous is not null)
            return previous;

        foreach (var id in pending.Keys)
        {
            if (pending.TryRemove(id, out var request))
                request.Fail(failure);
        }

        lifetime.Cancel();
        if (failure.Kind != CodexProtocolError.Closed)
        {
            logger.LogWarning("Codex app-server connection ended with {Kind} and exit code {ExitCode}",
                failure.Kind, failure.ExitCode);
            CodexProcess.Kill(process);
        }

        return failure;
    }

    private void ThrowIfClosed()
    {
        if (Volatile.Read(ref terminal) is { } failure)
            throw failure;
    }

    private static CodexProtocolException InvalidMessage() =>
        new(CodexProtocolError.InvalidMessage, "Codex app-server sent an invalid JSON-RPC message.");

    private static CodexProtocolException TimedOut() =>
        new(CodexProtocolError.RequestTimedOut, "The Codex app-server request timed out.");

    private static bool IsRequestId(JsonElement id) =>
        id.ValueKind == JsonValueKind.String || (id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out _));

    public ValueTask DisposeAsync()
    {
        lock (disposeLock)
            return new ValueTask(shutdown ??= ShutdownAsync());
    }

    private async Task ShutdownAsync()
    {
        EndConnection(new(CodexProtocolError.Closed, "The Codex app-server connection was closed."));
        try
        {
            await writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                CodexProcess.CloseInput(process.StandardInput);
            }
            finally
            {
                writeLock.Release();
            }

            try
            {
                await CodexProcess.WaitForExitAsync(process, options.ShutdownTimeout).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                CodexProcess.Kill(process);
                await CodexProcess.WaitForExitAsync(process, options.ShutdownTimeout).ConfigureAwait(false);
            }

            await Task.WhenAll(reader, stderr, exitMonitor).ConfigureAwait(false);
        }
        finally
        {
            process.StandardOutput.Dispose();
            process.StandardError.Dispose();
            process.Dispose();
            lifetime.Dispose();
        }
    }

    private interface IPendingRequest
    {
        void Complete(JsonElement result, DateTimeOffset receivedAt);
        void Fail(CodexProtocolException error);
    }

    private sealed class PendingRequest<T>(Func<JsonElement, DateTimeOffset, T> project) : IPendingRequest
    {
        private readonly TaskCompletionSource<T> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task<T> Task => completion.Task;

        internal void Abandon() => completion.TrySetCanceled();

        public void Complete(JsonElement result, DateTimeOffset receivedAt)
        {
            try
            {
                completion.TrySetResult(project(result, receivedAt));
            }
            catch (Exception error)
            {
                completion.TrySetException(error);
            }
        }

        public void Fail(CodexProtocolException error) => completion.TrySetException(error);
    }
}
