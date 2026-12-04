using System.Globalization;
using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Orchestrix.Worker.Management;

internal static class ManagementHost
{
    public static async Task<int> RunAsync()
    {
        try
        {
            var backend = Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_CREDENTIAL_BACKEND");
            if (backend == "stdin" && !Console.IsInputRedirected)
                return 2;
            var access = await Task.Run(() => ManagementAccess.Load(backend, Environment.GetEnvironmentVariable, Console.In))
                .WaitAsync(TimeSpan.FromSeconds(5));
            var port = ReadInteger("PORT", 8443, 1024, 65535);
            var capacity = ReadInteger("CAPACITY", 256, 1, 4096);
            var interval = ReadInteger("POLL_MS", 1000, 250, 10000);
            var protocols = Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_MIN_TLS") switch
            {
                null or "1.2" => SslProtocols.Tls12 | SslProtocols.Tls13,
                "1.3" => SslProtocols.Tls13,
                _ => throw new InvalidOperationException("Invalid management TLS policy.")
            };
            var keyPath = AbsolutePath("KEY_PEM");
            if (OperatingSystem.IsWindows() ||
                (File.GetAttributes(keyPath) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0 ||
                File.GetUnixFileMode(keyPath) is not (UnixFileMode.UserRead or (UnixFileMode.UserRead | UnixFileMode.UserWrite)))
                throw new InvalidOperationException("Management requires a private TLS key file.");
            using var certificate = X509Certificate2.CreateFromPemFile(AbsolutePath("CERT_PEM"), keyPath);
            using var queue = new QueueState(AbsolutePath("STATE_DIR"), capacity);
            var api = new ManagementApi(queue, access);

            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
            builder.Host.UseConsoleLifetime();
            builder.WebHost.UseKestrel().PreferHostingUrls(false);
            builder.Services.AddRouting();
            builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(15));
            builder.Services.AddHostedService<ManagementPump>(_ => new ManagementPump(queue, TimeSpan.FromMilliseconds(interval)));
            builder.WebHost.ConfigureKestrel(options =>
            {
                // Use the explicit listener exclusively, including when hosting configuration is present.
                options.Configure(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), reloadOnChange: false);
                options.AddServerHeader = false;
                options.Limits.MaxRequestBodySize = 0;
                options.Limits.MaxRequestHeadersTotalSize = 8192;
                options.Limits.MaxConcurrentConnections = 32;
                options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
                options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(15);
                options.Listen(IPAddress.Loopback, port, listen =>
                {
                    listen.Protocols = HttpProtocols.Http1;
                    listen.UseHttps(https =>
                    {
                        https.ServerCertificate = certificate;
                        https.SslProtocols = protocols;
                    });
                });
            });

            await using var app = builder.Build();
            app.Lifetime.ApplicationStarted.Register(queue.Start);
            app.Lifetime.ApplicationStopping.Register(queue.Stop);
            app.Use(async (context, next) =>
            {
                if (!string.Equals(context.Request.Host.Host, "127.0.0.1", StringComparison.Ordinal) ||
                    context.Request.Host.Port != port || !context.Request.IsHttps)
                {
                    context.Response.StatusCode = 400;
                    return;
                }

                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers["Content-Security-Policy"] =
                    "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
                context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                context.Response.Headers["Referrer-Policy"] = "no-referrer";
                await next(context);
            });

            app.MapGet("/", () => Results.Content(Dashboard.Html, "text/html; charset=utf-8"));
            app.MapGet("/dashboard.js", () => Results.Content(Dashboard.Script, "text/javascript; charset=utf-8"));
            app.MapGet("/dashboard.css", () => Results.Content(Dashboard.Style, "text/css; charset=utf-8"));
            app.MapGet("/health/live", () => Results.Ok());
            app.MapGet("/health/ready", () => api.Health());
            app.MapGet("/api/v1/tasks/{id:guid}", (HttpRequest request, Guid id) =>
                api.Status(request.Headers.Authorization, id));
            app.MapPut("/api/v1/tasks/{id:guid}", (HttpRequest request, Guid id) =>
                api.Submit(request.Headers.Authorization, id, request.ContentLength,
                    request.Headers.ContainsKey("Transfer-Encoding")));
            await app.StartAsync();
            await app.WaitForShutdownAsync();
            return 0;
        }
        catch (Exception)
        {
            Console.Error.WriteLine("Management service startup or shutdown failed.");
            return 1;
        }
    }

    private static string AbsolutePath(string name)
    {
        var value = Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_" + name);
        return value is not null && Path.IsPathFullyQualified(value)
            ? value
            : throw new InvalidOperationException("Management requires absolute paths.");
    }

    private static int ReadInteger(string name, int fallback, int minimum, int maximum)
    {
        var value = Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_" + name);
        if (value is null) return fallback;
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) &&
            parsed >= minimum && parsed <= maximum ? parsed :
            throw new InvalidOperationException("Management setting outside its allowed range.");
    }
}

internal sealed class ManagementPump(QueueState queue, TimeSpan interval) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                queue.ProcessOne(stoppingToken);
            }
            catch (IOException)
            {
                // Queue readiness is latched off. Restart requires operator diagnosis.
                return;
            }
            catch (UnauthorizedAccessException)
            {
                return;
            }
        }
    }
}
