using System.Net;
using System.Text;
using Confluxor.Cli;

/// <summary>Checks the CLI command's exact request and how it reports each refusal. No request leaves the process.</summary>
internal static class CliChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var workspace = Guid.NewGuid();
        using var handler = new Handler();
        using var http = new HttpClient(handler);
        using var output = new StringWriter();
        var client = new EngineerClient(http, new("https://management.example/"), output);
        client.SignIn("synthetic");
        if (!await client.SelectWorkspaceAsync(workspace)) throw new InvalidOperationException("The fixture workspace was refused.");
        async Task<(int Exit, string Text)> Run(int status)
        {
            handler.Status = status;
            output.GetStringBuilder().Clear();
            return (await client.ExecuteAsync(["workspace", "provider-readiness"], true, true), output.ToString());
        }

        var route = $"GET /api/v1/configuration/workspaces/{workspace:D}/providers/readiness";
        check((await Run(200)).Exit == 0 && handler.Last == route && !handler.HadBody, "CLI reads readiness from the exact workspace route");
        check(await Run(403) is { Exit: not 0 } denied && denied.Text.Contains("denied") && (await Run(200)).Exit == 0,
            "CLI reports a missing permission as denied and keeps the session");
        check(await Run(404) is { Exit: not 0 } hidden && hidden.Text.Contains("not-found-or-denied") && (await Run(200)).Exit == 0,
            "CLI does not distinguish a foreign workspace from a missing grant");
        check(await Run(401) is { Exit: not 0 } expired && expired.Text.Contains("sign-in-required") && (await Run(200)).Exit != 0,
            "CLI ends the session only when the server rejects it");
    }

    private sealed class Handler : HttpMessageHandler
    {
        internal int Status { get; set; } = 200;
        internal string? Last { get; private set; }
        internal bool HadBody { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            (Last, HadBody) = (request.Method + " " + request.RequestUri!.PathAndQuery, request.Content is not null);
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)Status) { Content = new StringContent("{}", Encoding.UTF8, "application/json") });
        }
    }
}
