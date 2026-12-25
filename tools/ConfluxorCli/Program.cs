using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Confluxor.Cli;
using Confluxor.Clients;

return await MainAsync(args);

static async Task<int> MainAsync(string[] args)
{
    if (args is ["--version"])
    {
        var version = typeof(EngineerClient).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        Console.WriteLine(version?.InformationalVersion ?? "unknown");
        return 0;
    }
    if (args is [] or ["help" or "--help" or "-h"]) return CommandHelp.Show([], Console.Out);
    var leadingHelp = args[0] == "help";
    if (leadingHelp) args = args[1..];
    const string emptyLoopbackCaGuidance = "Supply a nonempty PEM path after --loopback-ca.";

    string? ManagementCaHelpError(string? path, bool complete)
    {
        if (path is null) return null;
        if (path.Length == 0) return emptyLoopbackCaGuidance;
        // Help checks path syntax only; it must not open the file or resolve the path.
        return complete && !Path.IsPathFullyQualified(path)
            ? "Supply an absolute PEM path after --loopback-ca." : null;
    }

    int UsageFailure(string guidance, string[] target, bool machineJson = false, bool? launcher = false)
    {
        // Compatibility payload for ordinary launcher failures. Keep explanations
        // and contextual syntax separate, and do not emit a payload for help.
        const string legacyUsage = "confluxor local [--profile NAME] [--owner bootstrap] [--json] [command] | confluxor [--loopback-ca <public-ca.pem>] login <public-registration.json> [--issuer-ca <issuer-ca.pem>] | issuer-check <public-registration.json> [--issuer-ca <issuer-ca.pem>] | --loopback-ca <public-ca.pem> local-login <https-loopback-origin> [--owner bootstrap|exception] | --origin <https-origin> [--workspace <uuid>] --token-stdin [--json] <command> | help";
        var exit = leadingHelp ? 2 : Failure(legacyUsage, machineJson);
        Console.Error.WriteLine(guidance);
        CommandHelp.Hint(target, [], launcher);
        return exit;
    }

    var json = false;
    string[] topic = [];
    try
    {
        if (args is ["local", .. var local]) return await RunLocalAccountAsync(local, leadingHelp);
        string? loopbackCa = null;
        if (args is ["--loopback-ca", var ca, "--origin" or "login" or "local-login", ..])
        {
            loopbackCa = ca;
            args = args[2..];
        }
        if (args is ["login" or "issuer-check" or "local-login", ..])
        {
            topic = [args[0]];
            if (CommandHelp.Handle(args, leadingHelp, [], launcher: true,
                prerequisite: (target, complete) => ManagementCaHelpError(loopbackCa, complete) ??
                    (complete && target is ["local-login", ..] && loopbackCa is null
                        ? "Supply --loopback-ca before local-login." : null)) is { } launcherHelp)
                return launcherHelp;
            if (args is ["login" or "issuer-check", var path, .. var issuerTrust] &&
                issuerTrust is ([] or ["--issuer-ca", _]))
            {
                if (args[0] == "login" && (Console.IsInputRedirected || Console.IsOutputRedirected))
                    return LaunchFailure("Interactive login requires a terminal.", topic, launcher: true);
                var registration = ReadRegistration(path);
                using var issuerRoot = issuerTrust.Length == 0 ? null : PrivateHttps.ReadIssuerAnchor(issuerTrust[1]);
                var signIn = new PublicClientSignIn(registration.Identity);
                if (args[0] == "issuer-check")
                {
                    await signIn.VerifyIssuerAsync(issuerRoot, CancellationToken.None);
                    Console.WriteLine("Issuer discovery verified.");
                    return 0;
                }
                using var apiRoot = loopbackCa is null ? null : ReadLoopbackTrust(registration.Origin, loopbackCa);
                using var interactiveHttp = CreateManagementClient(apiRoot);
                var client = new EngineerClient(interactiveHttp, registration.Origin, Console.Out, privateLoopback: apiRoot is not null);
                client.SignIn(await signIn.SignInAsync(issuerRoot, CancellationToken.None));
                return await CommandHelp.RunSessionAsync(client, localAccount: false,
                    canExportOverPrivateLoopback: apiRoot is not null && registration.Origin.IsLoopback);
            }
            if (args is ["local-login", var address, .. var owner])
            {
                if (Console.IsInputRedirected || Console.IsOutputRedirected)
                    return LaunchFailure("Interactive login requires a terminal.", topic, launcher: true);
                if (loopbackCa is null || !Uri.TryCreate(address, UriKind.Absolute, out var localOrigin) ||
                    !EngineerClient.ValidOrigin(localOrigin) || localOrigin.Host != "127.0.0.1" ||
                    owner is not ([] or ["--owner", "bootstrap" or "exception"]))
                    return UsageFailure("Use --loopback-ca with the approved CA and HTTPS loopback origin.", topic, launcher: true);
                using var apiRoot = ReadLoopbackTrust(localOrigin, loopbackCa);
                using var proofHttp = CreateLoopbackClient(apiRoot, TimeSpan.FromMinutes(2));
                using var interactiveHttp = CreateLoopbackClient(apiRoot, EngineerClient.ExtendedOperationDeadline);
                var endpoint = new Uri(localOrigin, "/api/v1/local-identity");
                var client = new EngineerClient(interactiveHttp, localOrigin, Console.Out, privateLoopback: true);
                var localToken = await LocalSignInAsync(proofHttp, endpoint, owner.Length == 0 ? "session" : owner[1]);
                try
                {
                    client.SignIn(localToken);
                    return await CommandHelp.RunSessionAsync(client, localAccount: false,
                        canExportOverPrivateLoopback: localOrigin.IsLoopback);
                }
                finally
                {
                    client.Logout();
                    await EndLocalSessionAsync(interactiveHttp, endpoint, localToken);
                }
            }
            return UsageFailure("Supply the required arguments in the order shown.", topic, launcher: true);
        }
        if (args is not ["--origin", _, ..])
        {
            const string guidance = "Choose local, interactive login, or managed --origin with --token-stdin.";
            var target = CommandHelp.AfterMisplacedLauncherOptions(args, local: false);
            var help = target.Length == args.Length
                ? CommandHelp.Handle(args, leadingHelp, [], launcher: null)
                : CommandHelp.MalformedLauncherHelp(target, leadingHelp, [], guidance, launcher: null);
            return help ?? UsageFailure(guidance, target, launcher: null);
        }
        var scoped = args is ["--origin", _, "--workspace", _, ..];
        var tokenIndex = scoped ? 4 : 2;
        var commandIndex = tokenIndex + 1;
        var validOrigin = Uri.TryCreate(args[1], UriKind.Absolute, out var origin) && EngineerClient.ValidOrigin(origin);
        if (!leadingHelp && args.Length == tokenIndex + 1 && CommandHelp.Marker(args[tokenIndex]) && validOrigin &&
            (!scoped || Guid.TryParseExact(args[3], "D", out var helpWorkspace) && helpWorkspace != Guid.Empty))
        {
            if (loopbackCa is not { Length: 0 }) return CommandHelp.Show([], Console.Out);
            Console.Error.WriteLine(emptyLoopbackCaGuidance);
            CommandHelp.Show([], Console.Error);
            return 2;
        }
        if (args.Length <= tokenIndex || args[tokenIndex] != "--token-stdin")
        {
            const string guidance = "Managed commands require --token-stdin before the command.";
            var target = CommandHelp.AfterMisplacedLauncherOptions(
                args.Length > tokenIndex ? args[tokenIndex..] : [], local: false);
            return CommandHelp.MalformedLauncherHelp(target, leadingHelp, [], guidance)
                ?? UsageFailure(guidance, target);
        }
        json = args.Length > commandIndex && args[commandIndex] == "--json";
        var commandArgs = args[(commandIndex + (json ? 1 : 0))..];
        const string invalidOriginGuidance = "Supply a valid HTTPS origin without an application path.";
        var workspace = Guid.Empty;
        var validWorkspace = !scoped || Guid.TryParseExact(args[3], "D", out workspace) && workspace != Guid.Empty;
        const string invalidWorkspaceGuidance = "Supply a nonempty workspace UUID from workspace list.";
        if (leadingHelp && commandArgs.Length == 0)
            return UsageFailure(!validOrigin ? invalidOriginGuidance : !validWorkspace ? invalidWorkspaceGuidance :
                loopbackCa is { Length: 0 } ? emptyLoopbackCaGuidance : "Supply a command after --token-stdin and any --json flag.", commandArgs);
        // Verify the context only after identifying a help request. A marker
        // consumed as an operand must not change normal error precedence.
        var recoveryTarget = CommandHelp.AfterMisplacedLauncherOptions(commandArgs, local: false);
        topic = recoveryTarget; // Diagnostics only; validate and dispatch the original tail.
        var misplacedOptions = recoveryTarget.Length != commandArgs.Length;
        if (misplacedOptions && CommandHelp.MalformedLauncherHelp(recoveryTarget, leadingHelp, [],
            "Place managed launcher flags before the command in the order shown.") is { } malformedHelp)
            return malformedHelp;
        if (!misplacedOptions && CommandHelp.Handle(commandArgs, leadingHelp, [], prerequisite: (target, complete) =>
        {
            if (!validOrigin) return invalidOriginGuidance;
            if (!validWorkspace) return invalidWorkspaceGuidance;
            if (ManagementCaHelpError(loopbackCa, complete) is { } caError) return caError;
            if (!complete) return null;
            if (target is ["exit"]) return CommandHelp.ExitSessionOnlyGuidance;
            if (!scoped && !EngineerClient.AllowsWorkspaceFreeCommand(target, includeTrailingOptions: true))
                return "This managed command needs --workspace UUID before --token-stdin. Find an ID with workspace list.";
            if (target is ["candidate", "approve", ..] or ["run", "apply-intent", ..] or ["report", "outcome", ..])
                return $"Run {target[0]} {target[1]} inside a terminal session opened with local, login or local-login, not as a managed one-shot command.";
            // Match ReadLoopbackTrust: localhost and IPv6 loopback are not supported.
            var ipv4Loopback = origin!.Host == "127.0.0.1";
            if (target is ["run", "export-intent", ..] && (!ipv4Loopback || loopbackCa is null))
                return CommandHelp.ManagedExportPrerequisite;
            if (loopbackCa is not null && !ipv4Loopback)
                return "Use --loopback-ca PEM only with the approved private HTTPS loopback management origin on 127.0.0.1.";
            return null;
        }) is { } managedHelp) return managedHelp;
        if (!validOrigin)
            return UsageFailure(invalidOriginGuidance, topic, json);
        if (commandArgs.Length == 0 || !Console.IsInputRedirected)
            return UsageFailure("Supply a command and redirect the authorized credential to stdin.", topic, json);
        if (CommandHelp.Check(commandArgs) is { } badCommand)
            return CommandHelp.Reject(badCommand, topic, [], json);
        if (commandArgs is ["candidate", "approve", ..])
        {
            if (json) Console.WriteLine("{\"version\":1,\"status\":\"interactive-approval-required\",\"httpStatus\":403,\"data\":null}");
            else Console.Error.WriteLine("Publication approval requires an interactive login session.");
            CommandHelp.Hint(topic, []);
            return 5;
        }
        if (commandArgs is ["run", "apply-intent", ..] or ["report", "outcome", ..])
            return CommandHelp.Reject(commandArgs[0] == "run" ? "interactive-approval-required" : "interactive-outcome-confirmation-required", commandArgs, [], json);
        if (!scoped && !EngineerClient.AllowsWorkspaceFreeCommand(commandArgs, includeTrailingOptions: true))
            return UsageFailure("This managed command needs --workspace UUID before --token-stdin. Find an ID with workspace list.", topic, json);
        if (!validWorkspace) return CommandHelp.ManagedWorkspaceDenied(topic, json, malformed: true);
        // Never prompt for or accept credentials on the argument vector/environment.
        using var rootCertificate = loopbackCa is null ? null : ReadLoopbackTrust(origin!, loopbackCa);
        using var http = CreateManagementClient(rootCertificate);
        var token = await ReadTokenAsync().WaitAsync(TimeSpan.FromSeconds(15));
        if (token is null)
        {
            const string message = "Credential input unavailable.";
            var exit = Failure(message, json);
            if (json) Console.Error.WriteLine(message);
            Console.Error.WriteLine("Supply an authorized credential on redirected stdin, not in the argument list.");
            Console.Error.WriteLine("Managed syntax: confluxor --origin HTTPS_ORIGIN [--workspace UUID] --token-stdin [--json] COMMAND");
            CommandHelp.Hint(topic, []);
            return exit;
        }
        var machine = new EngineerClient(http, origin!, Console.Out, privateLoopback: rootCertificate is not null);
        machine.SignIn(token);
        // Workspace membership is validated before any requested command. Its response is not cached.
        if (scoped && await CommandHelp.SelectManagedWorkspaceAsync(machine, workspace, topic, json) is { } workspaceFailure)
            return workspaceFailure;
        return await CommandHelp.ExecuteOneShotAsync(machine, commandArgs, json, local: false,
            managedPrivateLoopback: rootCertificate is not null && origin!.IsLoopback);
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or
        CryptographicException or ArgumentException or InvalidOperationException or HttpRequestException or OperationCanceledException or TimeoutException or KeyNotFoundException or FormatException)
    { return LaunchFailure("Client operation failed. No credential or protocol details were logged.", topic, json,
        launcher: topic is ["login" or "local-login" or "issuer-check"] ? true : false); }

}

