using Orchestrator.Persistence.PostgreSql;

internal static class ConfigurationTests
{
    internal const string Password = "synthetic;Password='fixture'";

    private static (PostgreSqlConnectionPurpose Purpose, string Database, string Username, int PoolSize, int RoleLimit)[] Profiles =>
    [
        (PostgreSqlConnectionPurpose.ProductionRuntime, "engineering_orchestrator", "orchestrator_app", 10, 20),
        (PostgreSqlConnectionPurpose.ProductionMigration, "engineering_orchestrator", "orchestrator_migrator", 1, 3),
        (PostgreSqlConnectionPurpose.TestRuntime, "engineering_orchestrator_test", "orchestrator_test", 5, 10),
        (PostgreSqlConnectionPurpose.TestMigration, "engineering_orchestrator_test", "orchestrator_test_migrator", 1, 3)
    ];

    internal static (string Name, Action Run)[] Cases =>
    [
        (nameof(AcceptsEachPurposeWithConservativeDefaults), AcceptsEachPurposeWithConservativeDefaults),
        (nameof(RejectsRoleAndDatabaseCrossover), RejectsRoleAndDatabaseCrossover),
        (nameof(RejectsAdministratorAndUnknownPurpose), RejectsAdministratorAndUnknownPurpose),
        (nameof(RejectsMissingCredentials), RejectsMissingCredentials),
        (nameof(ValidatesTcpPorts), ValidatesTcpPorts),
        (nameof(ValidatesFiniteTimeouts), ValidatesFiniteTimeouts),
        (nameof(ValidatesPoolOrdering), ValidatesPoolOrdering),
        (nameof(EnforcesEachRoleConnectionLimit), EnforcesEachRoleConnectionLimit),
        (nameof(AllowsExplicitLoopbackWithoutTls), AllowsExplicitLoopbackWithoutTls),
        (nameof(RejectsRemoteOrAmbiguousHostsWithoutTls), RejectsRemoteOrAmbiguousHostsWithoutTls),
        (nameof(RequiresOneTcpHostAndExplicitTlsMode), RequiresOneTcpHostAndExplicitTlsMode),
        (nameof(RedactsValuesFromStringsAndValidationErrors), RedactsValuesFromStringsAndValidationErrors)
    ];

    private static void AcceptsEachPurposeWithConservativeDefaults()
    {
        foreach (var profile in Profiles)
        {
            var options = Create(profile.Purpose);
            options.Validate(Password);
            Check(options.Host == "localhost" && options.Port == 5432, "Unexpected TCP defaults.");
            Check(options.ConnectionTimeoutSeconds == 5 && options.CommandTimeoutSeconds == 30, "Unexpected timeout defaults.");
            Check(options.MinPoolSize == 0 && options.MaxPoolSize == profile.PoolSize, "Unexpected pool defaults.");
            Check(options.ApplicationName == "EngineeringOrchestrator", "Unexpected application name.");
        }

        (Create() with { ApplicationName = "offline fixture;v2", Host = "db.example.invalid" }).Validate(Password);
    }

    private static void RejectsRoleAndDatabaseCrossover()
    {
        foreach (var profile in Profiles)
        {
            var options = Create(profile.Purpose);
            foreach (var other in Profiles.Where(other => other.Purpose != profile.Purpose))
            {
                Reject(options with { Database = other.Database, Username = other.Username }, null);
                Reject(options with { Username = other.Username }, null);
                if (other.Database != profile.Database)
                    Reject(options with { Database = other.Database }, null);
            }
        }
    }

    private static void RejectsAdministratorAndUnknownPurpose()
    {
        Reject(Create() with { Username = "postgres" }, null);
        Reject(Create() with { Username = "orchestrator_owner" }, null);
        ExpectArgument(() => Create((PostgreSqlConnectionPurpose)999), "purpose");
    }

    private static void RejectsMissingCredentials()
    {
        foreach (var password in new[] { null, "", "   " })
            ExpectArgument(() => Create().Validate(password), "password");
    }

    private static void ValidatesTcpPorts()
    {
        foreach (var port in new[] { -1, 0, 65536 })
            Reject(Create() with { Port = port }, nameof(PostgreSqlConnectionOptions.Port));
        (Create() with { Port = 1 }).Validate(Password);
        (Create() with { Port = 65535 }).Validate(Password);
    }

