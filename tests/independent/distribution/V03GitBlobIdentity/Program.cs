using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Text;
using Confluxor.Worker.Workflows;

if (!OperatingSystem.IsMacOS() || !File.Exists("/usr/bin/git") || !File.Exists("/usr/bin/python3"))
{
    Console.Error.WriteLine("Requires macOS with approved system Git and Python, and private local scratch.");
    return 2;
}
await Cases.RunAsync();
return 0;

[SupportedOSPlatform("macos")]
static class Cases
{
    private const string Git = "/usr/bin/git";
    private const string Document = "docs/context.md";
    private const string Original = "exact pinned content\n";
    private const string Changed = "later moving branch\n";
    private const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    internal static async Task RunAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var cases = new (string Description, Func<Fixture, Task> Test)[]
        {
            ("exact commit and blob identity survive moving branch", MovingBranchAsync),
            ("materializer replacement refs cannot redirect a pinned source", ReplacementsAsync),
            ("only regular bounded UTF-8 text blobs contribute context", OrdinaryFilesAsync),
            ("same-length alternate bytes at a pinned object path are rejected", SubstitutedObjectAsync),
        };
        foreach (var (description, test) in cases)
        {
            foreach (var format in new[] { "sha1", "sha256" })
            {
                using var fixture = new Fixture(format, timeout.Token);
                await fixture.InitializeAsync();
                await test(fixture);
            }
            Console.WriteLine("PASS " + description + " (SHA-1 and SHA-256)");
        }
        Console.WriteLine($"V03 pinned Git blob context: {cases.Length} passed, 0 failed, 0 skipped.");
    }

    private static async Task MovingBranchAsync(Fixture fixture)
    {
        using var reader = await fixture.OpenAsync();
        Need(await reader.SourceIsBareAsync(fixture.Token) &&
            await reader.SourceRefAsync("refs/heads/main", fixture.Token) == fixture.Newer,
            "The fixture did not advance its real branch while retaining both commits.");
        Need(await ReadAsync(reader, fixture, fixture.Base) == (fixture.ObjectId, Original),
            "Pinned context was read from advancing branch or lost the independently resolved blob identity.");
        var newer = await ReadAsync(reader, fixture, fixture.Newer);
        Need(newer is { Text: Changed } && newer.Value.ObjectId != fixture.ObjectId,
            "The newer commit was not separately and accurately observed.");
    }

    private static async Task ReplacementsAsync(Fixture fixture)
    {
        await fixture.BareGitAsync("replace", fixture.Base, fixture.Newer);
        Need(await fixture.BareGitAsync("show", $"{fixture.Base}:{Document}") == Changed,
            "Positive control did not load the configured Git replacement reference.");
        using var reader = await fixture.OpenAsync();
        Need(await ReadAsync(reader, fixture, fixture.Base) == (fixture.ObjectId, Original),
            "The production reader loaded the source materializer's replacement ref.");
    }

    private static async Task OrdinaryFilesAsync(Fixture fixture)
    {
        using var reader = await fixture.OpenAsync();
        Need(await ReadAsync(reader, fixture, fixture.Base) == (fixture.ObjectId, Original),
            "Positive text control did not resolve the exact object.");
        foreach (var name in new[] { "docs/executable.md", "docs/alias.md", "docs/binary.md", "docs/absent.md" })
            Need(await reader.ReadOrdinaryTextBlobAsync(fixture.Base, name, 1, 64, fixture.Token) is null,
                "Non-ordinary Git entry was offered as repository context.");
        Need(await reader.ReadOrdinaryTextBlobAsync(fixture.Base, Document, 1, Original.Length - 1, fixture.Token) is null,
            "An over-budget configured input was truncated or admitted.");
    }

    private static async Task SubstitutedObjectAsync(Fixture fixture)
    {
        var looseObject = Path.Combine(fixture.Bare, "objects", fixture.ObjectId[..2], fixture.ObjectId[2..]);
        var alternate = new string('x', Original.Length - 1) + "\n";
        Need(File.Exists(looseObject), "Guaranteed loose stock Git fixture object was missing.");
        var displaced = Path.Combine(fixture.Bare, "fixture-original-object");
        File.Move(looseObject, displaced);
        await using (var file = new FileStream(looseObject, FileMode.CreateNew))
        await using (var encoded = new ZLibStream(file, CompressionLevel.Optimal))
        {
            var bytes = Encoding.UTF8.GetBytes($"blob {Encoding.UTF8.GetByteCount(alternate)}\0{alternate}");
            await encoded.WriteAsync(bytes, fixture.Token);
        }
        Need(await fixture.BareGitAsync("cat-file", "blob", fixture.ObjectId) == alternate,
            "Tamper witness did not retain a same-length readable object at the old identity.");
        using var reader = await fixture.OpenAsync();
        Need(await ReadAsync(reader, fixture, fixture.Base) is null,
            "A same-length substituted object was accepted at the previously pinned digest.");
        Need((await ReadAsync(reader, fixture, fixture.Newer)) is { Text: Changed },
            "Integrity failure in one object tainted unrelated pinned context.");
    }

    private static Task<(string ObjectId, string Text)?> ReadAsync(IsolatedGitRepository reader, Fixture fixture, string commit) =>
        reader.ReadOrdinaryTextBlobAsync(commit, Document, 1, 64, fixture.Token);

    private static void Need(bool condition, string invariant)
    {
        if (!condition) throw new InvalidOperationException(invariant);
    }

    private sealed class Fixture(string format, CancellationToken token) : IDisposable
    {
        private string Directory { get; } = Path.Combine("/private/tmp", $"confluxor-v03-git-context-{Guid.NewGuid():N}");
        private string Work => Path.Combine(Directory, "work");
        private string Scratch => Path.Combine(Directory, "scratch");
        internal string Bare => Path.Combine(Directory, "objects.git");
        internal string Base { get; private set; } = "";
        internal string Newer { get; private set; } = "";
        internal string ObjectId { get; private set; } = "";
        internal CancellationToken Token => token;

        internal async Task InitializeAsync()
        {
            foreach (var path in new[] { Directory, Work, Scratch, Path.Combine(Work, "docs") })
                System.IO.Directory.CreateDirectory(path, PrivateDirectory);
            await GitAsync("init", "--quiet", "--template=", "--initial-branch=main", "--object-format=" + format, Work);
            File.WriteAllText(Path.Combine(Work, Document), Original);
            var executable = Path.Combine(Work, "docs/executable.md");
            File.WriteAllText(executable, "ordinary text but executable\n");
            File.SetUnixFileMode(executable, PrivateDirectory);
            File.CreateSymbolicLink(Path.Combine(Work, "docs/alias.md"), "context.md");
            File.WriteAllBytes(Path.Combine(Work, "docs/binary.md"), [0x61, 0x00, 0xff, 0x0a]);
            await WorkGitAsync("add", "--", "docs");
            await CommitAsync("pinned material");
            Base = (await WorkGitAsync("rev-parse", "HEAD")).TrimEnd();
            ObjectId = (await WorkGitAsync("rev-parse", "HEAD:" + Document)).TrimEnd();
            File.WriteAllText(Path.Combine(Work, Document), Changed);
            await WorkGitAsync("add", "--", Document);
            await CommitAsync("advance branch");
            Newer = (await WorkGitAsync("rev-parse", "HEAD")).TrimEnd();
            // Move the fresh private store rather than exercising a file transport.
            System.IO.Directory.Move(Path.Combine(Work, ".git"), Bare);
            await BareGitAsync("config", "core.bare", "true");
            Need(Base.Length == (format == "sha256" ? 64 : 40) && Base.Length == Newer.Length &&
                Base.Length == ObjectId.Length && Base != Newer, "Fixture object format or pinned lineage differs.");
        }

        internal Task<IsolatedGitRepository> OpenAsync() => IsolatedGitRepository.OpenAsync(Git, Bare, Base.Length, token,
            new(Guid.NewGuid(), Guid.NewGuid(), "context-read", Base), Scratch);

        private Task<string> CommitAsync(string message) => WorkGitAsync("-c", "user.name=fixture",
            "-c", "user.email=fixture@example.invalid", "commit", "--quiet", "--message", message);

        internal Task<string> BareGitAsync(params string[] args) => GitAsync(["--git-dir", Bare, ..args]);
        private Task<string> WorkGitAsync(params string[] args) => GitAsync(["-C", Work, ..args]);

        private async Task<string> GitAsync(params string[] args)
        {
            var start = new ProcessStartInfo(Git)
            {
                WorkingDirectory = Directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            };
            start.Environment.Clear();
            start.Environment["PATH"] = "/usr/bin:/bin";
            start.Environment["HOME"] = Directory;
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
            start.Environment["GIT_ALLOW_PROTOCOL"] = "";
            start.Environment["GIT_TERMINAL_PROMPT"] = "0";
            foreach (var arg in args)
                start.ArgumentList.Add(arg);
            using var git = Process.Start(start) ?? throw new InvalidOperationException("Could not start fixture Git.");
            var stdout = git.StandardOutput.ReadToEndAsync(token);
            var stderr = git.StandardError.ReadToEndAsync(token);
            await git.WaitForExitAsync(token);
            await stderr;
            Need(git.ExitCode == 0, "Fixture Git returned nonzero during local object preparation.");
            return await stdout;
        }

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