static int LaunchFailure(string message, string[] topic, bool json = false, bool local = false, bool? launcher = false)
{
    var code = Failure(message, json);
    CommandHelp.Hint(topic, local ? ["local"] : [], launcher);
    return code;
}

static async Task<int> RunLocalAccountAsync(string[] args, bool leadingHelp)
{
    string? name = null;
    if (args is ["--profile", var selected, .. var remaining])
    {
        name = selected;
        args = remaining;
    }
    var purpose = "session";
    if (args is ["--owner", "bootstrap", .. var ownerCommand])
    {
        purpose = "bootstrap";
        args = ownerCommand;
    }
    var json = args is ["--json", ..];
    if (json) args = args[1..];
    var diagnosticArgs = args;
    var misplacedOptions = args is ["--profile" or "--owner" or "--json", ..];
    if (misplacedOptions)
    {
        const string guidance = "Choose the local profile and command explicitly.";
        diagnosticArgs = CommandHelp.AfterMisplacedLauncherOptions(args, local: true);
        if (CommandHelp.MalformedLauncherHelp(diagnosticArgs, leadingHelp, ["local"], guidance) is { } malformedHelp)
            return malformedHelp;
        if (args[0] != "--json") return LaunchFailure(guidance, diagnosticArgs, json, local: true);
        // The launcher consumes only the first --json. Leave the duplicate in
        // the command tail so preflight still checks suffixes before command shape.
    }
    if (json && args.Length == 0)
    {
        if (!leadingHelp)
            return LaunchFailure("Choose the local profile and command explicitly.", [], json, local: true);
        Console.Error.WriteLine("Supply a local command after --json.");
        CommandHelp.Hint([], ["local"]);
        return 2;
    }
    if (!misplacedOptions && CommandHelp.Handle(args, leadingHelp, ["local"], prerequisite: (target, complete) =>
    {
        if (name is not null &&
            (name.Length is < 1 or > 32 || name == "default" || !char.IsAsciiLetterLower(name[0]) ||
             !char.IsAsciiLetterOrDigit(name[^1]) || name.Contains("--", StringComparison.Ordinal) ||
             name.Any(c => !(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))))
            return "Supply a valid named local profile, or omit --profile for the default.";
        if (complete && target is ["exit"]) return CommandHelp.ExitSessionOnlyGuidance;
        if (complete && ConfirmationStatus(target) is not null)
            return $"Run {target[0]} {target[1]} inside a terminal session opened with local, login or local-login, not as a local one-shot command.";
        if (complete && purpose != "bootstrap" && target is ["bootstrap", "personal-workspace", ..])
            return "Local bootstrap personal-workspace requires --owner bootstrap before the command. If you are not already authorized, follow the approved onboarding procedure (#42) or contact your deployment administrator.";
        if (complete && purpose == "bootstrap" && CommandHelp.NeedsSelectedWorkspace(target))
            return CommandHelp.BootstrapWorkspaceGuidance;
        return null;
    }) is { } help) return help;
    if (args.Length == 0 && Console.IsInputRedirected)
        return LaunchFailure("Supply a local command or use a terminal for the command shell.", [], local: true);
    if (args.Length > 0 && CommandHelp.Check(args) is { } badCommand)
        return CommandHelp.Reject(badCommand, diagnosticArgs, ["local"], json);
    if (ConfirmationStatus(args) is { } confirmationStatus)
        return CommandHelp.Reject(confirmationStatus, args, ["local"], json);

    static string? ConfirmationStatus(string[] command) => command switch
    {
        ["candidate", "approve", ..] or ["run", "apply-intent", ..] => "interactive-approval-required",
        ["report", "outcome", ..] => "interactive-outcome-confirmation-required",
        _ => null
    };

    try
    {
        var profile = LocalAccountProfile.Read(name);
        using var anchor = X509Certificate2.CreateFromPem(profile.Anchor);
        using var proofHttp = CreateLoopbackClient(anchor, TimeSpan.FromSeconds(10));
        using var apiHttp = CreateLoopbackClient(anchor, EngineerClient.ExtendedOperationDeadline);
        var endpoint = new Uri(profile.Origin, "/api/v1/local-identity");
        var bearer = await LocalSignInAsync(proofHttp, endpoint, purpose, profile.Proof);
        var client = new EngineerClient(apiHttp, profile.Origin, Console.Out, privateLoopback: true);
        try
        {
            client.SignIn(bearer);
            if (purpose == "session")
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(profile.Origin, "/api/v1/session/workspaces?limit=1"));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                using var reply = await proofHttp.SendAsync(request);
                reply.EnsureSuccessStatusCode();
                using var page = JsonDocument.Parse(await reply.Content.ReadAsByteArrayAsync());
                if (await CommandHelp.SelectLocalDefaultWorkspaceAsync(client, page.RootElement, args,
                    message => Failure(message, json)) is { } workspaceFailure)
                    return workspaceFailure;
            }
            if (args.Length == 0) return await CommandHelp.RunSessionAsync(client, localAccount: true,
                canExportOverPrivateLoopback: profile.Origin.IsLoopback);
            return await CommandHelp.ExecuteOneShotAsync(client, args, json, local: true, managedPrivateLoopback: false,
                bootstrapOwner: purpose == "bootstrap");
        }
        finally
        {
            client.Logout();
            await EndLocalSessionAsync(apiHttp, endpoint, bearer);
        }
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or
        CryptographicException or ArgumentException or InvalidOperationException or HttpRequestException or OperationCanceledException or TimeoutException or KeyNotFoundException or FormatException)
    {
        var exit = Failure("Client operation failed. No credential or protocol details were logged.", json);
        Console.Error.WriteLine("Check that the selected profile is prepared and its Worker is running.");
        CommandHelp.Hint(args, ["local"]);
        return exit;
    }
}

