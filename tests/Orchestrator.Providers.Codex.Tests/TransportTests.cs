using System.Text.Json;
using Microsoft.Extensions.Logging;
using Orchestrator.Providers.Codex;

internal static class TransportTests
{
    internal static async Task CorrelatesConcurrentResponses()
    {
        await using var client = await TestData.ConnectAsync();
        var calls = Enumerable.Range(0, 24).Select(value => Task.Run(() =>
            Request(client, "batch", new { value }, response => response.GetInt32()))).ToArray();
        Check.Sequence(Enumerable.Range(0, 24), await Task.WhenAll(calls));
        Check.Equal("correlated", await Request(client, "echo", "correlated", ReadString));
    }

    internal static async Task RejectsMalformedJson()
    {
        await using var client = await TestData.ConnectAsync();
        var error = await Check.ThrowsAsync<CodexProtocolException>(() => Request(client, "malformed", null, ReadString));
        Check.Equal(CodexProtocolError.InvalidMessage, error.Kind);
        var future = await Check.ThrowsAsync<CodexProtocolException>(() => Request(client, "echo", "payload", ReadString));
        Check.Equal(CodexProtocolError.InvalidMessage, future.Kind);
    }

    internal static async Task RejectsMalformedEnvelope()
    {
        await using var client = await TestData.ConnectAsync();
        var error = await Check.ThrowsAsync<CodexProtocolException>(() => Request(client, "invalidEnvelope", null, ReadString));
        Check.Equal(CodexProtocolError.InvalidMessage, error.Kind);
    }

    internal static async Task ReportsRemoteErrorAndRejectsServerRequests()
    {
        var logger = new FixtureLogger();
        await using var client = await TestData.ConnectAsync(logger: logger);
        var error = await Check.ThrowsAsync<CodexProtocolException>(() => Request(client, "remoteError", null, ReadString));
        Check.Equal(CodexProtocolError.RemoteError, error.Kind);
        Check.Equal(-32042L, error.RpcCode);
        Check.Equal(false, error.ToString().Contains("fixture private detail", StringComparison.Ordinal));
        Check.Equal(true, await Request(client, "approval", null, value => value.GetBoolean()));
        Check.Equal(false, logger.Messages.Any(message => message.Contains("fixture private detail", StringComparison.Ordinal)));
    }

    internal static async Task ReportsUnexpectedProcessExit()
    {
        await using var client = await TestData.ConnectAsync();
        var pending = Request(client, "hold", null, ReadString);
        var exit = Request(client, "exit", null, ReadString);
        foreach (var request in new[] { pending, exit })
        {
            var error = await Check.ThrowsAsync<CodexProtocolException>(() => request);
            Check.Equal(CodexProtocolError.ProcessExited, error.Kind);
            Check.Equal(23, error.ExitCode);
        }
    }

    internal static async Task CancelsRequestAndIgnoresLateResponse()
    {
        await using var client = await TestData.ConnectAsync();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.NotificationReceived += (method, _, _) =>
        {
            if (method == "fixture/held")
                held.TrySetResult();
        };
        using var cancellation = new CancellationTokenSource();
        var request = Request(client, "hold", null, ReadString, cancellation.Token);
        await held.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cancellation.CancelAsync();
        await Check.ThrowsAsync<OperationCanceledException>(() => request);
        Check.Equal(true, await Request(client, "release", null, value => value.GetBoolean()));
        Check.Equal("next", await Request(client, "echo", "next", ReadString));
    }

    internal static async Task TimesOutRequestWithoutClosingConnection()
    {
        var options = TestData.Options() with { RequestTimeout = TimeSpan.FromMilliseconds(750) };
        await using var client = await TestData.ConnectAsync(options);
        var error = await Check.ThrowsAsync<CodexProtocolException>(() => Request(client, "hold", null, ReadString));
        Check.Equal(CodexProtocolError.RequestTimedOut, error.Kind);
        Check.Equal(true, await Request(client, "release", null, value => value.GetBoolean()));
    }

    internal static async Task ShutsDownViaEof()
    {
        using var directory = new TestDirectory();
        var marker = Path.Combine(directory.Path, "shutdown");
        await using var client = await TestData.ConnectAsync();
        Check.Equal(true, await Request(client, "markOnEof", marker, value => value.GetBoolean()));
        await client.DisposeAsync();
        Check.Equal("stdin closed", await File.ReadAllTextAsync(marker));
        var error = await Check.ThrowsAsync<CodexProtocolException>(() => Request(client, "echo", null, ReadString));
        Check.Equal(CodexProtocolError.Closed, error.Kind);
    }

    internal static async Task ReportsMissingExecutable()
    {
        using var directory = new TestDirectory();
        var options = TestData.Options() with { ExecutablePath = Path.Combine(directory.Path, "missing") };
        var error = await Check.ThrowsAsync<CodexProtocolException>(() => TestData.ConnectAsync(options));
        Check.Equal(CodexProtocolError.StartFailed, error.Kind);
    }

    private static Task<T> Request<T>(CodexJsonRpcClient client, string method, object? parameters,
        Func<JsonElement, T> project, CancellationToken cancellationToken = default) =>
        client.RequestAsync(method, parameters, project, cancellationToken);

    private static string? ReadString(JsonElement value) => value.GetString();

    private sealed class FixtureLogger : ILogger
    {
        internal System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Enqueue(formatter(state, exception));
    }
}
