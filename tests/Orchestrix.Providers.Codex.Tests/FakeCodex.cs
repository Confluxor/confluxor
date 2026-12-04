using System.Text.Json;

internal static class FakeCodex
{
    private static string? InvocationLog =>
        Environment.GetEnvironmentVariable("CODEX_HOME") is { } home && Path.GetFileName(home) == "fixture-invocations"
        ? Path.Combine(home, "invocations") : null;

    private static void Record(string invocation)
    {
        if (InvocationLog is { } path)
            File.AppendAllText(path, invocation + "\n");
    }

    internal static async Task<int> RunAsync(string[] args)
    {
        if (ExecutionTests.SentinelVariables.Any(name => Environment.GetEnvironmentVariable(name) is not null))
            return 98;
        if (args.Contains("app-server", StringComparer.Ordinal))
            return await RunServerAsync(args);
        if (args.Contains("login", StringComparer.Ordinal))
            return ReportLogin(args);
        if (args[0] == "exec")
            return await RunExecutionAsync(args);
        return 97;
    }

    private static async Task<int> RunServerAsync(string[] args)
    {
        Record("app-server");
        var listen = Array.IndexOf(args, "--listen");
        if (listen < 0 || args[listen + 1] != "stdio://")
            return 96;

        var first = TestData.Json((await Console.In.ReadLineAsync())!);
        if (first.TryGetProperty("jsonrpc", out _)
            || first.GetProperty("method").GetString() != "initialize"
            || first.GetProperty("params").GetProperty("clientInfo").GetProperty("name").GetString()
                != "engineering_orchestrator")
            return 95;

        Respond(first.GetProperty("id"), TestData.Json(
            """{"codexHome":"/mock/home","platformFamily":"unix","platformOs":"macos","userAgent":"fixture"}"""));
        var initialized = TestData.Json((await Console.In.ReadLineAsync())!);
        if (initialized.TryGetProperty("id", out _) || initialized.GetProperty("method").GetString() != "initialized")
            return 94;

        var queued = new List<(JsonElement Id, JsonElement Value)>();
        var ids = new HashSet<long>();
        JsonElement held = default;
        string? shutdownMarker = null;
        var quotaReads = 0;
        while (await Console.In.ReadLineAsync() is { } line)
        {
            using var document = JsonDocument.Parse(line);
            var request = document.RootElement;
            var id = request.GetProperty("id");
            if (!ids.Add(id.GetInt64()))
                return 93;

            request.TryGetProperty("params", out var parameters);
            switch (request.GetProperty("method").GetString())
            {
                case "batch":
                    queued.Add((id.Clone(), parameters.GetProperty("value").Clone()));
                    if (queued.Count == 24)
                    {
                        await Console.Error.WriteAsync(new string('x', 512 * 1024));
                        foreach (var (queuedId, value) in Enumerable.Reverse(queued))
                            Respond(queuedId, value);
                        queued.Clear();
                    }
                    break;
                case "echo":
                    Respond(id, parameters);
                    break;
                case "malformed":
                    Console.WriteLine("{oops");
                    break;
                case "invalidEnvelope":
                    Console.WriteLine(JsonSerializer.Serialize(new { id, result = true, error = false }));
                    break;
                case "remoteError":
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        id,
                        error = new { code = -32042, message = "fixture private detail", data = new { detail = "discard" } }
                    }));
                    break;
                case "approval":
                    Console.WriteLine("""{"id":"approval-fixture","method":"item/commandExecution/requestApproval","params":{}}""");
                    var refusal = TestData.Json((await Console.In.ReadLineAsync())!);
                    if (refusal.GetProperty("id").GetString() != "approval-fixture"
                        || refusal.GetProperty("error").GetProperty("code").GetInt32() != -32601)
                        return 92;
                    Respond(id, true);
                    break;
                case "exit":
                    return 23;
                case "hold":
                    held = id.Clone();
                    Console.WriteLine("""{"method":"fixture/held","params":{}}""");
                    break;
                case "release":
                    if (held.ValueKind != JsonValueKind.Undefined)
                        Respond(held, "late");
                    Respond(id, true);
                    break;
                case "markOnEof":
                    shutdownMarker = parameters.GetString()!;
                    Respond(id, true);
                    break;
                case "model/list":
                    var health = parameters.GetProperty("limit").GetInt32() == 1;
                    Record(health ? "health" : "catalogue");
                    if (!health && InvocationLog is { } modelLog && File.ReadAllText(modelLog + ".scenario") == "catalogue-hang")
                        break;
                    Respond(id, TestData.JsonFixture(InvocationLog is null ? "models-second.json" : "models-smoke.json"));
                    break;
                case "account/rateLimits/read":
                    if (parameters.ValueKind != JsonValueKind.Undefined)
                        return 91;
                    Record("quota");
                    quotaReads++;
                    if (InvocationLog is { } log)
                    {
                        var scenario = File.ReadAllText(log + ".scenario");
                        if (quotaReads == 2 && scenario == "post-failed")
                        {
                            Console.WriteLine(JsonSerializer.Serialize(new { id, error = new { code = -32042, message = "fixture-private-error" } }));
                            break;
                        }
                        if (scenario != "quota-denied")
                        {
                            var amount = quotaReads == 1 ? "42.123456789012345678" : "41.123456789012345678";
                            Respond(id, TestData.Json($$$"""
                                {"ordinaryUsageAllowed":true,"rateLimits":{"limitId":"codex","primary":{"usedPercent":5},
                                "credits":{"balance":"{{{amount}}}","hasCredits":true,"unlimited":false},"spendControlReached":false },
                                "rateLimitResetCredits":{"availableCount":1,"credits":[{"id":"fixture-private-credit",
                                "resetType":"codexRateLimits","status":"available","grantedAt":1796150000}]}}
                                """));
                            break;
                        }
                    }
                    Respond(id, TestData.JsonFixture("quota.json"));
                    Console.WriteLine("""{"method":"account/rateLimits/updated","params":{"rateLimits":{"limitId":"codex","primary":{"usedPercent":70}}}}""");
                    break;
                default:
                    return 90;
            }
        }

        if (shutdownMarker is not null)
            await File.WriteAllTextAsync(shutdownMarker, "stdin closed");
        return 0;
    }

    private static void Respond(JsonElement id, object? result) =>
        Console.WriteLine(JsonSerializer.Serialize(new { id, result }));

    private static int ReportLogin(string[] args)
    {
        if (Array.IndexOf(args, "status") != Array.IndexOf(args, "login") + 1)
            return 90;

        Record("login");
        File.WriteAllText("login-args.json", Invocation(args));
        if (File.Exists("login-unavailable"))
        {
            Console.Error.WriteLine("API key configured - fixture private detail");
            return 0;
        }

        Console.Error.WriteLine("Logged in using ChatGPT");
        return 0;
    }

    private static string Invocation(string[] args) =>
        JsonSerializer.Serialize(new
        {
            args,
            cwd = Directory.GetCurrentDirectory(),
            apiKeyPresent = Environment.GetEnvironmentVariable("OPENAI_API_KEY") is not null,
            codexApiKeyPresent = Environment.GetEnvironmentVariable("CODEX_API_KEY") is not null,
            accessTokenPresent = Environment.GetEnvironmentVariable("CODEX_ACCESS_TOKEN") is not null,
            baseUrlPresent = Environment.GetEnvironmentVariable("OPENAI_BASE_URL") is not null,
            fixtureCodexHomePreserved = Path.GetFileName(Environment.GetEnvironmentVariable("CODEX_HOME"))
                == "fixture-codex-home"
        });

    private static async Task<int> RunExecutionAsync(string[] args)
    {
        Record("exec");
        await File.WriteAllTextAsync("exec-args.json", Invocation(args));
        var model = args.Single(argument => argument.StartsWith("--model=", StringComparison.Ordinal));

        if (model == "--model=fixture-success-without-reading")
        {
            Console.Write(await File.ReadAllTextAsync(TestData.Fixture("exec-success.jsonl")));
            return 0;
        }

        if (model == "--model=fixture-hang")
        {
            Console.WriteLine("""{"type":"thread.started","thread_id":"fixture-interrupted-thread"}""");
            Console.WriteLine("""{"type":"turn.started"}""");
            Console.WriteLine("""{"type":"item.started","item":{"id":"shell","type":"command_execution"}}""");
            await Console.Out.FlushAsync();
            await File.WriteAllTextAsync("exec-started", Environment.ProcessId.ToString());
            await Task.Delay(Timeout.InfiniteTimeSpan);
        }

        var prompt = await Console.In.ReadToEndAsync();
        await File.WriteAllTextAsync("exec-prompt.txt", prompt);
        await Console.Error.WriteAsync(new string('x', 256 * 1024));
        if (model.StartsWith("--model=fixture-smoke", StringComparison.Ordinal))
        {
            Console.WriteLine("""{"type":"thread.started","thread_id":"fixture-private-session"}""");
            Console.WriteLine("""{"type":"turn.started"}""");
            if (model.EndsWith("-tools"))
                Console.WriteLine("""{"type":"item.completed","item":{"id":"fixture-private-item","type":"todo_list","payload":"fixture-private-tool"}}""");
            if (model.EndsWith("-incomplete"))
                Console.WriteLine("""{"type":"fixture.unknown","payload":"fixture-private-event"}""");
            var answer = model.EndsWith("-wrong") ? "fixture-private-wrong" : "  ORCHESTRATOR_READY  ";
            Console.WriteLine(JsonSerializer.Serialize(new { type = "item.completed", item = new { type = "agent_message", text = answer } }));
            Console.WriteLine("""{"type":"turn.completed","usage":{"input_tokens":20,"cached_input_tokens":1,"output_tokens":3}}""");
            return 0;
        }

        switch (model)
        {
            case "--model=fixture-success":
                Console.Write(await File.ReadAllTextAsync(TestData.Fixture("exec-success.jsonl")));
                return 0;
            case "--model=fixture-tools":
                Console.Write(await File.ReadAllTextAsync(TestData.Fixture("exec-tools.jsonl")));
                return 0;
            case "--model=fixture-no-tools":
                Console.WriteLine("""{"type":"thread.started","thread_id":"fixture-no-tools"}""");
                Console.WriteLine("""{"type":"turn.started"}""");
                Console.WriteLine("""{"type":"turn.completed","usage":{"input_tokens":70,"cached_input_tokens":50,"output_tokens":30}}""");
                return 0;
            case "--model=fixture-incomplete-tools":
                Console.WriteLine("""{"type":"thread.started","thread_id":"fixture-incomplete"}""");
                Console.WriteLine("""{"type":"turn.started"}""");
                Console.WriteLine("""{"type":"item.started","item":{"id":"shell","type":"command_execution"}}""");
                Console.WriteLine("""{"type":"item.started","item":{"type":"command_execution"}}""");
                Console.WriteLine("""{"type":"item.updated","item":{"id":124,"type":"mcp_tool_call"}}""");
                Console.WriteLine("""{"type":"turn.completed","usage":{"input_tokens":70,"cached_input_tokens":50,"output_tokens":30}}""");
                return 0;
            case "--model=fixture-old":
                Console.WriteLine("""{"type":"turn.completed","usage":{"input_tokens":70,"cached_input_tokens":50,"output_tokens":30}}""");
                return 0;
            case "--model=fixture-agent-failed":
                Console.WriteLine("""{"type":"thread.started","thread_id":"fixture-failed-thread"}""");
                Console.WriteLine("""{"type":"turn.failed","error":{"message":"fixture private detail"}}""");
                return 1;
            case "--model=fixture-processing-error":
                return 17;
            case "--model=fixture-malformed":
                Console.WriteLine("not json");
                return 0;
            default:
                return 89;
        }
    }
}
