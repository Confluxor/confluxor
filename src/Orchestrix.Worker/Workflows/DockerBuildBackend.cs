using System.Collections.Immutable;
using System.Diagnostics;
using System.Formats.Tar;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Workflows;

/// <summary>Trusted launcher. The workload receives one regular-file archive on stdin, and no host mounts.</summary>
public sealed class DockerBuildBackend : IEngineeringBuildBackend
{
    private const string Workspace = "/workspace";
    private const string Bootstrap = """
        umask 077
        /bin/tar -xf - --no-same-owner --no-same-permissions || exit 125
        exec "$@"
        """;
    private readonly string executable;
    private readonly string socket;
    private readonly string configDirectory;
    private readonly string image;
    private readonly ImmutableDictionary<string, ImmutableArray<string>> commands;

    public bool ContainmentApproved { get; }

    public DockerBuildBackend(string executable, string socket, string configDirectory, string image,
        ImmutableDictionary<string, ImmutableArray<string>> commands, bool containmentApproved)
    {
        var digest = image.Split("@sha256:", StringSplitOptions.None);
        if (!(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) ||
            !Path.IsPathFullyQualified(executable) || !Path.IsPathFullyQualified(socket) ||
            !Path.IsPathFullyQualified(configDirectory) ||
            digest is not [var repository, var hash] || repository.Length == 0 ||
            !char.IsAsciiLetterOrDigit(repository[0]) ||
            !repository.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '/' or ':') ||
            hash.Length != 64 || !hash.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f') ||
            commands.Count is < 1 or > 64 || commands.Values.Any(command => command.IsDefaultOrEmpty ||
                command.Length > 64 || !ImageExecutable(command[0]) ||
                command.Any(arg => arg is null || arg.Length > 1024 || arg.Contains('\0'))))
            throw new ArgumentException("Invalid Docker Build configuration.");

