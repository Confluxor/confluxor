using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using Orchestrix.Worker.Workflows;

internal static class ScratchRecovery
{
    internal static async Task RunAsync()
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Run this lane on a POSIX host.");
        await RunPosixAsync();
    }

    [UnsupportedOSPlatform("windows")]
    private static async Task RunPosixAsync()
    {
        var parent = Directory.CreateTempSubdirectory("orchestrix-git-test-");
        var root = parent.FullName;
        if (OperatingSystem.IsMacOS() && root.StartsWith("/var/", StringComparison.Ordinal)) root = "/private" + root;
        var ownership = Path.Combine(root, "git-scratch-v1");
        var source = Path.Combine(root, "source");
        Directory.CreateDirectory(source);
        var operation = new GitOperation(Guid.NewGuid(), Guid.NewGuid(), "synthetic-check", new('f', 40));
        try
        {
            Check(GitScratchScope.Reconcile(root, default), "empty recovery root");
            var orphan = Path.Combine(ownership, "work-" + Guid.NewGuid().ToString("N"));
            PrivateWrite(orphan + ".owner", Receipt(orphan));
            Check(GitScratchScope.Reconcile(root, default) && !File.Exists(orphan + ".owner"), "intent before scratch creation");
            PrivateWrite(orphan + ".owner", Receipt(orphan));
            Directory.CreateDirectory(orphan, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Check(GitScratchScope.Reconcile(root, default) && !Directory.Exists(orphan), "interruption before scratch acknowledgement");
            Directory.CreateDirectory(orphan, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Check(!GitScratchScope.Reconcile(root, default) && Directory.Exists(orphan), "unrelated directory is preserved");
            Directory.Delete(orphan);

            var executable = Path.Combine(root, "trusted-synthetic");
            var witness = Path.Combine(root, "effect");
            await File.WriteAllTextAsync(executable, "#!/bin/sh\n: > \"$1\"\n/bin/sleep 2\n");
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using var scope = GitScratchScope.Create(root, operation, executable, source);
            var launch = new ProcessStartInfo(executable);
            launch.ArgumentList.Add(witness);
            var invocation = scope.RecordLaunch(launch);
            using var helper = Process.Start(scope.Supervise(launch, invocation)) ?? throw new InvalidOperationException("Supervisor unavailable.");
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!File.Exists(witness))
            {
                if (helper.HasExited) throw new InvalidOperationException("Supervisor exited before the witness.");
                await Task.Delay(10, deadline.Token);
            }
            var scratch = Path.GetDirectoryName(scope.Metadata)!;
            scope.Dispose(); // Releases the Worker-side owner while the helper still holds its exact lock.
            Check(!GitScratchScope.Reconcile(root, default) && Directory.Exists(scratch),
                "active helper independently protects scratch after owner ends");
            await helper.WaitForExitAsync(deadline.Token);
            Check(helper.ExitCode == 0 && GitScratchScope.Reconcile(root, default) && !Directory.Exists(scratch),
                "terminated helper permits exact scratch recovery");
            Check(Directory.Exists(source) && File.Exists(witness) && GitScratchScope.Reconcile(root, default),
                "idempotent recovery preserves unrelated resources");
            Console.WriteLine("7 passed, 0 failed, 0 skipped.");
        }
        finally { Directory.Delete(root, recursive: true); }

        string Receipt(string path) => JsonSerializer.Serialize(new[]
        {
            "git-scratch-v1", Path.GetFileName(path)[5..], operation.Workspace.ToString("D"), operation.Run.ToString("D"),
            operation.Purpose, operation.Candidate, "/usr/bin/git", source
        });

        static void PrivateWrite(string path, string contents)
        {
            using var file = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            });
            using var writer = new StreamWriter(file);
            writer.Write(contents);
        }
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        Console.WriteLine("PASS " + label);
    }
}
