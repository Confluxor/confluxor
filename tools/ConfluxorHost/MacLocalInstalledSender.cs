using System.Runtime.Versioning;
using Confluxor.Persistence.PostgreSql;

namespace Confluxor.Host;

internal sealed partial class MacLocalInstallation
{
    [SupportedOSPlatform("macos")]
    internal string InstalledRouteFile { get => field ?? MacLocalPersonalRoute.InstalledFile; init; }
    internal string HandoverDirectory { get; init; } = "/Library/Confluxor/ChatGPT/handover";
    internal uint InstallerUserId { get; init; }

    partial void InstalledSender(string[] arguments, string bin, Guid deployment, bool rehearsal, CancellationToken token, ref Task? work)
        => work = ConfigureInstalledSender(arguments, bin, deployment, rehearsal, token);

    [SupportedOSPlatform("macos")]
    private async Task ConfigureInstalledSender(string[] arguments, string bin, Guid deployment, bool rehearsal, CancellationToken token)
    {
        if (profileName is null || rehearsal || !Guid.TryParseExact(arguments[2], "D", out var workspace) ||
            WorkerOwnsState() || MacLocalPostgreSql.HasPostmasterFile(Database) ||
            await JobLoaded(WorkerLabel, token) || await JobLoaded(DatabaseLabel, token) ||
            await JobLoaded(MeteredSenderLabel, token) || await JobLoaded(SubscriptionSenderLabel, token))
            throw new LocalSetupException("The installed sender requires a stopped named production profile and workspace.");

        var settings = ReadEngineeringSettings(FilePath("engineering/selection.json"), arguments[4], deployment, out var senders);
        if (senders.Length != 0 || settings.Any(pair => pair.Value == "enabled" &&
                pair.Key is "ADMISSION" or "DISPATCH" or "LOCAL_ENGINEERING_APPLY" or "PUBLICATION"))
            throw new LocalSetupException("The installed sender requires a closed selection without senders.");

        var route = MacLocalPersonalRoute.Read(InstalledRouteFile, deployment, profileName, user, InstallerUserId);
        var backup = arguments[1];
        if (arguments[0] == "connect-installed-sender")
        {
            string verifier;
            try { verifier = PostgreSqlMountedCredential.Read(HandoverDirectory, "database-verifier", token); }
            catch (InvalidOperationException) { throw new LocalSetupException("The installed sender database verifier is unavailable."); }
            await MacLocalPostgreSql.ConnectInstalledSubscriptionSender(bin, Database, backup, deployment, workspace,
                route.Provider, route.RouteSha256, route.AuthorityEpoch, verifier, token);
            Console.WriteLine("Installed sender connected. Authority remains disabled.");
        }
        else
        {
            await MacLocalPostgreSql.SetSubscriptionAuthority(bin, Database, backup, deployment, workspace,
                route.Provider, route.RouteSha256, route.AuthorityEpoch, rehearsal: false, enabled: true, token);
            Console.WriteLine("Installed sender authority enabled. Profile remains stopped and closed.");
        }
        Console.WriteLine($"Provider {route.Provider} qualification {route.RouteSha256} epoch {route.AuthorityEpoch:D}");
    }
}
