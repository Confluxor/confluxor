using System.Net;
using System.Text;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;

internal static class ChatGptOAuthDiagnosticChecks
{
    private const string Secret = "sensitive-fixture-value";
    private static readonly Uri Callback = new("http://127.0.0.1:15342/auth/callback");

    internal static async Task RunAsync()
    {
        await Check("foreign-state", ChatGptOAuthStage.CallbackValidation, "operation rejected", 0);
        await Check("provider-denial", ChatGptOAuthStage.AuthorizationResponse, "authorization was declined or returned an error", 0);
        await Check("token-http", ChatGptOAuthStage.TokenExchange, "endpoint HTTP 400", 1);
        await Check("token-timeout", ChatGptOAuthStage.TokenExchange, "timed out or canceled", 1);
        await Check("missing-identity", ChatGptOAuthStage.IdentityToken, "operation rejected", 1);
        await Check("keys-http", ChatGptOAuthStage.SigningKeys, "endpoint HTTP 503", 2);
        await Check("invalid-identity", ChatGptOAuthStage.IdentityToken, "operation rejected", 2);

        AssertMessage(ChatGptOAuthStage.CallbackWait, new OperationCanceledException(Secret), "timed out or canceled");
        Console.WriteLine("PASS callback wait timeout diagnostic");
        AssertMessage(ChatGptOAuthStage.CredentialPersistence, new IOException(Secret), "operation rejected");
        Console.WriteLine("PASS credential persistence diagnostic");
        AssertMessage(ChatGptOAuthStage.TokenRefresh, new HttpRequestException(Secret), "HTTPS request failed");

        Console.WriteLine("PASS token refresh HTTPS diagnostic");

        using var stderr = new StringWriter();
        var original = Console.Error;
        try
        {
            Console.SetError(stderr);
            if (await ChatGptCredentialStore.Run("provider-login", Secret, "synthetic", "fixture-model") != 1 ||
                stderr.ToString().Trim() != "Subscription credential operation stopped at CredentialStore: operation rejected.")
                throw new Exception("The Worker command did not report credential custody failure safely.");
        }
        finally { Console.SetError(original); }
        Console.WriteLine("PASS Worker custody rejection diagnostic");
        await CheckRecovery();
        DirectEngineeringBoundary();
        await CallbackAdmission();
        Console.WriteLine("PASS ChatGPT OAuth stage, redaction and recovery checks (19 checks)");
    }

    private static void DirectEngineeringBoundary()
    {
        var context = new DefaultHttpContext();
        context.Connection.LocalIpAddress = IPAddress.Loopback;
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        if (!EngineeringWorkflowApi.AllowsDirectLocalEngineering(context, true) ||
            EngineeringWorkflowApi.AllowsDirectLocalEngineering(context, false))
            throw new InvalidOperationException("Direct-local policy did not distinguish approved local and proxied loopback requests.");
        context.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");
        if (EngineeringWorkflowApi.AllowsDirectLocalEngineering(context, true))
            throw new InvalidOperationException("An ordinary remote request was considered directly local.");
        Console.WriteLine("PASS direct-local engineering policy distinguishes private ingress and native loopback");
    }