// The original session loop is in the read-only suffix of this file. All
// interactive launchers now use the help-aware loop in CommandHelp instead.
#pragma warning disable CS8321

static async Task<int> RunSessionAsync(EngineerClient client, bool localAccount = false)
{
    Console.Error.WriteLine(localAccount
        ? "Connected to the personal installation. Exit closes this session."
        : "Signed in for this process only. Select a workspace. logout clears the session; exit closes it.");
    while (true)
    {
        Console.Error.Write("confluxor> ");
        var line = Console.ReadLine();
        if (line is null || string.Equals(line.Trim(), "exit", StringComparison.OrdinalIgnoreCase))
        {
            client.Logout();
            return 0;
        }
        var command = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (command.Length == 0) continue;
        var exitCode = await client.ExecuteAsync(command, false, false, prompt =>
        { Console.Error.WriteLine(prompt); return Task.FromResult(Console.ReadLine()); });
        if (!client.IsSignedIn) return exitCode;
    }
}

static async Task<string> LocalSignInAsync(HttpClient client, Uri endpoint, string purpose, string? proof = null)
{
    using (var profile = await client.GetAsync(endpoint))
    {
        profile.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await profile.Content.ReadAsByteArrayAsync());
        if (json.RootElement.ValueKind != JsonValueKind.Object ||
            json.RootElement.EnumerateObject().Count() != (proof is null ? 1 : 2) ||
            json.RootElement.GetProperty("available").ValueKind != JsonValueKind.True ||
            proof is not null && json.RootElement.GetProperty("account").ValueKind != JsonValueKind.True)
            throw new InvalidOperationException("Native identity profile unavailable.");
    }
    // The parsed command selects this value from a closed set.
    using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
    {
        Content = new StringContent($"{{\"purpose\":\"{purpose}\"}}", Encoding.UTF8, "application/json"),
    };
    if (proof is not null) request.Headers.Add("X-Confluxor-Account-Proof", proof);
    using var response = await client.SendAsync(request);
    response.EnsureSuccessStatusCode();
    using var result = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
    var payload = result.RootElement;
    if (payload.ValueKind != JsonValueKind.Object || payload.EnumerateObject().Count() != 2 ||
        payload.GetProperty("accessToken").GetString() is not { Length: > 0 and <= 8185 } token ||
        token.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '~' or '+' or '/' or '-' or '=')) ||
        !payload.GetProperty("expiresIn").TryGetInt32(out var expiresIn) || expiresIn < 1 || expiresIn > (purpose == "session" ? 600 : 60))
        throw new InvalidOperationException("Native identity response unavailable.");
    return token;
}

