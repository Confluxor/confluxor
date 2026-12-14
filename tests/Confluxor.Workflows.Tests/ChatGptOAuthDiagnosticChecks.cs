using System.Net;
using System.Text;
using Confluxor.Worker.Inference;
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
        Console.WriteLine("PASS ChatGPT OAuth stage and credential-redaction checks (11 checks)");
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