    private static async Task CallbackAdmission()
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var directory = Directory.CreateTempSubdirectory("confluxor-oauth-callback-");
        try
        {
            string path = directory.FullName;
            if (OperatingSystem.IsMacOS() && path.StartsWith("/var/", StringComparison.Ordinal)) path = "/private" + path;
            int exchanges = 0;
            var result = await ChatGptCredentialStore.Run("provider-login", path, "synthetic", "fixture-model",
                _ => new Handler(request =>
                {
                    if (request.Method != HttpMethod.Post) throw new InvalidOperationException("Unexpected provider request.");
                    exchanges++;
                    return Response(HttpStatusCode.BadRequest, "synthetic exchange stop");
                }),
                async (authorize, token) =>
                {
                    using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
                    var query = QueryHelpers.ParseQuery(authorize.Query);
                    string redirect = query["redirect_uri"].ToString();
                    string nonce = query["state"].ToString();
                    await Require(new Dictionary<string, string?> { ["state"] = "unrelated", ["error"] = "access_denied" }, HttpStatusCode.BadRequest);
                    await Require(new Dictionary<string, string?> { ["state"] = nonce }, HttpStatusCode.BadRequest);
                    var valid = new Dictionary<string, string?> { ["state"] = nonce, ["code"] = "fixture-code",
                        ["client_id"] = "fixture-issued-client" };
                    await Require(valid, HttpStatusCode.BadRequest, redirect + "/");
                    await Require(valid, HttpStatusCode.OK);

                    async Task Require(Dictionary<string, string?> response, HttpStatusCode expected, string? location = null)
                    {
                        using var receipt = await client.GetAsync(QueryHelpers.AddQueryString(location ?? redirect, response), token);
                        if (receipt.StatusCode != expected) throw new InvalidOperationException("Unexpected loopback callback admission.");
                    }
                });
            if (result != 1 || exchanges != 1)
                throw new InvalidOperationException("Only the legitimate callback should reach the synthetic token endpoint once.");
            Console.WriteLine("PASS unrelated and malformed callbacks leave the legitimate enrollment callback available");
        }
        finally { directory.Delete(true); }
    }

    private static async Task CheckRecovery()
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var directory = Directory.CreateTempSubdirectory("confluxor-oauth-recovery-");
        try
        {
            var route = new NativeInferenceRoute("synthetic", NativeInferenceRoute.ChatGpt, "fixture-model", "registered-oauth", 4096, 100, 5);
            string path = directory.FullName;
            if (OperatingSystem.IsMacOS() && path.StartsWith("/var/", StringComparison.Ordinal)) path = "/private" + path;
            var store = new ChatGptCredentialStore(path, route);
            var host = "urn:uuid:" + Guid.NewGuid().ToString("D");
            const string issued = "fixture-issued-client";
            var requests = 0;
            HttpMessageHandler Fixture(Uri _) => new Handler(_ =>
            {
                if (new ChatGptCredentialStore(path, route).ReadPendingIssuedClient(host) != issued)
                    throw new Exception("Issued client was not retained before the HTTP request.");
                requests++;
                throw new HttpRequestException(Secret, null, null);
            });

            var initial = new ChatGptRegistration(route, Callback, host, null, Fixture);
            await Refused(() => initial.CompleteAsync(Returned(initial, issued), default,
                retainIssuedClient: client => store.RetainIssuedClient(host, client)));
            if (requests != 1 || store.ReadSession() != null) throw new Exception("Failed exchange stored a usable grant.");
            Console.WriteLine("PASS retain issued client before a failed exchange without activating a grant");

            string pendingPath = Directory.GetFiles(path).Single();
            if (File.GetUnixFileMode(pendingPath) != (UnixFileMode.UserRead | UnixFileMode.UserWrite) ||
                File.ReadAllText(pendingPath).Contains(Secret, StringComparison.Ordinal))
                throw new Exception("Pending client custody or redaction failed.");
            Console.WriteLine("PASS pending client is private and excludes the authorization code");

            var recovered = new ChatGptCredentialStore(path, route).ReadPendingIssuedClient(host);
            var returning = new ChatGptRegistration(route, Callback, host, null, Fixture, pendingClient: recovered);
            var auth = QueryHelpers.ParseQuery(returning.Authorization.Query);
            if (auth["client_id"] != issued || auth.ContainsKey("agent_name_hint"))
                throw new Exception("The returning flow tried to register a new client.");
            await Refused(() => returning.CompleteAsync(Returned(returning, null), default));
            if (requests != 2) throw new Exception("A valid returning callback did not make exactly one exchange.");
            Console.WriteLine("PASS returning flow reuses issued client when the callback omits it");

            var foreign = new ChatGptRegistration(route, Callback, host, null, Fixture, pendingClient: recovered);
            await Refused(() => foreign.CompleteAsync(Returned(foreign, "foreign-client"), default));
            if (requests != 2) throw new Exception("The returning flow exchanged a foreign client.");
            Console.WriteLine("PASS foreign returning client is denied before HTTP");

            try
            {
                _ = store.ReadPendingIssuedClient("urn:uuid:" + Guid.NewGuid().ToString("D"));
                throw new Exception("The pending client crossed host custody.");
            }
            catch (InvalidDataException) { }
            Console.WriteLine("PASS pending client bound to the original host");

            var failedWrite = new ChatGptRegistration(route, Callback, host, null, Fixture);
            await Refused(() => failedWrite.CompleteAsync(Returned(failedWrite, issued), default,
                retainIssuedClient: _ => throw new IOException(Secret)));
            if (requests != 2) throw new Exception("The Worker exchanged a code after custody failed.");
            Console.WriteLine("PASS failed checkpoint write fences the token exchange");
        }
        finally { directory.Delete(true); }
    }

    private static Uri Returned(ChatGptRegistration registration, string? client)
    {
        var state = QueryHelpers.ParseQuery(registration.Authorization.Query)["state"].ToString();
        var query = new Dictionary<string, string?> { ["state"] = state, ["code"] = Secret };
        if (client != null) query["client_id"] = client;
        return new Uri(QueryHelpers.AddQueryString(Callback.AbsoluteUri, query));
    }

    private static async Task Refused(Func<Task<ChatGptRegistration.Session>> action)
    {
        try { await action(); }
        catch (Exception error) when (error is IOException or InvalidDataException or HttpRequestException) { return; }
        throw new Exception("The recovery denial was accepted.");
    }

    private static async Task Check(string scenario, ChatGptOAuthStage expectedStage, string expectedReason, int expectedRequests)
    {
        int requests = 0;
        var route = new NativeInferenceRoute("synthetic", NativeInferenceRoute.ChatGpt, "fixture-model", "registered-oauth", 4096, 100, 5);
        var registration = new ChatGptRegistration(route, Callback, "urn:uuid:" + Guid.NewGuid().ToString("D"), null,
            _ => new Handler(request =>
            {
                requests++;
                if (request.Method == HttpMethod.Get)
                    return scenario == "keys-http" ? Response(HttpStatusCode.ServiceUnavailable, Secret) : Response(HttpStatusCode.OK, "{\"keys\":[]}");
                return scenario switch
                {
                    "token-http" => Response(HttpStatusCode.BadRequest, Secret),
                    "token-timeout" => throw new TaskCanceledException(Secret),
                    "missing-identity" => Response(HttpStatusCode.OK, "{}"),
                    _ => Response(HttpStatusCode.OK, "{\"id_token\":\"invalid-compact-token\"}")
                };
            }));
        var state = QueryHelpers.ParseQuery(registration.Authorization.Query)["state"].ToString();
        var query = new Dictionary<string, string?> { ["state"] = scenario == "foreign-state" ? Secret : state };
        if (scenario is "foreign-state" or "provider-denial")
        {
            query["error"] = "access_denied";
            query["error_description"] = Secret;
        }
        else
        {
            query["code"] = Secret;
            query["client_id"] = "fixture-issued-client";
        }

        var stage = ChatGptOAuthStage.CallbackWait;
        try { await registration.CompleteAsync(new Uri(QueryHelpers.AddQueryString(Callback.AbsoluteUri, query)), default, s => stage = s); }
        catch (Exception error) when (error is InvalidDataException or KeyNotFoundException or HttpRequestException or OperationCanceledException)
        {
            if (stage != expectedStage || requests != expectedRequests)
                throw new Exception($"Unexpected registration stage or request count for {scenario}.");
            AssertMessage(stage, error, expectedReason);
            Console.WriteLine($"PASS OAuth {scenario} diagnostic");
            return;
        }
        throw new Exception($"The OAuth failure fixture {scenario} succeeded unexpectedly.");
    }

    private static void AssertMessage(ChatGptOAuthStage stage, Exception exception, string reason)
    {
        if (ChatGptCredentialStore.FormatFailure(stage, exception) != $"Subscription credential operation stopped at {stage}: {reason}.")
            throw new Exception($"Unexpected or unsafe diagnostic at {stage}.");
    }

    private static HttpResponseMessage Response(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
