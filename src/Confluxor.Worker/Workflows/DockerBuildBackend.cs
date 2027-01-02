using System.Collections.Immutable;
using System.Diagnostics;
using System.Formats.Tar;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Confluxor.Core.Workflows;

namespace Confluxor.Worker.Workflows;

/// <summary>Trusted launcher. The workload receives one regular-file archive on stdin, and no host mounts.</summary>
public sealed class DockerBuildBackend : IEngineeringBuildBackend, IEngineeringExecutionRecovery
{
    internal const string OwnershipLabel = "org.orchestrix.build.owner";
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
    private readonly string ownershipDirectory;
    private readonly string? engineId;
    private readonly ImmutableDictionary<string, ImmutableArray<string>> commands;

    public bool ContainmentApproved { get; }

    public DockerBuildBackend(string executable, string socket, string configDirectory, string image,
        ImmutableDictionary<string, ImmutableArray<string>> commands, bool containmentApproved,
        string? ownershipDirectory = null, string? engineId = null, bool allowLocalImageId = false)
    {
        var digest = image.Split("@sha256:", StringSplitOptions.None);
        var localImageId = allowLocalImageId && image.StartsWith("sha256:", StringComparison.Ordinal) &&
            ValidDigest(image[7..]);
        var registryImage = digest is [var repository, var hash] && repository.Length != 0 &&
            char.IsAsciiLetterOrDigit(repository[0]) &&
            repository.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '/' or ':') &&
            ValidDigest(hash);
        if (!(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) ||
            !Path.IsPathFullyQualified(executable) || !Path.IsPathFullyQualified(socket) ||
            !Path.IsPathFullyQualified(configDirectory) ||
            !(registryImage || localImageId) ||
            commands.Count is < 1 or > 64 || commands.Values.Any(command => command.IsDefaultOrEmpty ||
                command.Length > 64 || !ImageExecutable(command[0]) ||
                command.Any(arg => arg is null || arg.Length > 1024 || arg.Contains('\0'))))
            throw new ArgumentException("Invalid Docker Build configuration.");

