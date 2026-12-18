using System.Net;
using System.Text;
using System.Text.Json;
using Confluxor.Cli;

var origin = new Uri("https://127.0.0.1/");
var workspace = Guid.NewGuid();
var operation = Guid.NewGuid();
var run = Guid.NewGuid();
var repository = Guid.NewGuid();
using var server = new SlowSourceServer(workspace, operation, run, repository);
using var http = new HttpClient(server) { Timeout = TimeSpan.FromSeconds(150) };
using var output = new StringWriter();
var client = new EngineerClient(http, origin, output, privateLoopback: true);
client.SignIn("synthetic-session");
if (!await client.SelectWorkspaceAsync(workspace))
    throw new InvalidOperationException("The synthetic workspace could not be selected.");

var capture = new[] { "run", "capture-source", operation.ToString(), run.ToString() };
using var captureDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
if (await client.ExecuteAsync(capture, machine: true, json: true, cancellationToken: captureDeadline.Token) != 0)
    throw new InvalidOperationException("The capture response arrived within the server window but the CLI rejected it.");
using (var receipt = JsonDocument.Parse(output.ToString()))
{
    if (receipt.RootElement.GetProperty("data").GetProperty("run").GetGuid() != run || server.CaptureCalls != 1)
        throw new InvalidOperationException("The CLI did not return the original capture receipt exactly once.");
}

output.GetStringBuilder().Clear();
using var cancellation = new CancellationTokenSource();
var cancelledCapture = client.ExecuteAsync(capture, machine: true, json: true, cancellationToken: cancellation.Token);
await server.SecondCaptureStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
await cancellation.CancelAsync();
if (await cancelledCapture.WaitAsync(TimeSpan.FromSeconds(5)) == 0 || server.CaptureCalls != 2)
    throw new InvalidOperationException("Cancellation must stop the request without an automatic replay.");
Console.WriteLine("2 passed, 0 failed, 0 skipped.");

sealed class SlowSourceServer(Guid workspace, Guid operation, Guid run, Guid repository) : HttpMessageHandler
{
    public TaskCompletionSource SecondCaptureStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int CaptureCalls { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var prefix = $"/api/v1/workspaces/{workspace:D}";
        if (request.Headers.Authorization?.Parameter != "synthetic-session")
            throw new InvalidOperationException("The selected client session was not forwarded.");
        if (request.Method == HttpMethod.Get && request.RequestUri?.AbsolutePath == prefix + "/membership")
            return Reply("{}");
        if (request.Method != HttpMethod.Post || request.RequestUri?.PathAndQuery !=
            prefix + $"/engineering/intents/{operation:D}/source" || request.Content is not null)
            throw new InvalidOperationException("Unexpected synthetic server request.");

        CaptureCalls++;
        if (CaptureCalls == 2)
            SecondCaptureStarted.SetResult();
        await Task.Delay(TimeSpan.FromSeconds(11), cancellationToken);
        return Reply(JsonSerializer.Serialize(new
        {
            run,
            repository,
            digest = new string('A', 64),
            state = "AwaitingExecutionAuthority"
        }));
    }

    private static HttpResponseMessage Reply(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };
}
