namespace Confluxor.Persistence.PostgreSql;

/// <summary>Identifies the failed portable runtime check without exposing database details.</summary>
public sealed class PostgreSqlRuntimeBoundaryException : InvalidOperationException
{
    internal PostgreSqlRuntimeBoundaryException(bool sessionRejected)
        : base("The portable PostgreSQL runtime boundary could not be verified.")
    {
        SessionRejected = sessionRejected;
    }

    public bool SessionRejected { get; }
}
