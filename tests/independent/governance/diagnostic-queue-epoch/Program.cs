using System.Net;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Worker.Management;

[assembly: UnsupportedOSPlatform("windows")]

if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("POSIX managed listener fixture.");
var checks = 0;
var root = Directory.CreateTempSubdirectory("diagnostic-epoch-");
try
{
    var marker = Path.Combine(root.FullName, "credential-epoch.json");
    var declaration = new
    {
        version = 1, generation = 1, phase = "active",
        artifacts = new Dictionary<string, string> { ["management-tls"] = new string('a', 64) },
        managementListener = new { port = 8443, minimumTls = "1.2", versions = root.FullName }
    };
    var bytes = JsonSerializer.SerializeToUtf8Bytes(declaration);
    File.WriteAllBytes(marker, bytes);
    var epoch = new CredentialEpochFence(marker, Convert.ToHexString(SHA256.HashData(bytes)));
    const string reader = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    const string submitter = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    var id = Guid.NewGuid();
    using var queue = new QueueState(root.FullName, 4, epoch);
    var api = new ManagementApi(queue, new ManagementAccess(reader, submitter)) { Epoch = epoch };
    queue.Start();
    using (var rotation = PosixPrivateStorage.OpenLockFile(root.FullName, "rotation.lock"))
    {
        PosixPrivateStorage.Lock(rotation);
        Check(queue.Submit(id) == 503 && queue.Find(id) is null, "rotation denies a new admission before snapshot publication");
    }
    Check(queue.Submit(id) == 202 && queue.Find(id)?.State == "queued", "released coordinator admits one current task");
    var snapshot = Path.Combine(root.FullName, "tasks-v1.json");
    var prior = File.ReadAllBytes(snapshot);
    using (var rotation = PosixPrivateStorage.OpenLockFile(root.FullName, "rotation.lock"))
    {
        PosixPrivateStorage.Lock(rotation);
        queue.ProcessOne(default);
        Check(File.ReadAllBytes(snapshot).AsSpan().SequenceEqual(prior), "exclusive rotation prevents the background completion");
    }
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
    builder.Logging.ClearProviders();
    await using var app = builder.Build();
    bool gateHeldDuringWrite = false;
    app.MapGet("/task", async (HttpContext context) =>
    {
        var result = api.Status(context.Request.Headers.Authorization, id);
        if (context.Request.Query.ContainsKey("withdraw"))
            File.WriteAllText(marker, """{"version":1,"generation":2,"phase":"fenced"}""");
        context.Response.OnStarting(() =>
        {
            using var rotation = PosixPrivateStorage.OpenLockFile(root.FullName, "rotation.lock");
            gateHeldDuringWrite = !PosixPrivateStorage.TryLock(rotation);
            return Task.CompletedTask;
        });
        return await api.Deliver(context, result);
    });
    await app.StartAsync();
    using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
        .Features.Get<IServerAddressesFeature>()!.Addresses.Single()), Timeout = TimeSpan.FromSeconds(5) };
    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", reader);
    using var before = await client.GetAsync("/task");
    using var body = JsonDocument.Parse(await before.Content.ReadAsByteArrayAsync());
    Check(before.StatusCode == HttpStatusCode.OK && body.RootElement.GetProperty("id").GetGuid() == id &&
        body.RootElement.GetProperty("state").GetString() == "queued", "current reader receives original task receipt schema");
    Check(gateHeldDuringWrite, "rotation cannot acknowledge while the HTTP receipt is handed to Kestrel");
    using var after = await client.GetAsync("/task?withdraw");
    Check(after.StatusCode == HttpStatusCode.ServiceUnavailable && (await after.Content.ReadAsByteArrayAsync()).Length == 0,
        "epoch withdrawal between authorized lookup and delivery releases no receipt bytes");
    queue.ProcessOne(default);
    Check(queue.Find(id)?.State == "queued" && File.ReadAllBytes(snapshot).AsSpan().SequenceEqual(prior),
        "withdrawn process retains pending work and the exact durable snapshot");
    Check(queue.Submit(id) == 503, "withdrawn process cannot acknowledge even a prior admission");
    await app.StopAsync();
}
finally { root.Delete(recursive: true); }
Console.WriteLine($"Diagnostic queue epoch checks: {checks} passed, 0 failed, 0 skipped.");

void Check(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
    checks++;
    Console.WriteLine("PASS " + description);
}
