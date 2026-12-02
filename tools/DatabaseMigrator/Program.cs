using EngineeringOrchestrator.DatabaseMigrator;

using var interrupted = new CancellationTokenSource();
Console.CancelKeyPress += (_, args) =>
{
    args.Cancel = true;
    interrupted.Cancel();
};

return await MigratorCli.RunAsync(args, ReadPasswordAsync, MigratorCli.RunDatabaseAsync,
    Console.Out, Console.Error, interrupted.Token);

static async Task<string?> ReadPasswordAsync(CancellationToken token)
{
    if (!Console.IsInputRedirected)
        return null;

    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
    deadline.CancelAfter(TimeSpan.FromSeconds(15));
    var input = Console.OpenStandardInput();
    // A redirected standard stream can block a synchronous system call. Bound the CLI's wait as well.
    var credentialToken = deadline.Token;
    return await Task.Run(() => MigratorCli.ReadCredentialAsync(input, credentialToken), credentialToken)
        .WaitAsync(credentialToken);
}
