using System.Net;
using System.Reflection;
using System.Security.Authentication;
using Microsoft.AspNetCore.Connections.Features;
using Orchestrix.Worker.Management;

// The synthetic handshake isolates API authorization from platform certificate provisioning.
// The paired stock-worker fixture independently exercises the real TLS listener.
var identity = (ManagementIdentity)typeof(ManagementIdentity)
    .GetMethod("Load", BindingFlags.Static | BindingFlags.NonPublic, [typeof(string)])!
    .Invoke(null, [args[0]])!;
var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
builder.Host.UseConsoleLifetime();
builder.WebHost.UseKestrel();
builder.Services.AddRouting();
builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, int.Parse(args[1])));
await using var app = builder.Build();
app.Use(async (context, next) =>
{
    context.Features.Set<ITlsHandshakeFeature>(new FixtureHandshake());
    await next(context);
});
typeof(ManagementHost).GetMethod("MapIdentity", BindingFlags.Static | BindingFlags.NonPublic)!
    .Invoke(null, [app, identity, null]);
Console.WriteLine("fixture-stage starting-listener");
app.Lifetime.ApplicationStarted.Register(() => Console.WriteLine("fixture-stage listening"));
await app.RunAsync();

internal sealed class FixtureHandshake : ITlsHandshakeFeature
{
    public SslProtocols Protocol => SslProtocols.Tls13;
    [Obsolete]
    public CipherAlgorithmType CipherAlgorithm => CipherAlgorithmType.None;
    public int CipherStrength => 0;
    [Obsolete]
    public HashAlgorithmType HashAlgorithm => HashAlgorithmType.None;
    public int HashStrength => 0;
    [Obsolete]
    public ExchangeAlgorithmType KeyExchangeAlgorithm => ExchangeAlgorithmType.None;
    public int KeyExchangeStrength => 0;
}