static async Task EndLocalSessionAsync(HttpClient client, Uri endpoint, string token)
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
    using var request = new HttpRequestMessage(HttpMethod.Delete, endpoint);
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    try
    {
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.Unauthorized)
            Console.Error.WriteLine("The local session ended. The service did not confirm credential withdrawal.");
    }
    catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
    {
        Console.Error.WriteLine("The local session ended. The service did not confirm credential withdrawal.");
    }
}

static X509Certificate2 ReadLoopbackTrust(Uri origin, string file)
{
    if (origin.Host != "127.0.0.1" || !Path.IsPathFullyQualified(file) || new FileInfo(file).Length is <= 0 or > 32768)
        throw new ArgumentException("Explicit trust requires an IPv4 loopback origin and a bounded PEM file.");
    return X509Certificate2.CreateFromPem(File.ReadAllText(file));
}

static HttpClient CreateManagementClient(X509Certificate2? loopbackRoot)
{
    if (loopbackRoot is not null) return CreateLoopbackClient(loopbackRoot, EngineerClient.ExtendedOperationDeadline);
    var client = PublicClientSignIn.CreateClient();
    client.Timeout = EngineerClient.ExtendedOperationDeadline;
    return client;
}

static HttpClient CreateLoopbackClient(X509Certificate2 root, TimeSpan? timeout = null) =>
    new(PrivateHttps.CreateHandler(root, X509RevocationMode.Offline))
    { Timeout = timeout ?? TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 131072 };

