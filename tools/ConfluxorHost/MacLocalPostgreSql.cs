using System.Net.Sockets;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Npgsql;
using static Confluxor.Host.MacLocalInstallation;

namespace Confluxor.Host;

internal static class MacLocalPostgreSql
{
    private const string Loopback = "127.0.0.1";
    private const string Admin = "confluxor_cluster_admin";
    private const UnixFileMode DirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private static readonly PostgreSqlDeploymentIdentity Identity = PostgreSqlDeploymentIdentity.Orchestrix;
    private static string RuntimeCredential(bool rehearsal) => rehearsal ? "test-runtime" : "production-runtime";
    private static string MigrationCredential(bool rehearsal) => rehearsal ? "test-migration" : "production-migration";

    internal static bool HasPostmasterFile(string directory)
    {
        var file = new FileInfo(Path.Combine(directory, "postmaster.pid"));
        return file.Exists || file.LinkTarget is not null;
    }

    internal static int? ReadPostmasterPid(string directory, int port)
    {
        var state = ReadPostmasterFile(directory);
        return state is null ? null : ParsePostmasterPid(state, directory, port);
    }

    private static string? ReadPostmasterFile(string directory)
    {
        if (!HasPostmasterFile(directory)) return null;
        var path = Path.Combine(directory, "postmaster.pid");
        Span<byte> data = stackalloc byte[8193];
        try
        {
            if (new FileInfo(path).Length == 0) return null;
            var length = PostgreSqlMountedCredential.ReadListenerKey(path, data);
            return System.Text.Encoding.UTF8.GetString(data[..length]);
        }
        catch (Exception error) when ((error is IOException or InvalidOperationException) && !HasPostmasterFile(directory))
        { return null; }
    }

