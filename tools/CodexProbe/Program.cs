using System.Diagnostics;
using System.Text.Json;

using var timeout =
    new CancellationTokenSource(TimeSpan.FromSeconds(90));

var ct = timeout.Token;

var startInfo = new ProcessStartInfo
{
    FileName = "codex",
    RedirectStandardInput = true,
    RedirectStandardOutput = true,
    RedirectStandardError = true,
    UseShellExecute = false,
    CreateNoWindow = true
};

Orchestrix.Providers.Codex.CodexChildEnvironment.Apply(startInfo);
startInfo.ArgumentList.Add("app-server");
startInfo.ArgumentList.Add("--listen");
startInfo.ArgumentList.Add("stdio://");

using var process = new Process
{
    StartInfo = startInfo
};

try
{
    if (!process.Start())
        throw new Exception("Could not start Codex.");

    var stderrTask = Task.Run(async () =>
    {
        while (await process.StandardError.ReadLineAsync(ct)
            is { } line)
        {
            Console.Error.WriteLine($"[codex] {line}");
        }
    }, ct);

    var requestId = 0;

    async Task<JsonElement> RequestAsync(
        string method,
        object? parameters = null)
    {
        var id = ++requestId;

        var request = new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method
        };

        if (parameters is not null)
            request["params"] = parameters;

        await process.StandardInput.WriteLineAsync(
            JsonSerializer.Serialize(request));

        await process.StandardInput.FlushAsync(ct);

        while (true)
        {
            var line =
                await process.StandardOutput.ReadLineAsync(ct);

            if (line is null)
                throw new Exception("Codex closed the connection.");

            using var document = JsonDocument.Parse(line);

            var message = document.RootElement;

            if (!message.TryGetProperty("id", out var responseId)
                || responseId.ValueKind != JsonValueKind.Number
                || responseId.GetInt32() != id)
                continue;

            if (message.TryGetProperty("error", out var error))
                throw new Exception($"{method}: {error}");

            return message.GetProperty("result").Clone();
        }
    }

    async Task NotifyAsync(string method)
    {
        await process.StandardInput.WriteLineAsync(
            JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                method
            }));

        await process.StandardInput.FlushAsync(ct);
    }

    var options = new JsonSerializerOptions
    {
        WriteIndented = true
    };

    Directory.CreateDirectory("diagnostics");

    async Task SaveAsync(string name, JsonElement data)
    {
        var json = JsonSerializer.Serialize(data, options);

        await File.WriteAllTextAsync(
            $"diagnostics/{name}.json", json, ct);

        Console.WriteLine($"=== {name} ===");
        Console.WriteLine(json);
    }

    Console.WriteLine("Connecting to Codex app-server...");

    var init = await RequestAsync("initialize", new
    {
        clientInfo = new
        {
            name = "engineering_orchestrator",
            title = "Engineering Orchestrator",
            version = "0.1.0"
        }
    });

    await NotifyAsync("initialized");

    Console.WriteLine("Connection initialised.");

    var models = await RequestAsync("model/list", new
    {
        limit = 100
    });

    await SaveAsync("live-models", models);

    var limits = await RequestAsync("account/rateLimits/read");

    await SaveAsync("rate-limits", limits);

    Console.WriteLine("CODEX_PROBE_SUCCESS");
}
catch (Exception ex)
{
    Console.Error.WriteLine($"ERROR: {ex.Message}");
    Environment.ExitCode = 1;
}
finally
{
    if (!process.HasExited)
    {
        process.Kill(entireProcessTree: true);
        await process.WaitForExitAsync();
    }
}
