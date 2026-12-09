using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Orchestrix.Worker.Workflows;

if (OperatingSystem.IsWindows())
    throw new PlatformNotSupportedException("This fixture exercises the POSIX scratch store.");

await RunAsync();

[UnsupportedOSPlatform("windows")]
static async Task RunAsync()
{
    Check(!JsonSerializer.IsReflectionEnabledByDefault, "JSON reflection is disabled");
    var temporary = Directory.CreateTempSubdirectory("orchestrix-reflection-");
    var root = temporary.FullName;
    if (OperatingSystem.IsMacOS() && (root == "/tmp" || root.StartsWith("/tmp/", StringComparison.Ordinal) ||
        root.StartsWith("/var/", StringComparison.Ordinal)))
        root = "/private" + root;
    try
    {
        var workspace = Guid.NewGuid();
        var run = Guid.NewGuid();
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Fixture executable is unavailable.");
        var artifact = Path.Combine(root, "immutable");
        ReadOnlyMemory<byte> payload = "synthetic candidate"u8.ToArray();
        var digest = Convert.ToHexString(SHA256.HashData(payload.Span));
        var store = new FileEngineeringCandidateStore(root, workspace);
        await store.WriteImmutableAsync(artifact, payload, run, "stage-test-artifact", default);
        await store.WriteImmutableAsync(artifact, payload, run, "stage-test-artifact", default);
        Check(File.ReadAllBytes(artifact).AsSpan().SequenceEqual(payload.Span), "staging and exact replay preserve the artifact");

        var ownership = Path.Combine(root, "git-scratch-v1");
        using (var scope = GitScratchScope.Create(root, new(workspace, run, "synthetic-git", digest), executable, artifact))
        {
            var start = new ProcessStartInfo(executable);
            start.ArgumentList.Add("synthetic argument");
            var launch = scope.RecordLaunch(start);
            var path = Path.Combine(Path.GetDirectoryName(scope.Metadata)!, "launch-" + launch);
            using var record = JsonDocument.Parse(File.ReadAllBytes(path));
            var arguments = record.RootElement.EnumerateArray().Select(value => value.GetString());
            Check(arguments.SequenceEqual([executable, "synthetic argument"]), "launch receipt retains the existing wire format");
            Check(!GitScratchScope.Reconcile(root, default), "a held owner ticket prevents restart cleanup");
        }

        var nonce = Guid.NewGuid().ToString("N");
        var orphan = Path.Combine(ownership, "work-" + nonce + ".owner");
        await using (var stream = new FileStream(orphan, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write,
            UnixCreateMode = OperatingSystem.IsWindows() ? null : UnixFileMode.UserRead | UnixFileMode.UserWrite
        }))
        {
            using var writer = new Utf8JsonWriter(stream);
            writer.WriteStartArray();
            foreach (var field in new[] { "git-scratch-v1", nonce, workspace.ToString("D"), run.ToString("D"),
                         "synthetic-git", digest, executable, artifact })
                writer.WriteStringValue(field);
            writer.WriteEndArray();
        }
        Check(GitScratchScope.Reconcile(root, default) && !File.Exists(orphan),
            "restart reads and retires an existing v1 owner ticket");
        Console.WriteLine("5 passed, 0 failed, 0 skipped.");
    }
    finally
    {
        Directory.Delete(root, recursive: true);
    }
}

static void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
}