    internal static async Task WaitForPostmasterReady(string directory, int port, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            while (true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                var state = ReadPostmasterFile(directory);
                if (state?.Split('\n') is { Length: >= 9 } lines &&
                    lines[7].TrimEnd() == "ready")
                {
                    _ = ParsePostmasterPid(state, directory, port);
                    return;
                }
                await Task.Delay(100, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new LocalSetupException("The private PostgreSQL postmaster did not report ready. Inspect the PostgreSQL service log in the selected local profile before retrying.");
        }
    }

    internal static int ParsePostmasterPid(string value, string directory, int port)
    {
        var lines = value.Split('\n');
        if (lines.Length < 5 || !int.TryParse(lines[0], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ||
            pid <= 1 || lines[1] != directory ||
            !int.TryParse(lines[3], NumberStyles.None, CultureInfo.InvariantCulture, out var actualPort) || actualPort != port)
            throw new LocalSetupException("The PostgreSQL PID file does not identify the prepared private cluster. Preserve it for diagnosis.");
        return pid;
    }

    internal static async Task RequestSmartShutdown(string bin, string directory, CancellationToken token)
    {
        var tool = Path.Combine(bin, "pg_ctl");
        if (!File.Exists(tool) || await Process(tool, ["-D", directory, "-m", "smart", "-t", "30", "-w", "stop"], token)
            is not { Code: 0 })
            throw new LocalSetupException("PostgreSQL did not complete smart shutdown. Preserve the cluster and inspect its private log.");
    }

    internal static async Task<string> Find(string? bin, CancellationToken token)
    {
        bin ??= "/opt/homebrew/opt/postgresql@17/bin";
        if (!PostgreSqlMountedCredential.ValidDirectory(bin) || !Directory.Exists(bin) ||
            bin.Any(character => character is '"' or '\'' or '\\'))
            throw new LocalSetupException("PostgreSQL 17 was not found. Install the approved PostgreSQL 17 distribution or supply its absolute bin directory.");
        foreach (var tool in new[] { "postgres", "initdb", "pg_ctl", "psql" })
        {
            var executable = Path.Combine(bin, tool);
            if (!File.Exists(executable))
                throw new LocalSetupException("The selected PostgreSQL 17 binary directory is incomplete.");
            var (code, version) = await Process(executable, ["--version"], token);
            if (code != 0 || !version.StartsWith($"{tool} (PostgreSQL) 17.", StringComparison.Ordinal))
                throw new LocalSetupException("The selected executable is not PostgreSQL 17.");
        }
        return bin;
    }

    [SupportedOSPlatform("macos")]
    internal static async Task Prepare(string root, string bin, int port, CancellationToken token, bool rehearsal = false)
    {
        var roles = rehearsal ? Identity.Test : Identity.Production;
        var connectionLimit = rehearsal ? 10 : 20;
        var directory = Path.Combine(root, "postgres");
        var runtime = Path.Combine(root, "runtime");
        var migration = Path.Combine(root, "migration");
        Directory.CreateDirectory(runtime, DirectoryMode);
        Directory.CreateDirectory(migration, DirectoryMode);
        var runtimePassword = RandomSecret();
        var migrationPassword = RandomSecret();
        WritePrivate(Path.Combine(runtime, RuntimeCredential(rehearsal)), runtimePassword);
        WritePrivate(Path.Combine(migration, MigrationCredential(rehearsal)), migrationPassword);
        var adminPassword = RandomSecret();
        var bootstrapPassword = Path.Combine(root, "bootstrap-password");
        var bootstrapPassfile = Path.Combine(root, "bootstrap-passfile");
        var hba = Path.Combine(directory, "pg_hba.conf");
        var logfile = Path.Combine(root, "postgres-setup.log");
        var startAttempted = false;
        try
        {
            WritePrivate(bootstrapPassword, adminPassword + "\n");
            WritePrivate(bootstrapPassfile, FormattableString.Invariant($"{Loopback}:{port}:*:{Admin}:{adminPassword}\n"));
            WritePrivate(logfile, "");
            await Command("initdb",
                ["--pgdata", directory, "--username", Admin, "--no-locale", "--encoding=UTF8",
                    "--auth-local=reject", "--auth-host=scram-sha-256", "--data-checksums", "--pwfile", bootstrapPassword],
                "PostgreSQL could not initialize its new private cluster.");
            File.Delete(bootstrapPassword);
            File.AppendAllText(Path.Combine(directory, "postgresql.conf"), FormattableString.Invariant($"""

                listen_addresses = '{Loopback}'
                port = {port}
                unix_socket_directories = ''
                ssl = on
                ssl_cert_file = '../postgres.pem'
                ssl_key_file = '../postgres.key'
                ssl_min_protocol_version = 'TLSv1.2'
                password_encryption = 'scram-sha-256'
                log_statement = 'none'
                log_min_error_statement = 'panic'
                """) + "\n");
            File.WriteAllText(hba, $"hostssl all {Admin} {Loopback}/32 scram-sha-256\n" + RuntimeHba());
            startAttempted = true;
            await Command("pg_ctl", ["-D", directory, "-l", logfile, "-t", "30", "-w", "start"],
                "The new private PostgreSQL cluster could not start. Inspect postgres-setup.log.");
            await Sql("postgres", $"""
                BEGIN;
                CREATE ROLE {roles.Owner} NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS;
                CREATE ROLE {roles.Migrator} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS CONNECTION LIMIT 3 PASSWORD '{migrationPassword}';
                CREATE ROLE {roles.Runtime} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS CONNECTION LIMIT {connectionLimit} PASSWORD '{runtimePassword}';
                GRANT {roles.Owner} TO {roles.Migrator} WITH ADMIN FALSE, INHERIT FALSE, SET TRUE;
                COMMIT;
                CREATE DATABASE {roles.Database} OWNER {roles.Owner} TEMPLATE template0 ALLOW_CONNECTIONS false;
                SET ROLE {roles.Owner};
                REVOKE ALL ON DATABASE {roles.Database} FROM PUBLIC;
                GRANT CONNECT ON DATABASE {roles.Database} TO {roles.Migrator}, {roles.Runtime};
                ALTER DATABASE {roles.Database} ALLOW_CONNECTIONS true;
                """);
            await Sql(roles.Database, $"""
                SET ROLE {roles.Owner};
                REVOKE ALL ON SCHEMA public FROM PUBLIC;
                """);
            // Keep a separately authenticated migration login and remove the setup administrator from runtime ingress.
            File.WriteAllText(hba, RuntimeHba());
            await Command("pg_ctl", ["-D", directory, "reload"], "PostgreSQL could not remove setup-only ingress.");
            await Migrate(root, port, token, rehearsal);
            await VerifyRuntime(root, port, token, wait: false, rehearsal: rehearsal);
        }
        finally
        {
            try
            {
                if (startAttempted && File.Exists(Path.Combine(directory, "postmaster.pid")))
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    var result = await Process(Path.Combine(bin, "pg_ctl"),
                        ["-D", directory, "-m", "fast", "-t", "30", "-w", "stop"], cleanup.Token);
                    if (result.Code != 0)
                        throw new LocalSetupException("The private setup database could not be confirmed stopped. Inspect postgres-setup.log and preserve the directory.");
                }
            }
            finally
            {
                File.Delete(bootstrapPassword);
                File.Delete(bootstrapPassfile);
            }
        }

        string RuntimeHba() =>
            $"hostssl {roles.Database} {roles.Migrator},{roles.Runtime} {Loopback}/32 scram-sha-256\n" +
            "local all all reject\nhost all all 0.0.0.0/0 reject\nhost all all ::/0 reject\n";

        async Task Command(string tool, string[] arguments, string failure)
        {
            if ((await Process(Path.Combine(bin, tool), arguments, token)).Code != 0)
                throw new LocalSetupException(failure);
        }

        async Task Sql(string database, string statement)
        {
            var environment = new Dictionary<string, string>
            {
                ["PGSSLMODE"] = "verify-full",
                ["PGSSLROOTCERT"] = Path.Combine(root, "postgres-ca.pem"),
                ["PGREQUIREAUTH"] = "scram-sha-256",
                ["PGPASSFILE"] = bootstrapPassfile,
                ["PGCONNECT_TIMEOUT"] = "5",
            };
            if ((await Process(Path.Combine(bin, "psql"), ["-Xwq", "-h", Loopback, "-p",
                    FormattableString.Invariant($"{port}"), "-U", Admin, "-d", database, "-v", "ON_ERROR_STOP=1", "-f", "-"],
                    token, statement, environment)).Code != 0)
                throw new LocalSetupException("PostgreSQL refused the fresh database or purpose-bound roles. Inspect postgres-setup.log.");
        }
    }

    private static async Task Migrate(string root, int port, CancellationToken token, bool rehearsal)
    {
        AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
        var purpose = rehearsal ? PostgreSqlConnectionPurpose.TestMigration : PostgreSqlConnectionPurpose.ProductionMigration;
        var password = PostgreSqlMountedCredential.Read(Path.Combine(root, "migration"), MigrationCredential(rehearsal), token);
        await using var source = new PostgreSqlConnectionSource(Options(root, port, purpose), password);
        var migrations = new MigrationRunner(MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1));
        var result = await migrations.RunAsync(source, new(MigrationAction.Apply, AllowMigration: true, AllowProduction: !rehearsal), token);
        if (result.Error != MigrationError.None)
            throw new LocalSetupException($"The isolated database migration stopped at {result.Error}. Preserve the private cluster before retrying.");
        result = await migrations.RunAsync(source, new(MigrationAction.Validate), token);
        if (result.Error != MigrationError.None)
            throw new LocalSetupException($"The isolated PostgreSQL migration lineage did not validate ({result.Error}). Preserve the private cluster.");
        if (result.Plan is null || result.Plan.Pending.Length != 0)
            throw new LocalSetupException("The isolated PostgreSQL migration plan is incomplete. Preserve the private cluster.");
    }