    private static void ValidatesFiniteTimeouts()
    {
        var options = Create();
        foreach (var timeout in new[] { -1, 0, 1025 })
            Reject(options with { ConnectionTimeoutSeconds = timeout }, nameof(options.ConnectionTimeoutSeconds));
        foreach (var timeout in new[] { -1, 0, int.MaxValue })
            Reject(options with { CommandTimeoutSeconds = timeout }, nameof(options.CommandTimeoutSeconds));
        (options with { ConnectionTimeoutSeconds = 1024, CommandTimeoutSeconds = 60 }).Validate(Password);
    }

    private static void ValidatesPoolOrdering()
    {
        var options = Create();
        Reject(options with { MinPoolSize = -1 }, null);
        Reject(options with { MaxPoolSize = 0 }, null);
        Reject(options with { MinPoolSize = 2, MaxPoolSize = 1 }, null);
        (options with { MinPoolSize = 2, MaxPoolSize = 2 }).Validate(Password);
    }

    private static void EnforcesEachRoleConnectionLimit()
    {
        foreach (var profile in Profiles)
        {
            var options = Create(profile.Purpose);
            (options with { MaxPoolSize = profile.RoleLimit }).Validate(Password);
            Reject(options with { MaxPoolSize = profile.RoleLimit + 1 }, null);
        }
    }

    private static void AllowsExplicitLoopbackWithoutTls()
    {
        var options = Create(tlsMode: PostgreSqlTlsMode.DisableOnLoopback);
        foreach (var host in new[] { "localhost", "LOCALHOST", "127.0.0.1", "::1", "[::1]" })
            (options with { Host = host }).Validate(Password);
    }

    private static void RejectsRemoteOrAmbiguousHostsWithoutTls()
    {
        var options = Create(tlsMode: PostgreSqlTlsMode.DisableOnLoopback);
        foreach (var host in new[] { "db.example.invalid", "192.0.2.1", "2001:db8::1", "localhost.invalid",
                     "localhost,db.example.invalid", "localhost:5432", "127.0.0.1:5432", "/tmp", "0.0.0.0", "::" })
            ExpectArgument(() => (options with { Host = host }).Validate(Password));
    }

    private static void RequiresOneTcpHostAndExplicitTlsMode()
    {
        var options = Create();
        foreach (var host in new[] { "", " ", "/tmp", "db.invalid,other.invalid", "db.invalid:5432", "db.invalid;SSL Mode=Disable" })
            Reject(options with { Host = host }, nameof(options.Host));
        Reject(Create(tlsMode: (PostgreSqlTlsMode)999), nameof(options.TlsMode));
        Reject(options with { ApplicationName = "" }, nameof(options.ApplicationName));
        Reject(options with { ApplicationName = "first\0second" }, nameof(options.ApplicationName));
    }

    private static void RedactsValuesFromStringsAndValidationErrors()
    {
        const string raw = "synthetic-raw-configuration";
        var options = Create() with { Host = $"invalid;{raw}", ApplicationName = raw };
        Check(options.ToString() == nameof(PostgreSqlConnectionOptions), "Options text should contain only the type name.");
        var error = ExpectArgument(() => options.Validate(Password), nameof(options.Host));
        Check(!error.ToString().Contains(raw) && !error.ToString().Contains(Password), "Validation disclosed input.");
        error = ExpectArgument(() => (options with { Username = Password }).Validate(Password));
        Check(!error.ToString().Contains(Password), "Identity validation disclosed input.");
    }

    internal static PostgreSqlConnectionOptions Create(
        PostgreSqlConnectionPurpose purpose = PostgreSqlConnectionPurpose.ProductionRuntime,
        PostgreSqlTlsMode tlsMode = PostgreSqlTlsMode.VerifyFull)
    {
        var profile = Profiles.SingleOrDefault(profile => profile.Purpose == purpose);
        return new PostgreSqlConnectionOptions(purpose, tlsMode) { Database = profile.Database, Username = profile.Username };
    }

    private static void Reject(PostgreSqlConnectionOptions options, string? parameter) =>
        ExpectArgument(() => options.Validate(Password), parameter);

    internal static ArgumentException ExpectArgument(Action action, string? parameter = null)
    {
        try
        {
            action();
        }
        catch (ArgumentException error)
        {
            Check(parameter is null || error.ParamName == parameter, "Rejected the wrong parameter.");
            return error;
        }

        throw new InvalidOperationException("Expected configuration validation to fail.");
    }

    internal static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
