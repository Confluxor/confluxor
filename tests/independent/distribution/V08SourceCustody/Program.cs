using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

if (!(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) ||
    RuntimeInformation.ProcessArchitecture is not (Architecture.Arm64 or Architecture.X64))
{
    Console.Error.WriteLine("Required prerequisite: macOS or Linux on ARM64 or x64 with descriptor-checked storage.");
    return 2;
}

await Cases.RunAsync();
return 0;

[UnsupportedOSPlatform("windows")]
static class Cases
{
    private const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const string SourceFile = "work.txt";
    private const string Original = "frozen content";
    private const string Changed = "working edit";
    private static readonly CancellationToken Token = CancellationToken.None;

    public static async Task RunAsync()
    {
        var cases = new (string Name, Func<Fixture, Task> Test)[]
        {
            ("frozen bytes survive construction of a new reader and live edits", FrozenAsync),
            ("sealed address refuses foreign workspace, run, repository, and policy", ScopeAsync),
            ("modified artifact bytes are denied without repairing the artifact", ChangedArtifactAsync),
            ("replacement symbolic link is denied even when it points to exact bytes", LinkedArtifactAsync),
            ("authority withdrawal during capture publishes no artifact", WithdrawalAsync),
        };

        foreach (var (name, test) in cases)
        {
            using var fixture = new Fixture();
            await test(fixture);
            Console.WriteLine($"PASS {name}");
        }
        Console.WriteLine($"PASS V08 source custody ({cases.Length} checks)");
    }

    private static async Task FrozenAsync(Fixture fixture)
    {
        var baseline = await fixture.CaptureAsync();
        Need(baseline.Valid && baseline.Workspace == fixture.Intent.Workspace &&
            baseline.Run == fixture.Intent.Run && baseline.Repository == fixture.Intent.Policy.Repository &&
            baseline.SourcePolicy == fixture.Intent.Policy.SourcePolicy, "Wrong sealed lineage.");
        Need(Fingerprint(File.ReadAllBytes(fixture.Artifact(baseline))) == baseline.Digest, "Wrong content address.");
        File.WriteAllText(fixture.SourcePath, Changed);
        var snapshot = await fixture.Reader().ReadAsync(baseline, Token);
        Need(snapshot is { Files: [var entry] } && entry.Path == SourceFile &&
            entry.Content.SequenceEqual(System.Text.Encoding.UTF8.GetBytes(Original)) &&
            entry.Digest == Fingerprint(entry.Content), "Reopened reader did not retain the exact frozen bytes.");
        Need(File.ReadAllText(fixture.SourcePath) == Changed, "Reader altered the working source.");
    }

    private static async Task ScopeAsync(Fixture fixture)
    {
        var baseline = await fixture.CaptureAsync();
        var reader = fixture.Reader();
        Need(await reader.ReadAsync(baseline with { Workspace = Guid.NewGuid() }, Token) is null, "Foreign workspace accepted.");
        Need(await reader.ReadAsync(baseline with { Run = Guid.NewGuid() }, Token) is null, "Foreign run accepted.");
        Need(await reader.ReadAsync(baseline with { Repository = Guid.NewGuid() }, Token) is null, "Foreign repository accepted.");
        Need(await reader.ReadAsync(baseline with { SourcePolicy = new string('a', 64) }, Token) is null, "Foreign policy accepted.");
        Need(await reader.ReadAsync(baseline, Token) is not null, "Exact scope no longer readable.");
    }

    private static async Task ChangedArtifactAsync(Fixture fixture)
    {
        var baseline = await fixture.CaptureAsync();
        var path = fixture.Artifact(baseline);
        var changed = File.ReadAllBytes(path);
        changed[^1] ^= 1;
        File.WriteAllBytes(path, changed);
        Need(await fixture.Reader().ReadAsync(baseline, Token) is null, "Modified artifact accepted.");
        Need(File.ReadAllBytes(path).SequenceEqual(changed), "Reader unexpectedly repaired custody.");
    }

    private static async Task LinkedArtifactAsync(Fixture fixture)
    {
        var baseline = await fixture.CaptureAsync();
        var path = fixture.Artifact(baseline);
        var target = Path.Combine(fixture.Directory, "external-source");
        File.Move(path, target);
        File.CreateSymbolicLink(path, target);
        Need(Fingerprint(File.ReadAllBytes(target)) == baseline.Digest, "Fixture did not preserve the exact target.");
        Need(await fixture.Reader().ReadAsync(baseline, Token) is null, "Linked artifact accepted.");
    }

    private static async Task WithdrawalAsync(Fixture fixture)
    {
        var checks = 0;
        Need(await fixture.Reader().CaptureAsync(fixture.Intent, _ => Task.FromResult(++checks == 1), Token) is null &&
            checks == 2, "Source capture did not stop at the revoked checkpoint.");
        Need(!System.IO.Directory.EnumerateFileSystemEntries(fixture.Artifacts).Any(), "Revocation published a source artifact.");
        Need(File.ReadAllText(fixture.SourcePath) == Original, "Revocation modified working source.");
    }

    private static void Need(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static string Fingerprint(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private sealed class Fixture : IDisposable
    {
        public string Directory { get; } = Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : "/tmp",
            $"confluxor-v08-source-{Guid.NewGuid():N}");
        public string Artifacts { get; }
        public string SourcePath { get; }
        public EngineeringRunIntent Intent { get; }
        private readonly string policies;

        public Fixture()
        {
            System.IO.Directory.CreateDirectory(Directory, PrivateDirectory);
            var source = Path.Combine(Directory, "source");
            policies = Path.Combine(Directory, "policies");
            Artifacts = Path.Combine(Directory, "artifacts");
            System.IO.Directory.CreateDirectory(source, PrivateDirectory);
            System.IO.Directory.CreateDirectory(policies, PrivateDirectory);
            System.IO.Directory.CreateDirectory(Artifacts, PrivateDirectory);
            SourcePath = Path.Combine(source, SourceFile);
            File.WriteAllText(SourcePath, Original);
            File.SetUnixFileMode(SourcePath, PrivateFile);
            var repository = Guid.NewGuid();
            var payload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = 1, repository, directory = source, files = new[] { SourceFile },
            });
            var pin = Fingerprint(payload);
            var policy = Path.Combine(policies, pin + ".json");
            File.WriteAllBytes(policy, payload);
            File.SetUnixFileMode(policy, PrivateFile);
            Intent = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1,
                Guid.NewGuid(), "1", false, Guid.NewGuid(), WorkflowMode.Build,
                new(new(Guid.NewGuid(), "1"), repository, "local-directory", pin, new string('b', 64), null),
                new string('c', 64));
        }

        public LocalDirectorySourceCapture Reader() => new(policies, Artifacts);

        public async Task<EngineeringSourceBaseline> CaptureAsync() =>
            await Reader().CaptureAsync(Intent, _ => Task.FromResult(true), Token)
                ?? throw new InvalidOperationException("Expected exact source fixture to be captured.");

        public string Artifact(EngineeringSourceBaseline baseline) => Path.Combine(Artifacts, baseline.Digest + ".source");

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
