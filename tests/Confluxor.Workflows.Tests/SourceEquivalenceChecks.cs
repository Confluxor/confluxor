using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

internal static class SourceEquivalenceChecks
{
    internal static async Task RunAsync()
    {
        var privateRoot = Environment.GetEnvironmentVariable("CONFLUXOR_SOURCE_TEST_ROOT")
            ?? throw new InvalidOperationException("A private source-test root is required.");
        var root = Directory.CreateDirectory(Path.Combine(privateRoot,
            "confluxor-source-equivalence-" + Guid.NewGuid().ToString("N")),
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var source = root.CreateSubdirectory("source");
            var policies = root.CreateSubdirectory("policies");
            var artifacts = root.CreateSubdirectory("artifacts");
            foreach (var directory in new[] { root, source, policies, artifacts })
                File.SetUnixFileMode(directory.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            await File.WriteAllTextAsync(Path.Combine(source.FullName, "file.txt"), "sealed fixture\n");
            var repository = Guid.NewGuid();
            var policyBytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = 1, repository, directory = source.FullName, files = new[] { "file.txt" }
            });
            var pin = Convert.ToHexStringLower(SHA256.HashData(policyBytes));
            var policyPath = Path.Combine(policies.FullName, pin + ".json");
            await File.WriteAllBytesAsync(policyPath, policyBytes);
            File.SetUnixFileMode(policyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var capture = new LocalDirectorySourceCapture(policies.FullName, artifacts.FullName);
            var policy = new EngineeringProfilePolicy(new(Guid.NewGuid(), "fixture"), repository,
                "local-directory", pin, pin, null);
            var firstIntent = new EngineeringRunIntent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                Guid.NewGuid(), Guid.NewGuid(), 1, Guid.NewGuid(), "fixture", false, Guid.NewGuid(),
                WorkflowMode.Build, policy, pin);
            var secondIntent = firstIntent with { Run = Guid.NewGuid() };
            Task<bool> Authorized(CancellationToken _) => Task.FromResult(true);
            var oldSource = await capture.CaptureAsync(firstIntent, Authorized, default)
                ?? throw new Exception("Original source capture failed");
            var newSource = await capture.CaptureAsync(secondIntent, Authorized, default)
                ?? throw new Exception("Successor source capture failed");
            Require(oldSource.Digest != newSource.Digest &&
                await capture.SameContentAsync(oldSource, newSource, null, default),
                "Distinct immutable artifacts with identical source content must match");
            var originalSnapshot = await capture.ReadAsync(oldSource, default)
                ?? throw new Exception("Original snapshot unavailable");
            var successorSnapshot = await capture.ReadAsync(newSource, default)
                ?? throw new Exception("Successor snapshot unavailable");
            var contentRevision = new string('a', 64);
            var pinned = successorSnapshot with { Instruction = new(contentRevision, "Pinned issue directive") };
            Require(LocalDirectorySourceCapture.SameExecutionContent(originalSnapshot, pinned, contentRevision),
                "A typed successor may add an instruction for its exact accepted issue revision");
            Require(!LocalDirectorySourceCapture.SameExecutionContent(originalSnapshot, pinned, new string('b', 64)) &&
                !LocalDirectorySourceCapture.SameExecutionContent(originalSnapshot, pinned, null),
                "A mismatched or unpinned instruction must not be adopted");
            Require(!LocalDirectorySourceCapture.SameExecutionContent(
                originalSnapshot with { Instruction = new(contentRevision, "Original directive") }, pinned,
                contentRevision), "An existing instruction cannot be changed");
            await File.WriteAllTextAsync(Path.Combine(source.FullName, "file.txt"), "changed fixture\n");
            var changed = await capture.CaptureAsync(secondIntent with { Run = Guid.NewGuid() }, Authorized, default)
                ?? throw new Exception("Changed source capture failed");
            Require(!await capture.SameContentAsync(oldSource, changed, null, default),
                "Changed file bytes must not match");
            Require(!await capture.SameContentAsync(oldSource, oldSource, null, default),
                "One run cannot adopt itself");
            Console.WriteLine("PASS distinct-run sealed source equivalence and changed-content refusal");
        }
        finally { root.Delete(recursive: true); }
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
