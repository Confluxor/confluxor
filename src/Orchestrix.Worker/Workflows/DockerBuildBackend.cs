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
        exec /usr/bin/timeout --signal=KILL "$@"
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
        ImmutableArray<string> command) =>
        ["run", "--name", name, "--rm", "--interactive", "--pull=never", "--network=none", "--read-only",
         "--cap-drop=ALL", "--security-opt=no-new-privileges", "--user=65532:65532", "--pids-limit=64",
         "--memory=512m", "--memory-swap=512m", "--cpus=1", "--no-healthcheck", "--log-driver=none",
         "--ipc=none", "--ulimit=core=0", "--env=HOME=/workspace", "--env=TMPDIR=/workspace",
         "--tmpfs=/workspace:rw,nosuid,nodev,size=64m,mode=0700,uid=65532,gid=65532", "--workdir=" + Workspace,
         "--entrypoint=/bin/sh", image, "-ec", Bootstrap, "orchestrix-check",
         seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + "s", .. command];

    private async Task<int?> RunCheckAsync(EngineeringBuildJob job, ImmutableArray<string> command, CancellationToken token)
    {
        var container = "orchestrix-check-" + Guid.NewGuid().ToString("N");
        using var process = Create(LaunchArguments(image, container, (int)job.Timeout.TotalSeconds, command), stdin: true);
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
            finished = true;
            // Docker launch errors and timeout/signal exits cannot prove a completed check.
            return process.ExitCode is >= 0 and < 124 ? process.ExitCode : null;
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
                await RemoveAsync(container);
            }
        }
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

    private async Task RemoveAsync(string container)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var cleanup = Create(["rm", "--force", container], stdin: false);
        var started = false;
        try
        {
            started = cleanup.Start();
            if (!started) return;
            await Task.WhenAll(cleanup.WaitForExitAsync(deadline.Token), Drain(cleanup, deadline.Token));
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or
            System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            if (started && !cleanup.HasExited)
            {
                try { cleanup.Kill(entireProcessTree: true); }
                catch (Exception failure) when (failure is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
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
