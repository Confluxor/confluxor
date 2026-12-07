using System.Data.Common;
using System.Text.Json;
using System.Transactions;
using Npgsql;

namespace Orchestrix.Persistence.PostgreSql;

/// <summary>Sanitised repository failure. A failed commit acknowledgement requires state inspection.</summary>
public sealed class PostgreSqlPersistenceException : DbException
{
    internal PostgreSqlPersistenceException(string operation, Exception failure, bool commitMayHaveSucceeded)
        : this(operation, Classify(failure), commitMayHaveSucceeded && failure is not PostgresException
            { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected })
    {
        IsTransient = !CommitMayHaveSucceeded && failure is
            (DbException { IsTransient: true } or TimeoutException or
             PostgresException { SqlState: PostgresErrorCodes.AdminShutdown or PostgresErrorCodes.CrashShutdown });
    }

    private PostgreSqlPersistenceException(string operation, (string Category, string? SqlState) classification, bool commitMayHaveSucceeded)
        : base(commitMayHaveSucceeded
            ? "The PostgreSQL persistence commit was not confirmed."
            : "The PostgreSQL persistence operation failed.")
    {
        Operation = operation;
        (Category, SqlState) = classification;
        CommitMayHaveSucceeded = commitMayHaveSucceeded;
    }

    public bool CommitMayHaveSucceeded { get; }
    public override bool IsTransient { get; }
    internal string Operation { get; }
    internal string Category { get; }
    public override string? SqlState { get; }

    internal static (string Category, string? SqlState) Classify(Exception failure) => failure switch
    {
        PostgreSqlPersistenceException error => (error.Category, error.SqlState),
        PostgresException error => ("postgresql", AllowSqlState(error.SqlState)),
        TimeoutException or NpgsqlException { InnerException: TimeoutException } => ("timeout", null),
        NpgsqlException => ("connection_or_driver", null),
        OperationCanceledException => ("cancelled", null),
        JsonException or InvalidCastException or FormatException or OverflowException => ("data_mapping", null),
        TransactionException => ("transaction", null),
        _ => ("assertion_or_state", null)
    };

    private static string? AllowSqlState(string state) => state switch
    {
        "08000" or "08001" or "08003" or "08004" or "08006" or "08P01" or
        "22003" or "22007" or "22008" or "22021" or "22023" or "22P02" or
        "23502" or "23503" or "23505" or "23514" or "25006" or "25P02" or "28000" or "28P01" or
        "40001" or "40P01" or "42601" or "42501" or "42702" or "42703" or "42804" or
        "42883" or "42P01" or "42P10" or "42P18" or "55P03" or "57014" or "57P01" => state,
        _ => null
    };
}
