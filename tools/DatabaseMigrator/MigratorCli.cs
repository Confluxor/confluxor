using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

namespace EngineeringOrchestrator.DatabaseMigrator;

internal static class MigratorCli
{
    internal static async Task<int> RunAsync(string[] args, Func<CancellationToken, Task<string?>> readPassword,
        Func<PostgreSqlConnectionPurpose, MigrationRequest, MigrationCatalog, string, CancellationToken, Task<MigrationResult>> execute,
        TextWriter output, TextWriter error, CancellationToken token)
    {
        var invalid = Parse(args, out var purpose, out var request);
        if (invalid != MigrationError.None)
        {
            await WriteErrorAsync(error, invalid.ToString());
            return 2;
        }

        MigrationCatalog catalog;
        try
        {
            catalog = MigrationCatalog.LoadEmbedded();
        }
        catch (Exception)
        {
            await WriteErrorAsync(error, nameof(MigrationError.InvalidCatalog));
            return 2;
        }

        string? password;
        try
        {
            token.ThrowIfCancellationRequested();
            password = await readPassword(token);
            if (password?.Length != 64 || password.Any(c => !char.IsAsciiHexDigit(c)))
            {
                await WriteErrorAsync(error, "InvalidCredentialInput");
                return 3;
            }
        }
        catch (OperationCanceledException)
        {
            await WriteErrorAsync(error, token.IsCancellationRequested ? nameof(MigrationError.Cancelled) : nameof(MigrationError.Timeout));
            return 3;
        }
        catch (Exception)
        {
            await WriteErrorAsync(error, "CredentialInputFailure");
            return 3;
        }

        MigrationResult result;
        try
        {
            result = await execute(purpose, request!, catalog, password, token);
        }
        catch (OperationCanceledException)
        {
            result = new(MigrationError.Cancelled);
        }
        catch (Exception)
        {
            result = new(MigrationError.ExecutionFailure);
        }

        return await WriteResultAsync(result, output, error);
    }

    internal static async Task<int> WriteResultAsync(MigrationResult result, TextWriter output, TextWriter error)
    {
        var report = JsonSerializer.Serialize(new
        {
            error = result.Error.ToString(),
            infrastructure = result.Infrastructure?.ToString(),
            applied = result.Plan?.Applied,
            pending = result.Plan?.Pending.Select(migration => new { migration.Id, migration.Name, migration.Checksum }),
            committed = result.Committed.IsDefault ? [] : result.Committed,
            failedMigrationId = result.FailedMigrationId,
            cleanupUncertain = result.CleanupUncertain,
            detail = result.Detail
        });
        await (result.Error == MigrationError.None ? output : error).WriteLineAsync(report);
        return result.Error == MigrationError.None ? 0 : 1;
    }

    internal static MigrationError Parse(string[] args, out PostgreSqlConnectionPurpose purpose, out MigrationRequest? request)
    {
        purpose = default;
        request = null;
        if (args.Length == 0)
            return MigrationError.InvalidRequest;

        var action = args[0] switch
        {
            "status" => MigrationAction.Status,
            "validate" => MigrationAction.Validate,
            "plan" => MigrationAction.Plan,
            "apply" => MigrationAction.Apply,
            _ => (MigrationAction?)null
        };
        if (action is null)
            return MigrationError.InvalidRequest;

        var environmentSet = false;
        var allowMigration = false;
        var allowProduction = false;
        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--environment" when !environmentSet && i + 1 < args.Length:
                    purpose = args[++i] switch
                    {
                        "test" => PostgreSqlConnectionPurpose.TestMigration,
                        "production" => PostgreSqlConnectionPurpose.ProductionMigration,
                        _ => default
                    };
                    if (purpose is not (PostgreSqlConnectionPurpose.TestMigration or PostgreSqlConnectionPurpose.ProductionMigration))
                        return MigrationError.InvalidRequest;
                    environmentSet = true;
                    break;
                case "--allow-migration" when !allowMigration:
                    allowMigration = true;
                    break;
                case "--allow-production" when !allowProduction:
                    allowProduction = true;
                    break;
                default:
                    return MigrationError.InvalidRequest;
            }
        }

        if (!environmentSet)
            return MigrationError.InvalidRequest;

        request = new(action.Value, allowMigration, allowProduction);
        return request.Validate(purpose);
    }

    internal static async Task<string?> ReadCredentialAsync(Stream input, CancellationToken token)
    {
        var bytes = new byte[66]; // 64 hex characters and one optional CRLF.
        try
        {
            var length = 0;
            while (length < bytes.Length)
            {
                var read = await input.ReadAsync(bytes.AsMemory(length, 1), token);
                if (read == 0 || bytes[length] == (byte)'\n')
                    break;
                length++;
            }

            if (length == 65 && bytes[64] == (byte)'\r' && bytes[65] == (byte)'\n')
                length--;
            return length == 64 ? Encoding.ASCII.GetString(bytes, 0, length) : null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    internal static async Task<MigrationResult> RunDatabaseAsync(PostgreSqlConnectionPurpose purpose,
        MigrationRequest request, MigrationCatalog catalog, string password, CancellationToken token)
    {
        var (database, login) = PostgreSqlDeploymentIdentity.Legacy.GetConnectionIdentity(purpose);
        var options = new PostgreSqlConnectionOptions(purpose, PostgreSqlTlsMode.DisableOnLoopback)
        {
            Host = "127.0.0.1",
            Database = database,
            Username = login,
            ApplicationName = "EngineeringOrchestrator.DatabaseMigrator"
        };

        await using var source = new PostgreSqlConnectionSource(options, password);
        return await new MigrationRunner(catalog).RunAsync(source, request, token);
    }

    private static Task WriteErrorAsync(TextWriter error, string code) =>
        error.WriteLineAsync(JsonSerializer.Serialize(new { error = code }));
}
