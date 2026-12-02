namespace Orchestrator.Providers.Codex;

public sealed record CodexOptions
{
    /// <summary>A trusted executable path or a command resolved from the host PATH.</summary>
    public string ExecutablePath { get; init; } = "codex";
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan ExecutionTimeout { get; init; } = TimeSpan.FromMinutes(10);
    public TimeSpan ShutdownTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Local clock for app-server message receipts.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ExecutablePath);
        ArgumentNullException.ThrowIfNull(TimeProvider);
        ValidateTimeout(RequestTimeout, nameof(RequestTimeout));
        ValidateTimeout(ExecutionTimeout, nameof(ExecutionTimeout));
        ValidateTimeout(ShutdownTimeout, nameof(ShutdownTimeout));
    }

    internal static void ValidateTimeout(TimeSpan timeout, string parameter)
    {
        if (timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(parameter);
    }
}
