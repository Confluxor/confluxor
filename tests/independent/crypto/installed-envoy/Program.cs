using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Orchestrix.Worker.Management;

if (args is not [var directory, var portText, var authorityPortText] ||
    !int.TryParse(portText, out var port) || !int.TryParse(authorityPortText, out var authorityPort) ||
    port is < 1024 or > 65535 || authorityPort is < 1024 or > 65535 || !Path.IsPathFullyQualified(directory))
    return 2;
string FileAt(string name) => Path.Combine(directory,name);
using var client = X509Certificate2.CreateFromPem(File.ReadAllText(FileAt("hop-client-chain.pem")));
using var server = X509Certificate2.CreateFromPemFile(FileAt("worker-chain.pem"),FileAt("worker-key.pem"));
using var admission = new HybridIngress(port,directory,FileAt("hop-root.pem"),client.GetCertHashString(HashAlgorithmName.SHA256));
var builder = WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(options=> options.Listen(IPAddress.Loopback,port,
    listen=>listen.UseHttps(tls=>admission.Configure(tls,server,null))));
await using var app = builder.Build();
int admitted=0;
app.Run(async ctx =>
{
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
