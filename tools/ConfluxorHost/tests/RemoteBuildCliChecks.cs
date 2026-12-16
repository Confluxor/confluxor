#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../../ConfluxorCli/ConfluxorCli.csproj

using System.Net;
using System.Text;
using Confluxor.Cli;

var workspace = Guid.NewGuid();
var connection = Guid.NewGuid();
var operation = Guid.NewGuid();
var root = $"/api/v1/workspaces/{workspace:D}";
var transport = new RecordingTransport();
using var http = new HttpClient(transport);
using var output = new StringWriter();
var client = new EngineerClient(http, new Uri("https://127.0.0.1:60013/"), output, privateLoopback: true);
client.SignIn("synthetic-credential");

int passed = 0;
Check(await client.ExecuteAsync(["source", "status", connection.ToString("D"), "1"], true, true) != 0 &&
    transport.Requests.Count == 0, "source access needs a selected workspace");
Check(await client.SelectWorkspaceAsync(workspace), "authenticated workspace selection");

var source = root + $"/work-sources/{connection:D}";
string[] command = ["source", "status", connection.ToString("D"), "team/source&reconcile=true"];
Check(await client.ExecuteAsync(command, true, true) == 0 &&
    transport.Requests[^1] == ("GET", source + "?container=team%2Fsource%26reconcile%3Dtrue", false),
    "source checkpoint escapes the container without creating another query field");
command[1] = "sync";
Check(await client.ExecuteAsync(command, true, true) == 0 &&
    transport.Requests[^1] == ("POST", source + "/sync?container=team%2Fsource%26reconcile%3Dtrue", false),
    "sync sends one bodyless request to the enrolled Worker endpoint");
command[1] = "reconcile";
Check(await client.ExecuteAsync(command, true, true) == 0 &&
    transport.Requests[^1] == ("POST", source + "/sync?container=team%2Fsource%26reconcile%3Dtrue&reconcile=true", false),
    "only explicit reconciliation requests a full scan");
int before = transport.Requests.Count;
Check(await client.ExecuteAsync([.. command, "--poll", "2"], true, true) != 0 &&
    transport.Requests.Count == before, "mutating source commands cannot poll");

Check(await client.ExecuteAsync(["run", "export-intent", operation.ToString("D")], true, true) == 0 &&
    transport.Requests[^1] == ("GET", root + $"/engineering/intents/{operation:D}/candidate/export", false) &&
    output.ToString().Contains("AAECAw==", StringComparison.Ordinal),
    "private candidate export preserves the encoded bytes through the machine client");

Console.WriteLine($"PASS Remote Build CLI ({passed} checks)");
return 0;

void Check(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
    Console.WriteLine("PASS " + description);
    passed++;
}

sealed class RecordingTransport : HttpMessageHandler
{
    public List<(string Method, string Path, bool HasBody)> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.PathAndQuery;
        Requests.Add((request.Method.Method, path, request.Content is not null));
        var json = path.EndsWith("/export", StringComparison.Ordinal) ? """{"diff":"AAECAw=="}""" : "{}";
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }
}
