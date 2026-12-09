using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Core.Observability;
using Orchestrix.Worker.Management;

const string reader = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
const string submitter = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
var checks = 0;
foreach (var perTask in new[] { true, false })
{
    var root = Directory.CreateTempSubdirectory("diagnostic-telemetry-");
    try
    {
        var marker = Path.Combine(root.FullName, "epoch.json");
        var markerBytes = """{"version":1,"generation":1,"phase":"active"}"""u8.ToArray();
        File.WriteAllBytes(marker, markerBytes);
        var epoch = new CredentialEpochFence(marker, Convert.ToHexString(SHA256.HashData(markerBytes)));
        var access = new ManagementAccess(reader, submitter);
        using var queue = new QueueState(root.FullName, 4, epoch);
        var api = new ManagementApi(queue, access) { Epoch = epoch };
        var telemetry = new ManagementTelemetry(queue, access, new TelemetryJournal(TimeProvider.System,
            TimeSpan.FromMinutes(2), 8), TimeProvider.System);
        var id = Guid.NewGuid();
        queue.Start();
        if (queue.Submit(id) != 202) throw new InvalidOperationException("Fixture admission failed.");
        telemetry.Observe(id);
        var route = perTask ? $"/api/v1/tasks/{id:D}/telemetry" : "/api/v1/telemetry/operations";
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        var withdrawing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Use(async (context, next) =>
        {
            if (context.Request.Query.ContainsKey("withdraw"))
                context.Response.OnStarting(() =>
                {
                    File.WriteAllText(marker, """{"version":1,"generation":2,"phase":"fenced"}""");
                    withdrawing.TrySetResult();
                    return Task.CompletedTask;
                });
            await next(context);
        });
        telemetry.Map(app, api);
        await app.StartAsync();
        var origin = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = origin, Timeout = TimeSpan.FromSeconds(5) };
        using var denied = await client.GetAsync(route);
        Check(denied.StatusCode == HttpStatusCode.Unauthorized, "anonymous observation denied");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", reader);
        using var current = await client.GetAsync(route);
        current.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await current.Content.ReadAsByteArrayAsync());
        var obj = json.RootElement;
        Check(perTask ? obj.GetProperty("task").GetProperty("id").GetGuid() == id &&
            obj.GetProperty("telemetry").GetProperty("events").GetArrayLength() == 1 :
            obj.GetProperty("ready").GetBoolean() && obj.TryGetProperty("cpuTicks", out _) && obj.TryGetProperty("workingSetBytes", out _) &&
            obj.GetProperty("rejectedAtCapacity").GetInt64() == 0, "current reader receives typed original schema");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        using var socket = new TcpClient();
        await socket.ConnectAsync(IPAddress.Loopback, origin.Port, timeout.Token);
        using var stream = socket.GetStream();
        var request = $"GET {route}?withdraw HTTP/1.1\r\nHost: 127.0.0.1:{origin.Port}\r\nAuthorization: Bearer {reader}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request), timeout.Token);
        await withdrawing.Task.WaitAsync(timeout.Token);
        using var received = new MemoryStream();
        try { await stream.CopyToAsync(received, timeout.Token); }
        catch (IOException) { /* An aborted connection can reset after response headers. */ }
        var wire = Encoding.ASCII.GetString(received.ToArray());
        var end = wire.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        Check(end < 0 ? !wire.Contains('{') : wire.Length == end + 4, "withdrawal at HTTP start delivers zero body bytes");
        await app.StopAsync();
    }
    finally { root.Delete(recursive: true); }
    void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine($"PASS {(perTask ? "task" : "operations")} {description}");
        checks++;
    }
}
Console.WriteLine($"Diagnostic telemetry epoch checks: {checks} passed, 0 failed, 0 skipped.");