    internal static async Task VerifyRuntime(string root, int port, CancellationToken token, bool wait, bool rehearsal = false)
    {
        AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
        var purpose = rehearsal ? PostgreSqlConnectionPurpose.TestRuntime : PostgreSqlConnectionPurpose.ProductionRuntime;
        string password;
        try
        {
            password = PostgreSqlMountedCredential.Read(Path.Combine(root, "runtime"), RuntimeCredential(rehearsal), token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new LocalSetupException("PostgreSQL runtime credential custody could not be verified. Check the private runtime credential mount and its permissions.");
        }
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var source = new PostgreSqlConnectionSource(Options(root, port, purpose), password);
                await using var connection = await source.OpenConnectionAsync(token);
                return;
            }
            catch (Exception error) when (error is NpgsqlException or InvalidOperationException or SocketException or
                CryptographicException or AuthenticationException or IOException or UnauthorizedAccessException)
            {
                if (!wait || attempt == 9 || !ListenerUnavailable(error))
                    throw new LocalSetupException(RuntimeFailure(error));
                await Task.Delay(300, token);
            }
        }
    }

    internal static bool ListenerUnavailable(Exception error)
    {
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
            switch (cause)
            {
                case PostgresException server: return server.SqlState == "57P03";
                case AuthenticationException or CryptographicException: return false;
                case SocketException or TimeoutException or EndOfStreamException: return true;
            }
        return false;
    }

    internal static string RuntimeFailure(Exception error)
    {
        if (error is PostgreSqlRuntimeBoundaryException boundary)
            return boundary.SessionRejected
                ? "PostgreSQL refused the expected runtime session or role privileges. Preserve the private cluster for diagnosis."
                : "PostgreSQL rejected the expected portable catalog, schema grants or governance objects. Preserve the private cluster for diagnosis.";

        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
        {
            if (cause is AuthenticationException or CryptographicException)
                return "PostgreSQL TLS verification failed. Check the private PostgreSQL certificate and loopback trust anchor.";
            if (cause is PostgresException server)
                return server.SqlState switch
                {
                    "28000" or "28P01" => "PostgreSQL refused runtime authentication. Check the private role and credential mount.",
                    "42501" or "3D000" => "PostgreSQL refused access to the intended database. Check the private database and runtime grants.",
                    "57P03" => "PostgreSQL is not yet accepting runtime connections. Inspect the private PostgreSQL log.",
                    _ => "PostgreSQL returned an error during runtime verification. Inspect the private PostgreSQL log.",
                };
        }
        return ListenerUnavailable(error)
            ? "PostgreSQL did not accept a loopback connection. Inspect the PostgreSQL service log in the selected local profile for a launch or startup failure."
            : "PostgreSQL connection configuration or verification failed. Inspect the private PostgreSQL log and runtime profile.";
    }

    private static PostgreSqlConnectionOptions Options(string root, int port, PostgreSqlConnectionPurpose purpose)
    {
        var (database, user) = Identity.GetConnectionIdentity(purpose);
        return new(purpose, PostgreSqlTlsMode.VerifyFull, Identity, PostgreSqlMigrationLineage.PortableV1)
        {
            Host = Loopback, Port = port, Database = database, Username = user,
            RootCertificateFile = Path.Combine(root, "postgres-ca.pem"), ConnectionTimeoutSeconds = 2,
            RequireDecisionRetention = purpose is PostgreSqlConnectionPurpose.ProductionRuntime or PostgreSqlConnectionPurpose.TestRuntime,
            RequireGovernanceArchive = purpose is PostgreSqlConnectionPurpose.ProductionRuntime or PostgreSqlConnectionPurpose.TestRuntime,
        };
    }
}
