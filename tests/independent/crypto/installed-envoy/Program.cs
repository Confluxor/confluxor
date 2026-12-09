using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Orchestrix.Worker.Management;

if (args.Length is not (3 or 6) ||
    !int.TryParse(args[1], out var port) || !int.TryParse(args[2], out var authorityPort) ||
    port is < 1024 or > 65535 || authorityPort is < 1024 or > 65535 || !Path.IsPathFullyQualified(args[0]))
    return 2;
var directory = args[0];
if (args.Length == 6 && (!Path.IsPathFullyQualified(args[3]) || !Path.IsPathFullyQualified(args[4])))
    return 2;
var epoch = args.Length == 6 ? new CredentialEpochFence(args[4], args[5]) : null;
if (epoch is not null && !epoch.Selects("ingress-trust"))
    return 2;
string FileAt(string name) => Path.Combine(directory,name);
using var client = X509Certificate2.CreateFromPem(File.ReadAllText(FileAt("hop-client-chain.pem")));
using var server = X509Certificate2.CreateFromPemFile(FileAt("worker-chain.pem"),FileAt("worker-key.pem"));
using var admission = epoch is null
    ? new HybridIngress(port,directory,FileAt("hop-root.pem"),client.GetCertHashString(HashAlgorithmName.SHA256))
    : EpochArtifactMount.OpenIngress(port, args[3], epoch);
var builder = WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(options=> options.Listen(IPAddress.Loopback,port,
    listen=>listen.UseHttps(tls=>admission.Configure(tls,server,epoch))));
await using var app = builder.Build();
int admitted=0;
app.Run(async ctx =>
{
    if (epoch?.Current() == false)
    {
        ctx.Response.StatusCode = 503;
        return;
    }
    if (!ctx.Request.IsHttps || ctx.Request.Host != new HostString("127.0.0.1",authorityPort) || !admission.Admit(ctx))
    {
        ctx.Response.StatusCode=403;
        return;
    }
    if (ctx.Request.Method!="GET" || ctx.Request.Path!="/qualification" || ctx.Request.QueryString.Value!="?probe=%2F")
    {
        ctx.Response.StatusCode=400;
        return;
    }
    var ordinal=Interlocked.Increment(ref admitted);
    await ctx.Response.WriteAsync($"accepted {ordinal} {ctx.Request.Headers["x-orchestrix-ingress-nonce"]}\n");
});
await app.StartAsync();
File.WriteAllText(FileAt("receiver.ready"),"ready");
await app.WaitForShutdownAsync();
return 0;
