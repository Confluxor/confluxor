using System.Net;
using System.Net.Sockets;
using Orchestrix.Worker.Management;

var path = Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_CREDENTIAL_EPOCH_FILE")!;
var pin = Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_CREDENTIAL_EPOCH_SHA256")!;
var port = int.Parse(Environment.GetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_PORT")!);
var epoch = new CredentialEpochFence(path, pin);
using var lease = epoch.HoldManagementListener(port, "1.2", directEnabled: true, ingressPort: 0)
    ?? throw new InvalidOperationException("Missing managed listener lease.");
using var listener = new TcpListener(IPAddress.Loopback, port);
listener.Start();
using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
while (epoch.Current() && await poll.WaitForNextTickAsync()) { }
