#:property PublishAot=false
#:property PackAsTool=false
#:property PackageLicenseExpression=Apache-2.0
#:include DeploymentConfiguration.cs
#:include HostComposition.cs
#:include DatabaseCredentials.cs
#:project ../../src/Orchestrix.Core/Orchestrix.Core.csproj
#:project ../../src/Orchestrix.Providers.Codex/Orchestrix.Providers.Codex.csproj
#:project ../../src/Orchestrix.Persistence.PostgreSql/Orchestrix.Persistence.PostgreSql.csproj

using System.Runtime.InteropServices;
using Orchestrix.Host;

if (args.Length is not (1 or 2) || args[0] != "check")
{
    Console.Error.WriteLine("Usage: OrchestrixHost check [configuration-file]");
    return 2;
}

try
{
    var configuration = DeploymentConfiguration.Load(args.Length == 2 ? args[1] : null);
    await using var composition = HostComposition.Create(configuration);
    Console.WriteLine($"Profile {configuration.Profile}, {configuration.Deployment}, " +
        $"{HostPlatformDetection.Current}, {RuntimeInformation.ProcessArchitecture}");
    Console.WriteLine($"Configuration valid. {composition.RegisteredCount} registered, " +
        $"{composition.EnabledCount} enabled. Startup check is static.");
    return 0;
}
catch (ConfigurationException error)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}
