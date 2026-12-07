using Orchestrix.Worker;
using Orchestrix.Worker.Management;

if (args is [var operation, var directory, var provider, var model] && operation is "provider-login" or "provider-refresh")
    return await Orchestrix.Worker.Inference.ChatGptCredentialStore.Run(operation, directory, provider, model);

if (args is ["ready"])
    return await ManagementReadinessProbe.RunAsync();

if (args is ["manage"])
    return await ManagementHost.RunAsync();

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
return 0;
