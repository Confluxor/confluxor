#!/usr/bin/env dotnet
#:sdk Microsoft.NET.Sdk.Web
#:property PublishAot=false

using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

if (!OperatingSystem.IsMacOS()) return 77;
if (args is not [var root] || !Path.IsPathFullyQualified(root) || !Directory.Exists(root))
    throw new ArgumentException("Provide the absolute path to a disposable fixture content directory.");

var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [], ContentRootPath = root });
builder.Logging.ClearProviders();
builder.WebHost.UseKestrel().PreferHostingUrls(false);
builder.Services.AddRouting();
builder.WebHost.ConfigureKestrel(options =>
{
    options.Configure(new ConfigurationBuilder().Build(), reloadOnChange: false);
    options.Listen(IPAddress.Loopback, 0);
});
await using var app = builder.Build();
app.MapGet("/fixture", () => "fixture-ok");
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(7));
await app.StartAsync(timeout.Token);
var listener = new Uri(app.Urls.Single());
if (listener.Host != "127.0.0.1" || listener.Port == 60013)
    throw new InvalidOperationException("The disposable listener must bind a separate IPv4 loopback port.");
using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
var response = await http.GetStringAsync(new Uri(listener, "fixture"), timeout.Token);
if (response != "fixture-ok") throw new InvalidOperationException("Fixture route response differs.");
await app.StopAsync(timeout.Token);
Console.WriteLine("PASS explicit fixture host serves a route on a disposable loopback port");
return 0;
