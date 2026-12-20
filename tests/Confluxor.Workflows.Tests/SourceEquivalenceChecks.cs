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
                await capture.SameContentAsync(oldSource, newSource, default),
                "Distinct immutable artifacts with identical source content must match");
            await File.WriteAllTextAsync(Path.Combine(source.FullName, "file.txt"), "changed fixture\n");
            var changed = await capture.CaptureAsync(secondIntent with { Run = Guid.NewGuid() }, Authorized, default)
                ?? throw new Exception("Changed source capture failed");
            Require(!await capture.SameContentAsync(oldSource, changed, default),
                "Changed file bytes must not match");
            Require(!await capture.SameContentAsync(oldSource, oldSource, default),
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