        this.executable = executable;
        this.socket = socket;
        this.configDirectory = configDirectory;
        this.image = image;
        this.commands = commands;
        ContainmentApproved = containmentApproved && File.Exists(executable) && Directory.Exists(configDirectory);
    }

    private static bool ImageExecutable(string? path)
    {
        if (path is null || !path.StartsWith('/') || path.Any(char.IsControl)) return false;
        var parts = path[1..].Split('/');
        return parts.All(part => part is not ("" or "." or "..")) &&
            parts[0] is not ("workspace" or "proc" or "dev" or "sys");
    }

    public bool SupportsChecks(ImmutableHashSet<string> checks) =>
        checks.Count > 0 && checks.All(commands.ContainsKey);

    public async Task<ImmutableArray<EngineeringCheckEvidence>> ExecuteAsync(EngineeringBuildJob job,
        Func<CancellationToken, Task<bool>> checkpoint, CancellationToken cancellationToken)
    {
        if (!ContainmentApproved || !EngineeringBuild.Valid(job) || !SupportsChecks(job.Checks))
            return [];
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(job.Timeout);
        if (!await checkpoint(deadline.Token) || !await ImageHasNoVolumesAsync(deadline.Token)) return [];
        var results = ImmutableArray.CreateBuilder<EngineeringCheckEvidence>();
        foreach (var name in job.Checks.Order(StringComparer.Ordinal))
        {
            if (deadline.IsCancellationRequested || !await checkpoint(deadline.Token))
                break;
            results.Add(new(name, await RunCheckAsync(job, commands[name], deadline.Token)));
        }
        return results.ToImmutable();
    }

    // Arguments are explicit so fixture assertions can exercise the actual launch specification.
    public static ImmutableArray<string> LaunchArguments(string image, string name, int seconds,
        ImmutableArray<string> command) => LaunchArguments(image, name, seconds, command, null);

    private static ImmutableArray<string> LaunchArguments(string image, string name, int seconds,
        ImmutableArray<string> command, string? containerIdFile) =>
        ["run", "--name", name, .. (containerIdFile is null ? Array.Empty<string>() : ["--cidfile=" + containerIdFile]), "--rm", "--interactive", "--pull=never", "--network=none", "--read-only",
         "--cap-drop=ALL", "--security-opt=no-new-privileges", "--user=65532:65532", "--pids-limit=64",
         "--memory=512m", "--memory-swap=512m", "--cpus=1", "--no-healthcheck", "--log-driver=none",
         "--ipc=none", "--ulimit=core=0", "--env=HOME=/workspace", "--env=TMPDIR=/workspace",
         "--tmpfs=/workspace:rw,nosuid,nodev,size=64m,mode=0700,uid=65532,gid=65532", "--workdir=" + Workspace,
         "--entrypoint=/usr/bin/timeout", image, "--signal=KILL",
         seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + "s", "/bin/sh", "-ec", Bootstrap,
         "orchestrix-check", .. command];

    private async Task<int?> RunCheckAsync(EngineeringBuildJob job, ImmutableArray<string> command, CancellationToken token)
    {
        // The host-side receipt is private to this attempt. A name collision or a lost
        // creation acknowledgement does not grant authority to remove a named container.
        DirectoryInfo receiptDirectory;
        try { receiptDirectory = Directory.CreateTempSubdirectory("orchestrix-build-"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
        var container = "orchestrix-check-" + receiptDirectory.Name["orchestrix-build-".Length..];
        var receipt = Path.Combine(receiptDirectory.FullName, "container.id");
        var marker = Path.Combine(receiptDirectory.FullName, "launcher.lock");
        FileStream activity;
        try { activity = new FileStream(marker, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
        using var process = Create(LaunchArguments(image, container, (int)job.Timeout.TotalSeconds, command, receipt), stdin: true);
        using var outputBudget = CancellationTokenSource.CreateLinkedTokenSource(token);
        var started = false;
        var finished = false;
        try
        {
            token.ThrowIfCancellationRequested();
            started = process.Start();
            if (!started) return null;
            var drain = Task.WhenAll(DiscardBoundedAsync(process.StandardOutput.BaseStream, outputBudget),
                DiscardBoundedAsync(process.StandardError.BaseStream, outputBudget));
            await using (var input = process.StandardInput.BaseStream)
            {
                await using var archive = new TarWriter(input, TarEntryFormat.Pax, leaveOpen: true);
                foreach (var (path, bytes) in job.CandidateFiles.OrderBy(file => file.Key, StringComparer.Ordinal))
                {
                    using var content = new MemoryStream(bytes.ToArray(), writable: false);
                    var entry = new PaxTarEntry(TarEntryType.RegularFile, path) { DataStream = content };
                    await archive.WriteEntryAsync(entry, outputBudget.Token);
                }
            }
            await process.WaitForExitAsync(outputBudget.Token);
            await drain;
            if (outputBudget.IsCancellationRequested) return null;
            // Launch errors and timeout/signal exits require cleanup of any acknowledged container.
            finished = process.ExitCode is >= 0 and < 124;
            return finished ? process.ExitCode : null;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or
            System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            return null;
        }
        finally
        {
            if (started && !finished)
            {
                if (!process.HasExited)
                {
                    try { process.Kill(entireProcessTree: true); }
                    catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                }
                if (ReadContainerId(receipt) is { } id) finished = await RemoveAsync(id);
            }
            try
            {
                // The supervisor reconciles ambiguous launches against this exact daemon.
                // An unacknowledged or failed removal cannot erase the only ownership evidence.
                if (!started || finished)
                {
                    File.Delete(receipt);
                    File.Delete(marker);
                    receiptDirectory.Delete();
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            finally { activity.Dispose(); }
        }
    }

    private static string? ReadContainerId(string receipt)
    {
        try
        {
            using var file = File.OpenRead(receipt);
            var length = file.Length;
            if (length is not (64 or 65)) return null;
            Span<byte> data = stackalloc byte[(int)length];
            file.ReadExactly(data);
            if (file.ReadByte() != -1 || (data.Length == 65 && data[64] != (byte)'\n')) return null;
            var id = System.Text.Encoding.ASCII.GetString(data[..64]);
            return id.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f') ? id : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private static async Task DiscardBoundedAsync(Stream stream, CancellationTokenSource limit)
    {
        var buffer = new byte[8192];
        var remaining = 1024 * 1024;
        try
        {
            int count;
            while ((count = await stream.ReadAsync(buffer.AsMemory(), limit.Token)) != 0)
            {
                remaining -= count;
                if (remaining >= 0) continue;
                await limit.CancelAsync();
                return;
            }
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // Peer closure and cancellation carry no workload diagnostics.
        }
    }

    private async Task<bool> ImageHasNoVolumesAsync(CancellationToken token)
    {
        // Declared image volumes create writable daemon-managed mounts even with --read-only.
        using var process = Create(["image", "inspect", "--format", "{{len .Config.Volumes}}", image], stdin: false);
        var started = false;
        try
        {
            token.ThrowIfCancellationRequested();
            started = process.Start();
            if (!started) return false;
            var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
            var output = new char[4];
            var count = await process.StandardOutput.ReadBlockAsync(output.AsMemory(), token);
            if (count == output.Length) return false;
            await process.WaitForExitAsync(token);
            await stderr;
            return process.ExitCode == 0 && new string(output, 0, count).Trim() == "0";
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or
            System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            return false;
        }
        finally
        {
            if (started && !process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
    }

    private async Task<bool> RemoveAsync(string container)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var cleanup = Create(["rm", "--force", container], stdin: false);
        var started = false;
        try
        {
            started = cleanup.Start();
            if (!started) return false;
            await Task.WhenAll(cleanup.WaitForExitAsync(deadline.Token), Drain(cleanup, deadline.Token));
            return cleanup.ExitCode == 0;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or
            System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            if (started && !cleanup.HasExited)
            {
                try { cleanup.Kill(entireProcessTree: true); }
                catch (Exception failure) when (failure is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            return false;
        }
    }

    private Process Create(IEnumerable<string> arguments, bool stdin)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardInput = stdin,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment.Clear();
        foreach (var argument in new[] { "--config", configDirectory, "--host", "unix://" + socket }.Concat(arguments))
            start.ArgumentList.Add(argument);
        return new Process { StartInfo = start };
    }

    private static Task Drain(Process process, CancellationToken token) =>
        Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, token),
            process.StandardError.BaseStream.CopyToAsync(Stream.Null, token));
}
