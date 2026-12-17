#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../../ConfluxorCli/ConfluxorCli.csproj

using System.Net;
using System.Text.Json;
using Confluxor.Cli;

var workspace = Guid.NewGuid();
var operation = Guid.NewGuid();
await Check("https://engineering.example.invalid/", false, false);
await Check("https://engineering.example.invalid/", true, false);
await Check("https://127.0.0.1:60443/", false, false);
await Check("https://127.0.0.1:60443/", true, true);
Console.WriteLine("Candidate export origin: 4 passed, 0 failed, 0 skipped.");

async Task Check(string origin, bool privateLoopback, bool allowed)
{
    var transport = new ExportOriginTransport();
    using var http = new HttpClient(transport);
    using var output = new StringWriter();
    var client = new EngineerClient(http, new Uri(origin), output, privateLoopback);
    client.SignIn("synthetic-cli-token");
    if (!await client.SelectWorkspaceAsync(workspace))
        throw new InvalidOperationException("Fixture workspace selection rejected.");
    var result = await client.ExecuteAsync(["run", "export-intent", operation.ToString("D")], true, true);
    using var response = JsonDocument.Parse(output.ToString());
    var body = response.RootElement;
    if (allowed)
    {
        if (result != 0 || transport.Exports != 1 ||
            !body.GetProperty("data").GetProperty("diff").ValueEquals("AAECAw=="))
            throw new InvalidOperationException("Trusted local export did not preserve the response bytes.");
    }
    else if (result == 0 || transport.Exports != 0 || body.GetProperty("data").ValueKind != JsonValueKind.Null)
        throw new InvalidOperationException("Untrusted export origin reached the HTTP transport.");
    Console.WriteLine(allowed ? "PASS trusted loopback export reaches the local route" :
        "PASS unsupported export origin sends no candidate request");
}

sealed class ExportOriginTransport : HttpMessageHandler
{
    public int Exports { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var export = request.RequestUri!.AbsolutePath.EndsWith("/candidate/export", StringComparison.Ordinal);
        if (export) Exports++;
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(export ? """{"diff":"AAECAw=="}""" : "{}")
        });
    }
}
