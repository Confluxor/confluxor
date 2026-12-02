namespace Orchestrator.Persistence.PostgreSql;

/// <summary>Sanitised repository failure. A failed commit acknowledgement requires state inspection.</summary>
public sealed class PostgreSqlPersistenceException : Exception
{
    internal PostgreSqlPersistenceException(bool commitMayHaveSucceeded)
        : base(commitMayHaveSucceeded
            ? "The PostgreSQL persistence commit was not confirmed."
            : "The PostgreSQL persistence operation failed.")
    {
        CommitMayHaveSucceeded = commitMayHaveSucceeded;
    }

    public bool CommitMayHaveSucceeded { get; }
}