        this.executable = executable;
        this.socket = socket;
        this.configDirectory = configDirectory;
        this.image = image;
        this.commands = commands;
        this.ownershipDirectory = Path.TrimEndingDirectorySeparator(ownershipDirectory ?? Path.GetTempPath());
        this.engineId = engineId;
        if (!Path.IsPathFullyQualified(this.ownershipDirectory) || engineId is not null && !DockerBuildOwnership.ValidEngine(engineId))
            throw new ArgumentException("Invalid Docker ownership configuration.");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        ContainmentApproved = containmentApproved &&
            (!OperatingSystem.IsMacOS() || !RequiresInteractiveFileConsent(this.ownershipDirectory, home) &&
                !RequiresInteractiveFileConsent(configDirectory, home) && !RequiresInteractiveFileConsent(executable, home) &&
                !RequiresInteractiveFileConsent(socket, home)) && File.Exists(executable) && Directory.Exists(configDirectory);
    }

    // The headless macOS Worker cannot answer an interactive file-consent prompt.
    // Private profile custody stays outside these user-managed locations.
    internal static bool RequiresInteractiveFileConsent(string directory, string home)
    {
        if (!Path.IsPathFullyQualified(home)) return true;
        var relative = Path.GetRelativePath(home, Path.GetFullPath(directory));
        var parts = relative.Split(Path.DirectorySeparatorChar);
        return parts[0].Equals("Documents", StringComparison.OrdinalIgnoreCase) ||
            parts[0].Equals("Desktop", StringComparison.OrdinalIgnoreCase) ||
            parts[0].Equals("Downloads", StringComparison.OrdinalIgnoreCase) ||
            parts.Length >= 2 && parts[0].Equals("Library", StringComparison.OrdinalIgnoreCase) &&
                parts[1].Equals("Mobile Documents", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ValidDigest(string value) =>
        value.Length == 64 && value.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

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
        if (OperatingSystem.IsWindows() || !ContainmentApproved || !EngineeringBuild.Valid(job) || !SupportsChecks(job.Checks))
            return [];
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(job.Timeout);
        try
        {
            if (!await checkpoint(deadline.Token) || !await ImageHasNoVolumesAsync(deadline.Token) ||
                !await checkpoint(deadline.Token)) return [];
            var owner = await OpenOwnershipAsync(deadline.Token, job.CheckReservation as DockerCheckReservation);
            if (owner is null) return [];
            using (owner)
            {
                if (!await owner.ReconcileAsync(deadline.Token)) return [];
                var results = ImmutableArray.CreateBuilder<EngineeringCheckEvidence>();
                foreach (var name in job.Checks.Order(StringComparer.Ordinal))
                {
                    if (!await checkpoint(deadline.Token)) break;
                    var command = commands[name];
                    var operation = Operation(owner.Engine, job, name, command, legacy: false);
                    var legacyOperation = Operation(owner.Engine, job, name, command, legacy: true);
                    var exit = await owner.RunAsync(job.Run, operation, legacyOperation, async (attempt, label, ct) =>
                    {
                        var args = LaunchArguments(image, attempt, (int)job.Timeout.TotalSeconds, command);
                        return await QueryAsync([.. args.Take(5), "--label=" + OwnershipLabel + "=" + label, .. args.Skip(5)], ct);
                    }, (id, ct) => StartAsync(id, job, name, ct), checkpoint, deadline.Token);
                    results.Add(new(name, exit));
                    if (exit is null) break;
                }
                return results.ToImmutable();
            }
        }
        catch (Exception error) when (IsUnavailable(error))
        {
            return [];
        }
    }

    /// <summary>Takes the lock that covers one Build's checks on this engine. Null while another Build holds it.</summary>
    public IDisposable? TryReserveCheck()
    {
        if (OperatingSystem.IsWindows() || !ContainmentApproved) return UnlimitedCheckReservation.Instance;
        try { return DockerCheckReservation.TryAcquire(ownershipDirectory); }
        // An unusable ownership directory is not a running check. ExecuteAsync then reports it without evidence, as before.
        catch (Exception error) when (IsUnavailable(error)) { return UnlimitedCheckReservation.Instance; }
    }

    // Readiness never takes the check lock: a running check does not make the engine unavailable, and asking must not stop
    // the check of another Build from starting.
    internal async Task<bool> ReadyForBuildAsync(CancellationToken token)
    {
        if (OperatingSystem.IsWindows() || !ContainmentApproved) return false;
        try
        {
            if (await ReadEngineAsync(token) is null) return false;
            DockerCheckReservation.VerifyLock(ownershipDirectory);
            return await ImageHasNoVolumesAsync(token);
        }
        catch (Exception error) when (IsUnavailable(error))
        {
            return false;
        }
    }

    public async Task<bool> ReconcileExecutionAsync(CancellationToken token)
    {
        if (OperatingSystem.IsWindows() || !ContainmentApproved) return false;
        try
        {
            using var owner = await OpenOwnershipAsync(token);
            return owner is not null && await owner.ReconcileAsync(token);
        }
        catch (Exception error) when (IsUnavailable(error))
        {
            return false;
        }
    }

    private static bool IsUnavailable(Exception e) => e is IOException or UnauthorizedAccessException or
        OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception;

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private async Task<DockerBuildOwnership?> OpenOwnershipAsync(CancellationToken token, DockerCheckReservation? reservation = null) =>
        await ReadEngineAsync(token) is { } id ? new(ownershipDirectory, id, QueryAsync, reservation) : null;

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private async Task<string?> ReadEngineAsync(CancellationToken token)
    {
        var descriptor = await QueryAsync(["info", "--format", "{{.ID}} {{.OSType}}"], token);
        if (descriptor?.Split(' ') is not [var id, "linux"] || !DockerBuildOwnership.ValidEngine(id) ||
            engineId is not null && id != engineId) return null;
        if (OperatingSystem.IsLinux())
        {
            var security = await QueryAsync(["info", "--format", "{{range .SecurityOptions}}{{println .}}{{end}}"], token);
            if (security?.Split('\n').Contains("name=rootless", StringComparer.Ordinal) != true)
                return null;
        }
        return id;
    }

    internal string Operation(string engine, EngineeringBuildJob job, string name, ImmutableArray<string> command, bool legacy)
    {
        using var input = new MemoryStream();
        using (var writer = new BinaryWriter(input, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(legacy ? "orchestrix-docker-check-v1" : job.VerificationAttempt.HasValue
                ? "orchestrix-docker-check-v4" : job.VerificationLeaseEpoch.HasValue
                ? "orchestrix-docker-check-v3" : "orchestrix-docker-check-v2");
            writer.Write(engine);
            if (!legacy)
            {
                writer.Write(job.Workspace.ToByteArray());
                writer.Write(job.VerificationPolicyDigest ?? "");
                writer.Write(socket);
                writer.Write(configDirectory);
                writer.Write(executable);
                if (job.VerificationLeaseEpoch is { } epoch) writer.Write(epoch);
                if (job.VerificationAttempt is { } attempt) writer.Write(attempt.ToByteArray());
            }
            writer.Write(EngineeringBuild.InputDigest(job));
            writer.Write(name);
            writer.Write(image);
            foreach (var argument in command) writer.Write(argument);
        }
        return Convert.ToHexStringLower(SHA256.HashData(input.GetBuffer().AsSpan(0, (int)input.Length)));
    }

    // Keep the containment specification independently observable.
    public static ImmutableArray<string> LaunchArguments(string image, string name, int seconds,
        ImmutableArray<string> command) =>
        ["container", "create", "--name", name, "--interactive", "--pull=never", "--network=none", "--read-only",
         "--cap-drop=ALL", "--security-opt=no-new-privileges", "--user=65532:65532", "--pids-limit=64",
         "--memory=512m", "--memory-swap=512m", "--cpus=1", "--no-healthcheck", "--log-driver=none", "--restart=no",
         "--ipc=none", "--ulimit=core=0", "--env=HOME=/workspace", "--env=TMPDIR=/workspace",
         "--tmpfs=/workspace:rw,nosuid,nodev,size=64m,mode=0700,uid=65532,gid=65532", "--workdir=" + Workspace,
         "--entrypoint=/usr/bin/timeout", image, "--signal=KILL",
         seconds.ToString(CultureInfo.InvariantCulture) + "s", "/bin/sh", "-ec", Bootstrap,
         "confluxor-check", .. command];

    private async Task<int?> StartAsync(string id, EngineeringBuildJob job, string check, CancellationToken token)
    {
        using var process = Create(["container", "start", "--attach", "--interactive", id], stdin: true);
        using var outputBudget = CancellationTokenSource.CreateLinkedTokenSource(token);
        token.ThrowIfCancellationRequested();
        if (!process.Start()) throw new IOException("Docker start helper unavailable.");
        // Only the end of each stream is kept, and only for a caller that can return a failed candidate for revision.
        var output = job.FailedCheckOutput is null ? null : new OutputTail(job.FailedCheckOutputBytes);
        var errors = job.FailedCheckOutput is null ? null : new OutputTail(job.FailedCheckOutputBytes);
        var drain = Task.WhenAll(DiscardBoundedAsync(process.StandardOutput.BaseStream, outputBudget, output),
            DiscardBoundedAsync(process.StandardError.BaseStream, outputBudget, errors));
        try
        {
            await using (var input = process.StandardInput.BaseStream)
            {
                await using var archive = new TarWriter(input, TarEntryFormat.Pax, leaveOpen: true);
                foreach (var (path, bytes) in job.CandidateFiles.OrderBy(file => file.Key, StringComparer.Ordinal))
                {
                    using var content = new MemoryStream(bytes.ToArray(), writable: false);
                    await archive.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, path) { DataStream = content },
                        outputBudget.Token);
                }
            }
            await process.WaitForExitAsync(outputBudget.Token);
            int? exit = (await drain).All(complete => complete) && process.ExitCode is >= 0 and < 124 ? process.ExitCode : null;
            if (exit is > 0) job.FailedCheckOutput?.Invoke(check, output!.Text() + "\n" + errors!.Text());
            return exit;
        }
        catch (Exception error) when (IsUnavailable(error)) { return null; }
        finally
        {
            TerminateHelper(process);
            await outputBudget.CancelAsync();
            await drain;
            if (output?.Exceeded == true || errors?.Exceeded == true)
                job.FailedCheckOutput?.Invoke(check, output!.Text() + "\n" + errors!.Text() + "\n(stopped: the output limit was exceeded)");
        }
    }

    private static async Task<bool> DiscardBoundedAsync(Stream stream, CancellationTokenSource limit, OutputTail? tail = null)
    {
        var buffer = new byte[8192];
        var remaining = 1024 * 1024;
        try
        {
            int count;
            while ((count = await stream.ReadAsync(buffer.AsMemory(), limit.Token)) != 0)
            {
                remaining -= count;
                tail?.Append(buffer.AsSpan(0, count));
                if (remaining >= 0) continue;
                if (tail is not null) tail.Exceeded = true;
                await limit.CancelAsync();
                return false;
            }
            return true;
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException)
        {
            return false;
        }
    }

    private sealed class OutputTail(int limit)
    {
        private readonly List<byte> bytes = [];

        internal bool Exceeded { get; set; }

        internal void Append(ReadOnlySpan<byte> chunk)
        {
            bytes.AddRange(chunk);
            if (bytes.Count > 2 * limit) bytes.RemoveRange(0, bytes.Count - limit);
        }

        internal string Text() => Encoding.UTF8.GetString(bytes.Skip(Math.Max(0, bytes.Count - limit)).ToArray());
    }

    private async Task<bool> ImageHasNoVolumesAsync(CancellationToken token) =>
        await QueryAsync(["image", "inspect", "--format",
            "{{if .Config}}{{with index .Config \"Volumes\"}}{{len .}}{{else}}0{{end}}{{end}}", image], token) == "0";

    private async Task<string?> QueryAsync(ImmutableArray<string> arguments, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        using var process = Create(arguments, stdin: false);
        limit.Token.ThrowIfCancellationRequested();
        if (!process.Start()) return null;
        var error = DiscardBoundedAsync(process.StandardError.BaseStream, limit);
        try
        {
            var characters = new char[4096];
            var count = await process.StandardOutput.ReadBlockAsync(characters.AsMemory(), limit.Token);
            if (count == characters.Length) return null;
            await process.WaitForExitAsync(limit.Token);
            var errorComplete = await error;
            return errorComplete && process.ExitCode == 0 ? new string(characters, 0, count).TrimEnd('\r', '\n') : null;
        }
        finally
        {
            TerminateHelper(process);
            await limit.CancelAsync();
            await error;
        }
    }

    private static void TerminateHelper(Process process)
    {
        if (process.HasExited) return;
        try { process.Kill(entireProcessTree: true); }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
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

}
