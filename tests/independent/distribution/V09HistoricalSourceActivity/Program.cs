using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux()) return 77;
var root = Directory.CreateTempSubdirectory("confluxor-history-grant-");
try
{
    var policies = root.CreateSubdirectory("policies");
    var artifacts = root.CreateSubdirectory("artifacts");
    var repo = Guid.NewGuid();
    var principal = Guid.NewGuid();
    var body = JsonSerializer.SerializeToUtf8Bytes(new
    {
        version = 1, repository = repo, repositoryId = 731, repositoryName = "example/fixture",
        principal, scmActorId = 19, branch = "main", commit = new string('a', 40),
        files = new[] { "src/ranges.py" }, gitExecutable = "/usr/bin/git",
        apiCredential = Path.Combine(root.FullName, "expired-api"),
        gitCredential = Path.Combine(root.FullName, "expired-git"),
        credentialExpiresAt = DateTimeOffset.UnixEpoch, gitPublicKeyPin = new string('0', 52)
    });
    var pin = Convert.ToHexStringLower(SHA256.HashData(body));
    var path = Path.Combine(policies.FullName, pin + ".json");
    File.WriteAllBytes(path, body);
    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    var capture = new LocalDirectorySourceCapture(policies.FullName, artifacts.FullName);
    var policy = new EngineeringProfilePolicy(new(Guid.NewGuid(), "revision"), repo, "remote-git", pin, pin, null);
    var intent = new EngineeringRunIntent(Guid.NewGuid(), principal, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        1, Guid.NewGuid(), "task-revision", false, Guid.NewGuid(), WorkflowMode.Build, policy, pin);

    Require(capture.MatchesRecordedRemotePolicy(intent, false) && !capture.RemotePolicyCurrent(intent, false),
        "An expired source grant must prove historical binding without granting current source authority.");
    Console.WriteLine("PASS expired grant proves historical binding and refuses current source authority");
    var captureAuthorityRequested = false;
    Require(await capture.CaptureRemoteAsync(intent, false, _ =>
    {
        captureAuthorityRequested = true;
        return Task.FromResult(false);
    }, CancellationToken.None) is null && !captureAuthorityRequested &&
        !Directory.EnumerateFileSystemEntries(artifacts.FullName).Any(),
        "The expired credential must refuse capture before effect authorization or artifact creation.");
    Console.WriteLine("PASS expired source credential refuses capture before effect authorization and artifact staging");
    Require(!capture.MatchesRecordedRemotePolicy(intent with { Principal = Guid.NewGuid() }, false) &&
            !capture.MatchesRecordedRemotePolicy(intent with { Policy = policy with { Repository = Guid.NewGuid() } }, false),
        "Historical binding accepted a different requester or repository.");
    Console.WriteLine("PASS recorded requester and repository are still required");
    File.AppendAllText(path, "\n");
    Require(!capture.MatchesRecordedRemotePolicy(intent, false), "Historical binding accepted a modified pinned policy.");
    Console.WriteLine("PASS modified pinned policy is rejected for historical reporting");
    return 0;
}
finally
{
    root.Delete(recursive: true);
}

static void Require(bool value, string message)
{
    if (!value) throw new InvalidOperationException(message);
}