static int Failure(string message, bool json = false)
{
    if (json) Console.WriteLine("{\"version\":1,\"status\":\"invalid-or-unavailable\",\"httpStatus\":0,\"data\":null}");
    else Console.Error.WriteLine(message);
    return 2;
}

static (Uri Origin, PublicClientRegistration Identity) ReadRegistration(string path)
{
    if (new FileInfo(path).Length is <= 0 or > 16384) throw new ArgumentException("Registration size.");
    using var document = JsonDocument.Parse(File.ReadAllBytes(path));
    var root = document.RootElement;
    string[] fields = ["origin", "issuer", "discovery", "authorizationEndpoint", "tokenEndpoint", "clientId", "redirectUri", "resourceParameter", "resource", "scope"];
    if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != fields.Length ||
        root.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != fields.Length ||
        root.EnumerateObject().Any(p => !fields.Contains(p.Name, StringComparer.Ordinal) || p.Value.ValueKind != JsonValueKind.String))
        throw new ArgumentException("Registration fields.");
    string Field(string name) => root.GetProperty(name).GetString() ?? throw new ArgumentException("Registration field.");
    var origin = new Uri(Field("origin"));
    if (!EngineerClient.ValidOrigin(origin)) throw new ArgumentException("Origin.");
    return (origin, new(new(Field("issuer")), new(Field("discovery")), new(Field("authorizationEndpoint")),
        new(Field("tokenEndpoint")), Field("clientId"), new(Field("redirectUri")), Field("resourceParameter"),
        Field("resource"), Field("scope")));
}

static async Task<string?> ReadTokenAsync()
{
    var buffer = new char[8186];
    var length = 0;
    while (length < buffer.Length)
    {
        var count = await Console.In.ReadAsync(buffer.AsMemory(length, 1));
        if (count == 0 || buffer[length] == '\n') return length == 0 ? null : new string(buffer, 0, length).TrimEnd('\r');
        length++;
    }
    throw new ArgumentException("Credential too long.");
}
