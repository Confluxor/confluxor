using Orchestrix.Worker;
using Orchestrix.Worker.Management;

if (args is ["manage"])
    return await ManagementHost.RunAsync();

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
return 0;
