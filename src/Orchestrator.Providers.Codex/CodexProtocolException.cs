namespace Orchestrator.Providers.Codex;

public enum CodexProtocolError
{
    StartFailed,
    InvalidMessage,
    InvalidPayload,
    RemoteError,
    RequestTimedOut,
    ConnectionLost,
    ProcessExited,
    Closed
}

public sealed class CodexProtocolException : Exception
{
    internal CodexProtocolException(
        CodexProtocolError kind, string message, long? rpcCode = null, int? exitCode = null)
        : base(message)
    {
        Kind = kind;
        RpcCode = rpcCode;
        ExitCode = exitCode;
    }

    public CodexProtocolError Kind { get; }
    public long? RpcCode { get; }
    public int? ExitCode { get; }
}
