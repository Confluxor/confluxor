using Orchestrix.Worker;
using Orchestrix.Worker.Management;

if (args is [var operation, var directory, var provider, var model] && operation is "provider-login" or "provider-refresh")
    return await Orchestrix.Worker.Inference.ChatGptCredentialStore.Run(operation, directory, provider, model);

if (args.Length > 0 && args[0] == "owner-revocations")
    return await OwnerRevocationActivation.Run(args[1..]);

if (args.Length > 0 && args[0] == "management-oidc-cutover")
{
    if (!OperatingSystem.IsWindows())
        return ManagedOidcCutover.Run(args[1..]);
    Console.Error.WriteLine("The managed OIDC coordinator requires supported POSIX storage.");
    return 2;
}

if (args.Length > 0 && args[0] == "workspace-names")
    return WorkspaceNameConfiguration.Run(args[1..]);

if (args.Length > 0 && args[0] == "installation-grants")
    return InstallationGrantActivation.Run(args[1..]);

if (args.Length > 0 && args[0] == "provider-credential-version")
    return Orchestrix.Worker.Inference.ProviderCredentialVersion.Run(args[1..]);

if (args is ["ready"])
    return await ManagementReadinessProbe.RunAsync();

if (args.Length > 0 && args[0] == "archive-windows")
{
    if (OperatingSystem.IsWindows())
        return await Orchestrix.Worker.Recovery.WindowsArchive.RunAsync(args[1..]);
    Console.Error.WriteLine("The Windows CMS archive adapter requires native Windows.");
    return 2;
}

if (args.Length > 0 && args[0] == "cutoff-windows")
{
    if (OperatingSystem.IsWindows())
        return await Orchestrix.Worker.Recovery.WindowsRecoveryCutoff.RunAsync(args[1..]);
    Console.Error.WriteLine("The Windows recovery cutoff adapter requires native Windows.");
    return 2;
}

if (args is ["manage"])
    return await ManagementHost.RunAsync();

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
return 0;
