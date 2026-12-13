using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

if (!(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) ||
    RuntimeInformation.ProcessArchitecture is not (Architecture.Arm64 or Architecture.X64) || !File.Exists("/usr/bin/git"))
{
    Console.Error.WriteLine("Required prerequisite: macOS or Linux ARM64/x64 with descriptor-checked storage and /usr/bin/git.");
    return 2;
}
await Checks.RunAsync();
return 0;

[UnsupportedOSPlatform("windows")]
static class Checks
{
    private const string Tracked = "src/main.py";
    private const string Selected = "src/selected.py";
    private const string Absent = "src/new.py";
    private const string Git = "/usr/bin/git";
    private const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    internal static async Task RunAsync()
    {
        var cases = new (string Name, Func<Fixture, Task> Verify)[]
        {
            ("explicit untracked selection and approved absent path preserve exact index", OrdinaryAsync),
            ("nested ignore and repository-local excludes deny explicitly selected paths", IgnoredAsync),
            ("unmerged index refuses capture without altering index or worktree", UnmergedAsync),
            ("owner metadata or absent-path changes after first Git checkpoint refuse capture", MovingAsync),
        };
        foreach (var (name, verify) in cases)
        {
            using var fixture = new Fixture();
            await verify(fixture);
            Console.WriteLine("PASS " + name);
        }
        Console.WriteLine($"PASS V08 local Git selection ({cases.Length} checks)");
    }

    private static async Task OrdinaryAsync(Fixture fixture)
    {
        var index = fixture.Index;
        var (baseline, capture) = await fixture.CaptureAsync(untracked: [Selected], absent: [Absent]);
        Need(baseline is not null, "supported selection must capture a baseline");
        var snapshot = await capture.ReadAsync(baseline!, default);
        Need(snapshot is { Git: not null, AbsentPaths: [Absent] } &&
            snapshot.Git.IndexDigest == Hash(index) && snapshot.Git.Head == fixture.GitCommand("rev-parse", "HEAD") &&
            snapshot.Files.Select(file => file.Path).SequenceEqual([Tracked, Selected]) &&
            snapshot.Files.All(file => File.ReadAllBytes(fixture.PathInSource(file.Path)).SequenceEqual(file.Content)) &&
            snapshot.Git.Paths.Single(path => path.Path == Selected) is { Untracked: true, HeadObject: null, IndexObject: null },
            "exact authorized files, Git provenance and absent-path evidence");
        Need(fixture.Index.SequenceEqual(index) && !File.Exists(fixture.PathInSource(Absent)), "successful capture changed the source");
        Need(fixture.ScratchClosed, "successful capture left an active Git scratch directory");
    }

    private static async Task IgnoredAsync(Fixture fixture)
    {
        const string nestedIgnored = "src/first.secret", repositoryIgnored = "src/second.secret";
        fixture.Write("src/.gitignore", "first.secret\n");
        fixture.Write(".git/info/exclude", "src/second.secret\n");
        fixture.Write(nestedIgnored, "synthetic excluded marker\n");
        fixture.Write(repositoryIgnored, "another synthetic excluded marker\n");
        Need(fixture.GitCommand("check-ignore", nestedIgnored, repositoryIgnored).Split('\n')
            .SequenceEqual([nestedIgnored, repositoryIgnored]), "ordinary Git independently identifies both excluded paths");
        var index = fixture.Index;
        foreach (var path in new[] { nestedIgnored, repositoryIgnored })
        {
            var (denied, _) = await fixture.CaptureAsync(untracked: [Selected, path]);
            Need(denied is null && fixture.NoSnapshot && fixture.ScratchClosed,
                "mixed allowed and ignored selection did not refuse the entire snapshot");
        }
        Need(fixture.Index.SequenceEqual(index) && File.Exists(fixture.PathInSource(nestedIgnored)) &&
            File.Exists(fixture.PathInSource(repositoryIgnored)), "capture mutated the excluded fixture");
        Need((await fixture.CaptureAsync(untracked: [Selected])).Baseline is not null, "allowed sibling was incorrectly excluded");
    }

    private static async Task UnmergedAsync(Fixture fixture)
    {
        fixture.GitCommand("switch", "-c", "other");
        fixture.Write(Tracked, "state = 'other'\n");
        fixture.Commit("other");
        fixture.GitCommand("switch", "main");
        fixture.Write(Tracked, "state = 'main'\n");
        fixture.Commit("main");
        fixture.GitCommand(1, "merge", "other");
        Need(fixture.GitCommand("ls-files", "--unmerged", "--", Tracked).Split('\n').Length == 3, "actual conflicted index has three stages");
        // Keep only the unresolved index in this fixture. A MERGE_HEAD marker
        // would cause an earlier independent denial, masking index validation.
        fixture.GitCommand("merge", "--quit");
        Need(!File.Exists(fixture.PathInSource(".git/MERGE_HEAD")) && fixture.GitCommand("ls-files", "--unmerged", "--", Tracked)
            .Split('\n').Length == 3, "unmerged entries persist without a merge-in-progress marker");
        var before = fixture.Index;
        var contents = File.ReadAllBytes(fixture.PathInSource(Tracked));
        var (baseline, _) = await fixture.CaptureAsync();
        Need(baseline is null && fixture.NoSnapshot && fixture.ScratchClosed && before.SequenceEqual(fixture.Index) &&
            contents.SequenceEqual(File.ReadAllBytes(fixture.PathInSource(Tracked))), "unmerged source was captured or changed");
        fixture.Write(Tracked, "state = 'resolved'\n");
        fixture.GitCommand("add", "--", Tracked);
        Need((await fixture.CaptureAsync()).Baseline is not null, "same fixture captures after ordinary stage-zero resolution");
    }

