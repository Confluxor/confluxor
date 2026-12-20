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
    const string usage = "confluxor local [--profile NAME] [--owner bootstrap] [--json] [command] | confluxor [--loopback-ca <public-ca.pem>] login <public-registration.json> [--issuer-ca <issuer-ca.pem>] | issuer-check <public-registration.json> [--issuer-ca <issuer-ca.pem>] | --loopback-ca <public-ca.pem> local-login <https-loopback-origin> [--owner bootstrap|exception] | --origin <https-origin> [--workspace <uuid>] --token-stdin [--json] <command> | help";
    if (args is ["--version"])
    {
        var version = typeof(EngineerClient).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        Console.WriteLine(version?.InformationalVersion ?? "unknown");
        return 0;
    }
    if (args is ["help" or "--help" or "-h"] or [])
    {
        Console.WriteLine(usage);
        Console.WriteLine("Commands: bootstrap status; bootstrap personal-workspace OPERATION OWNER DISPLAY_NAME; platform capabilities|configuration|observability|infrastructure|runtime|queue|trust|incidents|providers|finance|governance|governance-rules|governance-decisions|governance-exceptions|telemetry-deliveries|quality|drift; platform allocation metered|prepaid [create OP VERSION TO AMOUNT | transfer OP VERSION FROM TO AMOUNT | reverse OP VERSION SOURCE]; platform qualification start|status OPERATION; platform credentials; platform credential REF; platform validate-credential OPERATION REF VERSION RECEIPT; platform verify-credential-custody OPERATION REF VERSION RECEIPT; platform create-workspace OPERATION GRANT_SHA256 DISPLAY_NAME; platform recovery-receipt WORKSPACE JOB RECEIPT EXPECTED_VERSION; platform billing-reconcile WORKSPACE JOB RECEIPT EXPECTED_VERSION; platform ceiling OPERATION ACCOUNT EXPECTED_VERSION CEILING; platform models PROVIDER; platform telemetry-profile; platform telemetry-profile stage|activate|rollback OP EXPECTED_VERSION INVENTORY GENERATION_OR_SOURCE_VERSION; platform models-receipt PROVIDER; platform model-qualification PROVIDER; platform execution; platform execution declare OP VERSION INVENTORY BASE TARGET; platform execution activate OP VERSION INVENTORY BASE TARGET DECLARATION SOURCE; platform routing; platform routing declare OP VERSION INVENTORY BASE TARGET; platform routing activate OP VERSION INVENTORY BASE TARGET DECLARATION SOURCE; platform provider-registration; platform provider-registration declare OP VERSION INVENTORY BASE PROVIDER ACTION TARGET; platform provider-registration activate OP VERSION INVENTORY BASE PROVIDER ACTION TARGET DECLARATION SOURCE; platform provider-config; platform provider-config input-limits [set OP REV PROVIDER WORDS BYTES]; platform provider-config plan VERSION INVENTORY GENERATION; platform provider-config stage OP VERSION INVENTORY GENERATION PLAN; platform provider-config activate|rollback OP VERSION INVENTORY SOURCE; platform engineering generations; platform engineering stage|activate|rollback OP EXPECTED_VERSION INVENTORY_SHA256 GENERATION_OR_SOURCE_VERSION; platform lifecycle; platform maintenance status | begin OP EXPECTED_EPOCH | end OP EXPECTED_EPOCH; platform stage OP EXPECTED_VERSION BASE_REVISION ADMISSION DISPATCH PUBLICATION [DISABLED_PROVIDER...]; platform activate|rollback OP EXPECTED_VERSION BASE_REVISION SOURCE_VERSION; platform plan REVISION ADMISSION DISPATCH PUBLICATION [DISABLED_PROVIDER...], using enabled or disabled for each switch; workspace routing-policy; workspace restrict-routing OPERATION EXPECTED_REVISION INSTALLATION_SHA256 MAX_FALLBACKS PROVIDERS_CSV_OR_DASH FUNDING_CSV_OR_DASH [MODEL_REF...]; workspace governance-delegation PRINCIPAL RULE; workspace set-governance-delegation PRINCIPAL RULE OPERATION EXPECTED_REVISION GRANT_SHA256 POLICY_VERSION POLICY_SHA256 active|withdrawn [EXPIRES_UTC]; workspace governance-evidence RULE POLICY_VERSION; workspace list [--after UUID] [--limit N]; workspace UUID; workspace settings; workspace providers; workspace provider-input-limits OP REV INSTALLATION_SHA256 EFFECTIVE_PROVIDERS_CSV_OR_DASH [PROVIDER WORDS BYTES]...; workspace delegated-providers; workspace provider-delegation PRINCIPAL; workspace change-provider-delegation OPERATION PRINCIPAL EXPECTED_REVISION GRANT_SHA256 active|withdrawn [EXPIRES_UTC]; workspace restrict-providers OPERATION EXPECTED_REVISION INSTALLATION_SHA256 [PROVIDER...]; workspace allowance OPERATION FUNDING LIMIT_USD OPENING_CONSUMED_USD; workspace rename OPERATION EXPECTED_REVISION POLICY_SHA256 DISPLAY_NAME; project list [--after UUID] [--limit N]; project create personal|shared NAME OPERATION; project members|profiles PROJECT [--after UUID] [--limit N]; project set-member PROJECT PRINCIPAL grant|revoke EXPECTED_REVISION OPERATION; project save-profile PROJECT new|PROFILE EXPECTED_REVISION NAME POLICY OPERATION; task list|show UUID; source status|sync|reconcile CONNECTION CONTAINER; run intent PROJECT PROFILE PROFILE_REVISION Analyze|Assist|Build OPERATION prompt FILE | task TASK REVISION [--supersedes RUN]; run capture-source OPERATION EXPECTED_RUN; run execute-intent OPERATION; run review-intent OPERATION; run export-intent OPERATION; run apply-intent OPERATION DIGEST; run start TASK RUN Analyze|Assist|Build; run cancel TASK RUN; run show TASK RUN; run output TASK RUN; run graph TASK RUN; observe execution|financial|self-financial|quality|providers FROM UNTIL (UTC dates, up to 31 days); observe run TASK RUN [CURSOR]; observe exception-history WORKSPACE GRANT [CURSOR]; observe run-governance TASK RUN [--after REQUEST] [--limit 1..25]; observe run-unresolved TASK RUN; observe run-incidents TASK RUN; observe run-provider-evidence TASK RUN; observe incidents|policies; observe incident RULE; observe policy RULE AFTER_VERSION; observe ack RULE REVISION; run history TASK; run history TASK RUN [--after-version VERSION] [--limit 1..100]; run continue TASK RUN; questions list|answer RUN FILE; assist continue TASK RUN; balance; usage FROM TO; recovery list [--after JOB] [--limit N]; recovery resolve JOB DISPATCH VERSION; candidate show|manifest|approve TASK RUN; candidate publish|reconcile TASK RUN DIGEST; report self|self-financial|aggregate WEEK; report member MEMBER WEEK; report task TASK; report outcome TASK FILE (interactive confirmation only); logout. WEEK is a Monday yyyy-MM-dd UTC. Read commands allow --poll 1..20. Use platform governance --before CURSOR for earlier retained decisions. Approval requires interactive login.");
        return 0;
    }
    try
    {
        if (args is ["local", .. var local]) return await RunLocalAccountAsync(local);
        string? loopbackCa = null;
        if (args is ["--loopback-ca", var ca, "--origin" or "login" or "local-login", ..])
        {
            loopbackCa = ca;
            args = args[2..];
        }
        if (args is ["login" or "issuer-check", var path, .. var issuerTrust] &&
            issuerTrust is ([] or ["--issuer-ca", _]))
        {
            if (args[0] == "login" && (Console.IsInputRedirected || Console.IsOutputRedirected))
                return Failure("Interactive login requires a terminal.");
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
            return await RunSessionAsync(client);
        }
        if (args is ["local-login", var address, .. var owner])
        {
            if (Console.IsInputRedirected || Console.IsOutputRedirected) return Failure("Interactive login requires a terminal.");
            if (loopbackCa is null || !Uri.TryCreate(address, UriKind.Absolute, out var localOrigin) ||
                !EngineerClient.ValidOrigin(localOrigin) || localOrigin.Host != "127.0.0.1" ||
                owner is not ([] or ["--owner", "bootstrap" or "exception"]))
                return Failure(usage);
            using var apiRoot = ReadLoopbackTrust(localOrigin, loopbackCa);
            using var proofHttp = CreateLoopbackClient(apiRoot, TimeSpan.FromMinutes(2));
            using var interactiveHttp = CreateLoopbackClient(apiRoot, EngineerClient.ExtendedOperationDeadline);
            var endpoint = new Uri(localOrigin, "/api/v1/local-identity");
            var client = new EngineerClient(interactiveHttp, localOrigin, Console.Out, privateLoopback: true);
            var localToken = await LocalSignInAsync(proofHttp, endpoint, owner.Length == 0 ? "session" : owner[1]);
            try
            {
                client.SignIn(localToken);
                return await RunSessionAsync(client);
            }
            finally
            {
                client.Logout();
                await EndLocalSessionAsync(interactiveHttp, endpoint, localToken);
            }
        }
        var scoped = args is ["--origin", _, "--workspace", _, "--token-stdin", ..];
        var commandIndex = scoped ? 5 : 3;
        if ((!scoped && args is not ["--origin", _, "--token-stdin", ..]) || args.Length <= commandIndex ||
            !Uri.TryCreate(args[1], UriKind.Absolute, out var origin) || !EngineerClient.ValidOrigin(origin) || !Console.IsInputRedirected)
            return Failure(usage, args.Contains("--json", StringComparer.Ordinal));
        var json = args[commandIndex] == "--json";
        var commandArgs = args[(commandIndex + (json ? 1 : 0))..];
        if (!scoped && !EngineerClient.AllowsWorkspaceFreeCommand(commandArgs, includeTrailingOptions: true))
            return Failure(usage, json);
        if (commandArgs is ["candidate", "approve", ..])
        {
            if (json) Console.WriteLine("{\"version\":1,\"status\":\"interactive-approval-required\",\"httpStatus\":403,\"data\":null}");
            else Console.Error.WriteLine("Publication approval requires an interactive login session.");
            return 5;
        }
        // Never prompt for or accept credentials on the argument vector/environment.
        using var rootCertificate = loopbackCa is null ? null : ReadLoopbackTrust(origin, loopbackCa);
        using var http = CreateManagementClient(rootCertificate);
        var token = await ReadTokenAsync().WaitAsync(TimeSpan.FromSeconds(15));
        if (token is null) return Failure("Credential input unavailable.", json);
        var machine = new EngineerClient(http, origin, Console.Out, privateLoopback: rootCertificate is not null);
        machine.SignIn(token);
        // Workspace membership is validated before any requested command. Its response is not cached.
        if (scoped && (!Guid.TryParseExact(args[3], "D", out var workspace) || !await machine.SelectWorkspaceAsync(workspace)))
        {
            if (json) Console.WriteLine("{\"version\":1,\"status\":\"workspace-denied\",\"httpStatus\":0,\"data\":null}");
            else Console.Error.WriteLine("Workspace selection denied; no command was sent.");
            return 5;
        }
        return await machine.ExecuteAsync(commandArgs, true, json);
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or
        CryptographicException or ArgumentException or InvalidOperationException or HttpRequestException or OperationCanceledException or TimeoutException or KeyNotFoundException or FormatException)
    { return Failure("Client operation failed. No credential or protocol details were logged.", args.Contains("--json", StringComparer.Ordinal)); }
}

static async Task<int> RunLocalAccountAsync(string[] args)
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
    if (args is ["--profile" or "--owner", ..] || (json && args.Length == 0))
        return Failure("Choose the local profile and command explicitly.", json);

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
            if (page.RootElement.TryGetProperty("defaultPersonalWorkspace", out var personal) && personal.ValueKind == JsonValueKind.String &&
                Guid.TryParseExact(personal.GetString(), "D", out var workspace) &&
                !await client.SelectWorkspaceAsync(workspace))
                return Failure("The personal workspace is no longer authorized.", json);
        }

        if (args.Length == 0)
            return Console.IsInputRedirected ? Failure("Supply a local command or use a terminal for the command shell.") :
                await RunSessionAsync(client, localAccount: true);
        return await client.ExecuteAsync(args, machine: true, json: json);
    }
    finally
    {
        client.Logout();
        await EndLocalSessionAsync(apiHttp, endpoint, bearer);
    }
}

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
