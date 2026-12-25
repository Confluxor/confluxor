using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

internal static class DockerEvidence
{
    private const string Engine = "fixture-engine";
    private static readonly string Id = new('a', 64);
    private static readonly string Image = "fixture/candidate@sha256:" + new string('b', 64);

    internal static async Task RunAsync()
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Run custody checks on POSIX.");
        await RunPosixAsync();
    }

    [UnsupportedOSPlatform("windows")]
    private static async Task RunPosixAsync()
    {
        var directory = Directory.CreateTempSubdirectory("confluxor-docker-review-");
        var root = directory.FullName;
        if (OperatingSystem.IsMacOS() && root.StartsWith("/var/", StringComparison.Ordinal)) root = "/private" + root;
        try
        {
            var baseFiles = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add("file", [1]);
            var job = new EngineeringBuildJob(Guid.NewGuid(), "task-v1",
                ImmutableDictionary<string, string>.Empty.Add("repository", new string('c', 40)),
                baseFiles, baseFiles, ["check", "other"], TimeSpan.FromSeconds(10))
            { Workspace = Guid.NewGuid(), VerificationPolicyDigest = new string('e', 64) };
            var backend = Backend(Image);
            var operation = backend.Operation(Engine, job, "check", ["/bin/true"], false);
            Check(operation == backend.Operation(Engine, job, "check", ["/bin/true"], false),
                "identical Docker operation replays");
            var distinct = new[]
            {
                backend.Operation(Engine, job with { Run = Guid.NewGuid() }, "check", ["/bin/true"], false),
                backend.Operation(Engine, job with { Workspace = Guid.NewGuid() }, "check", ["/bin/true"], false),
                backend.Operation(Engine, job with { CandidateFiles = baseFiles.SetItem("file", [2]) }, "check", ["/bin/true"], false),
                backend.Operation(Engine, job with { VerificationPolicyDigest = new string('f', 64) }, "check", ["/bin/true"], false),
                backend.Operation("different-engine", job, "check", ["/bin/true"], false),
                backend.Operation(Engine, job, "other", ["/bin/true"], false),
                backend.Operation(Engine, job, "check", ["/bin/false"], false),
                Backend("fixture/candidate@sha256:" + new string('d', 64)).Operation(Engine, job, "check", ["/bin/true"], false)
            };
            var attempts = Enumerable.Range(0, 2).Select(_ => backend.Operation(Engine,
                job with { VerificationAttempt = Guid.NewGuid() }, "check", ["/bin/true"], false)).ToArray();
            Check(attempts[0] != attempts[1] && !attempts.Contains(operation) &&
                attempts[0] != backend.Operation(Engine, job with { VerificationLeaseEpoch = 1 }, "check", ["/bin/true"], false),
                "a named attempt never replays an earlier outcome");
            Check(!distinct.Contains(operation) && distinct.Distinct().Count() == distinct.Length,
                "different run, workspace, candidate, policy, engine, check, command and image");

            var nonce = Guid.NewGuid().ToString("N");
            var run = job.Run.ToString("N");
            var attempt = Path.Combine(root, "orchestrix-build-" + nonce);
            var label = nonce + "-" + run + "-" + operation;
            var original = label;
            var result = Path.Combine(root, "docker-result-" + operation);
            Directory.CreateDirectory(attempt, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var intent = Path.Combine(attempt, "intent");
            var actual = Path.Combine(root, "unrelated");
            var removed = 0;
            var exists = true;
            PrivateWrite(actual, $"{Engine}\n{run}\n{operation}");
            Check(Link(actual, intent) == 0 && !await Recover() && removed == 0, "hard-linked receipt is refused");
            File.Delete(intent);
            File.CreateSymbolicLink(intent, actual);
            Check(!await Recover() && removed == 0, "symbolic receipt is refused");
            File.Delete(intent);
            PrivateWrite(intent, "wrong engine");
            Check(!await Recover() && removed == 0, "malformed receipt is refused");
            File.Delete(intent);
            PrivateWrite(intent, $"{Engine}\n{run}\n{operation}");
            PrivateWrite(Path.Combine(attempt, "start"), Id);
            PrivateWrite(Path.Combine(attempt, "container.id"), Id);
            label = "conflicting-ownership";
            Check(!await Recover() && removed == 0, "conflicting exact daemon ownership is refused");
            label = original;
            Check(await Recover() && removed == 1 && File.ReadAllText(result) == "unknown" && File.Exists(actual),
                "zero engine exit without bounded attachment evidence cannot pass after restart");
            var redirect = Path.Combine(root, "redirect");
            Directory.CreateSymbolicLink(redirect, root);
            try
            {
                using var invalid = new DockerBuildOwnership(redirect, Engine, Daemon);
                throw new InvalidOperationException("Redirected directory was accepted.");
            }
            catch (IOException) { Console.WriteLine("PASS redirected ownership directory is refused"); }
            Console.WriteLine("8 passed, 0 failed, 0 skipped.");

            DockerBuildBackend Backend(string image) => new("/usr/bin/true", Path.Combine(root, "absent.socket"),
                root, image, ImmutableDictionary<string, ImmutableArray<string>>.Empty.Add("check", ["/bin/true"]), true);

            Task<string?> Daemon(ImmutableArray<string> args, CancellationToken token)
            {
                if (args[0] == "info") return Task.FromResult<string?>(Engine + " linux");
                if (args[1] == "ls") return Task.FromResult<string?>(exists && (args[5] == "label=" + DockerBuildBackend.OwnershipLabel ||
                    args[5] == "label=" + DockerBuildBackend.OwnershipLabel + "=" + original || args[5] == "id=" + Id) ? Id : "");
                if (args[1] == "inspect") return Task.FromResult<string?>($"{Id} {label} exited 0 false \"\"");
                if (args[1] != "rm" || args[^1] != Id) throw new InvalidOperationException("Unexpected synthetic daemon call.");
                removed++;
                exists = false;
                return Task.FromResult<string?>("");
            }
            async Task<bool> Recover()
            {
                using var adapter = new DockerBuildOwnership(root, Engine, Daemon);
                return await adapter.ReconcileAsync(default);
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [UnsupportedOSPlatform("windows")]
    private static void PrivateWrite(string path, string text)
    {
        using var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        });
        using var writer = new StreamWriter(stream);
        writer.Write(text);
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        Console.WriteLine("PASS " + label);
    }

    [DllImport("libc", EntryPoint = "link")]
    private static extern int Link(string oldPath, string newPath);
}