    private static async Task MovingAsync(Fixture fixture)
    {
        var index = fixture.Index;
        var edits = 0;
        Task<bool> Move(string path, CancellationToken _)
        {
            if (edits == 0 && fixture.HasCaptureScope)
            {
                fixture.Write(path, "# intervening owner edit\n");
                edits++;
            }
            return Task.FromResult(true);
        }
        foreach (var path in new[] { ".git/info/exclude", Absent })
        {
            edits = 0;
            var (denied, _) = await fixture.CaptureAsync(untracked: [Selected], absent: [Absent], authority: token => Move(path, token));
            Need(edits == 1 && denied is null && fixture.NoSnapshot && fixture.ScratchClosed && fixture.Index.SequenceEqual(index) &&
                File.ReadAllText(fixture.PathInSource(path)) == "# intervening owner edit\n", "capture did not fence intervening owner change");
        }
        Need((await fixture.CaptureAsync(untracked: [Selected])).Baseline is not null,
            "fresh exact authority cannot capture the intentionally changed fixture");
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static void Need(bool accepted, string description) { if (!accepted) throw new InvalidOperationException(description); }

    private sealed class Fixture : IDisposable
    {
        private readonly string root = Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : "/tmp", $"confluxor-v08-git-selection-{Guid.NewGuid():N}");
        private readonly Guid repository = Guid.NewGuid();
        private string Source => Path.Combine(root, "source");
        private string Policies => Path.Combine(root, "policies");
        private string Artifacts => Path.Combine(root, "artifact");
        private string Scratch => Path.Combine(Artifacts, "git-scratch-v1");
        internal byte[] Index => File.ReadAllBytes(PathInSource(".git/index"));
        internal bool NoSnapshot => !Directory.EnumerateFiles(Artifacts, "*.source").Any();
        internal bool ScratchClosed => !Directory.Exists(Scratch) || Directory.EnumerateFileSystemEntries(Scratch)
            .Select(Path.GetFileName).All(name => name == ".lock");
        internal bool HasCaptureScope => Directory.Exists(Scratch) &&
            Directory.EnumerateDirectories(Scratch, "work-*").Any(path => File.Exists(Path.Combine(path, "ready")));

        internal Fixture()
        {
            foreach (var directory in new[] { root, Source, Policies, Artifacts, PathInSource("src") }) Directory.CreateDirectory(directory, PrivateDirectory);
            GitCommand("init", "-q", "--template=", "-b", "main", "--object-format=sha1");
            Write(Tracked, "state = 'base'\n");
            Commit("base");
            Directory.CreateDirectory(PathInSource(".git/info"), PrivateDirectory);
            Write(Selected, "selected = True\n");
        }

        internal string PathInSource(string path) => Path.Combine(Source, path);
        internal void Write(string path, string content) => File.WriteAllText(PathInSource(path), content);
        internal void Commit(string message)
        {
            GitCommand("add", "--", Tracked);
            GitCommand("commit", "-qm", message);
        }

        internal string GitCommand(params string[] args) => GitCommand(0, args);
        internal string GitCommand(int exit, params string[] args)
        {
            var start = new ProcessStartInfo(Git) { WorkingDirectory = Source, RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
            foreach (var arg in new[] { "-c", "user.name=Confluxor fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false" }.Concat(args))
                start.ArgumentList.Add(arg);
            start.Environment.Clear();
            start.Environment["PATH"] = "/usr/bin:/bin";
            start.Environment["HOME"] = root;
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Git fixture process unavailable.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(10000))
            {
                process.Kill(entireProcessTree: true);
                throw new InvalidOperationException("Git fixture process timed out.");
            }
            Need(process.ExitCode == exit, $"Unexpected Git fixture exit {process.ExitCode} for {args[0]}: {stderr.GetAwaiter().GetResult()}");
            return stdout.GetAwaiter().GetResult().TrimEnd('\n');
        }

        internal async Task<(EngineeringSourceBaseline? Baseline, LocalDirectorySourceCapture Capture)> CaptureAsync(
            string[]? untracked = null, string[]? absent = null, Func<CancellationToken, Task<bool>>? authority = null)
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, repository, directory = Source,
                files = new[] { Tracked }, untracked, absentPaths = absent, gitExecutable = Git });
            var pin = Hash(payload);
            var policy = Path.Combine(Policies, pin + ".json");
            File.WriteAllBytes(policy, payload);
            File.SetUnixFileMode(policy, PrivateFile);
            var intent = new EngineeringRunIntent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1,
                Guid.NewGuid(), "1", false, Guid.NewGuid(), WorkflowMode.Build,
                new(new(Guid.NewGuid(), "1"), repository, "local-git", pin, new string('b', 64), null), new string('c', 64));
            var reader = new LocalDirectorySourceCapture(Policies, Artifacts);
            return (await reader.CaptureAsync(intent, authority ?? (_ => Task.FromResult(true)), default), reader);
        }
        public void Dispose() => Directory.Delete(root, recursive: true);
    }
}
