using System.ComponentModel;
using System.Diagnostics;
using System.Formats.Tar;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

namespace Orchestrix.Worker.Workflows;

public sealed record WindowsIsolatedBuildSettings(string Host, string LocalAddress, int Port, string User, string OpenSshExecutable,
    string OpenSshSha256, string IdentityFile, string KnownHostsFile, string KnownHostsSha256, string ApprovedGuestPolicySha256,
    string TransportPolicy, string? EvidenceDirectory = null);

/// <summary>Runs the supplemental executable check in a separately provisioned Hyper-V Linux guest.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsIsolatedBuildVerifier : IEngineeringExecutableCheck
{
    private readonly WindowsIsolatedBuildSettings settings;
    private const string Ready = "orchestrix-check-v1 ready\n";
    private const long MaximumArchive = 20L * 1024 * 1024;

    internal WindowsIsolatedBuildVerifier(WindowsIsolatedBuildSettings settings)
    {
        if ((settings.TransportPolicy, settings.EvidenceDirectory) is not (("classical", null) or ("hybrid-required", not null)))
            throw new InvalidOperationException("Invalid executable Build transport policy.");
        if (settings.EvidenceDirectory is { } evidenceDirectory)
        {
            WindowsManagementStorage.RequireCanonicalPath(evidenceDirectory);
            if (evidenceDirectory.Any(c => char.IsControl(c) || c is '%' or '$'))
                throw new InvalidOperationException("The SSH evidence directory must use a literal name.");
        }
        if (!PrivateIpv4(settings.Host) || !PrivateIpv4(settings.LocalAddress) || settings.Host == settings.LocalAddress ||
            settings.Port is < 1 or > 65535 ||
            settings.User is not { Length: > 0 and <= 32 } || !char.IsAsciiLetterLower(settings.User[0]) ||
            !settings.User.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_') ||
            !IsSha256(settings.OpenSshSha256) || !IsSha256(settings.KnownHostsSha256) || !IsSha256(settings.ApprovedGuestPolicySha256) ||
            new[] { settings.OpenSshExecutable, settings.IdentityFile, settings.KnownHostsFile }
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != 3)
            throw new InvalidOperationException("Invalid Windows executable Build profile.");
        foreach (var path in new[] { settings.OpenSshExecutable, settings.IdentityFile, settings.KnownHostsFile })
        {
            WindowsManagementStorage.RequireCanonicalPath(path);
            if (path.Any(c => char.IsControl(c) || c is '%' or '$'))
                throw new InvalidOperationException("The SSH paths must use literal names.");
        }

        this.settings = settings;
        var binding = FormattableString.Invariant(
            $"orchestrix-windows-guest-check-v1\n{settings.Host}\n{settings.LocalAddress}\n{settings.Port}\n{settings.User}\n{settings.OpenSshSha256}\n{settings.KnownHostsSha256}\n{settings.ApprovedGuestPolicySha256}");
        if (settings.TransportPolicy == "hybrid-required")
            binding += "\nhybrid-required\n" + OpenSshHybridEvidence.Group;
        PolicyDigest = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(binding)));
    }

    public string PolicyDigest { get; }

    public async Task<bool> ReadyAsync(CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        return await ExchangeAsync("probe", null, null, deadline.Token) == Ready;
    }

    public async Task<int?> ExecuteAsync(EngineeringBuildJob job, Func<CancellationToken, Task<bool>> checkpoint,
        CancellationToken cancellationToken)
    {
        if (!EngineeringBuild.Valid(job))
            return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(job.Timeout);
        var token = deadline.Token;
        var operation = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(
            "orchestrix-guest-check-v2\n" + PolicyDigest + "\n" + EngineeringBuild.InputDigest(job))));
        var command = FormattableString.Invariant($"check {job.Run:N} {(int)job.Timeout.TotalSeconds} {operation}");
        return await ExchangeAsync(command, job, checkpoint, token) switch
        {
            "orchestrix-check-v1 passed\n" => 0,
            "orchestrix-check-v1 failed\n" => 1,
            _ => null
        };
    }

    private async Task<string?> ExchangeAsync(string operation, EngineeringBuildJob? job,
        Func<CancellationToken, Task<bool>>? checkpoint, CancellationToken token)
    {
        string? evidencePath = null;
        try
        {
            if (!HasDirectInterface())
                return null;
            var toolDirectory = Path.GetDirectoryName(settings.OpenSshExecutable)!;
            using var toolAuthority = WindowsManagementStorage.HoldPrivateDirectory(toolDirectory);
            WindowsManagementStorage.VerifyPrivateTree(toolDirectory, token);
            using var executable = WindowsManagementStorage.OpenPrivateFile(settings.OpenSshExecutable);
            using var key = WindowsManagementStorage.OpenPrivateFile(settings.IdentityFile);
            using var hostKey = WindowsManagementStorage.OpenPrivateFile(settings.KnownHostsFile);
            if (executable.Length is <= 0 or > (32 * 1024 * 1024) || key.Length is <= 0 or > 16384 ||
                hostKey.Length is <= 0 or > 4096 ||
                !IsNativeExecutable(executable) || Convert.ToHexStringLower(SHA256.HashData(executable)) != settings.OpenSshSha256 ||
                !HasExactHostPin(hostKey))
                return null;

            var start = new ProcessStartInfo(settings.OpenSshExecutable)
            {
                WorkingDirectory = toolDirectory
            };
            start.Environment.Clear();
            start.Environment["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            start.Environment["PATH"] = toolDirectory + ";" + Environment.SystemDirectory;
            using var evidenceDirectory = settings.EvidenceDirectory is { } directory
                ? WindowsManagementStorage.HoldPrivateDirectory(directory) : null;
            if (settings.EvidenceDirectory is { } privateEvidence)
            {
                var path = Path.Combine(privateEvidence, Guid.NewGuid().ToString("N") + ".ssh-evidence");
                WindowsManagementStorage.CreatePrivateFile(path).Dispose();
                evidencePath = path;
                foreach (var option in new[] { "-v", "-E", path, "-o", "KexAlgorithms=" + OpenSshHybridEvidence.Group,
                    "-o", "ControlMaster=no", "-o", "ControlPath=none", "-o", "ForwardAgent=no" })
                    start.ArgumentList.Add(option);
            }
            foreach (var argument in new[]
            {
                "-F", "none", "-T", "-b", settings.LocalAddress, "-o", "BatchMode=yes", "-o", "IdentitiesOnly=yes", "-o", "IdentityAgent=none",
                "-o", "StrictHostKeyChecking=yes", "-o", "GlobalKnownHostsFile=none", "-o",
                "UserKnownHostsFile=\"" + settings.KnownHostsFile.Replace('\\', '/') + "\"", "-o", "UpdateHostKeys=no", "-o", "CheckHostIP=no",
                "-o", "CanonicalizeHostname=no", "-o", "ClearAllForwardings=yes", "-o",
                "PreferredAuthentications=publickey", "-o", "HostKeyAlgorithms=ssh-ed25519", "-o",
                "ConnectTimeout=5", "-o", "ServerAliveInterval=3", "-o", "ServerAliveCountMax=2",
                "-i", settings.IdentityFile, "-p", settings.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "-l", settings.User, settings.Host, settings.ApprovedGuestPolicySha256 + " " + operation
            })
                start.ArgumentList.Add(argument);
            if (checkpoint is not null && !await checkpoint(token))
                return null;
            token.ThrowIfCancellationRequested();
            using var process = WindowsTrustedProcess.Start(start);
            using var stop = token.Register(process.Stop);
            var output = ReadResultAsync(process.Output, process.Stop, token);
            var error = ReadResultAsync(process.Error, process.Stop, token);
            await using (var input = process.Input)
            {
                if (evidencePath is not null && job is not null)
                {
                    using var proofDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    proofDeadline.CancelAfter(TimeSpan.FromSeconds(8));
                    while (true)
                    {
                        var evidence = ReadEvidence(evidencePath);
                        if (evidence is OpenSshHybridEvidence.Result.Refused || process.Completion.IsCompleted)
                            return null;
                        if (evidence == OpenSshHybridEvidence.Result.Verified) break;
                        await Task.Delay(25, proofDeadline.Token);
                    }
                }
                if (job is not null)
                {
                    await using var payload = new MemoryStream();
                    await using (var archive = new TarWriter(payload, TarEntryFormat.Pax, leaveOpen: true))
                        foreach (var (name, bytes) in job.CandidateFiles.OrderBy(file => file.Key, StringComparer.Ordinal))
                        {
                            using var content = new MemoryStream(bytes.ToArray(), writable: false);
                            await archive.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = content }, token);
                            if (payload.Length > MaximumArchive)
                                return null;
                        }
                    if (payload.Length is < 1024 or > MaximumArchive || checkpoint is null || !await checkpoint(token))
                        return null;
                    var length = Encoding.ASCII.GetBytes(FormattableString.Invariant($"{payload.Length}\n"));
                    await input.WriteAsync(length, token);
                    payload.Position = 0;
                    await payload.CopyToAsync(input, token);
                    // EOF alone does not authorize the guest to start a workload. Recheck the
                    // durable lease and shutdown fence after the potentially slow data transfer.
                    if (!await checkpoint(token))
                        return null;
                    await input.WriteAsync("launch\n"u8.ToArray(), token);
                }
            }

            var exit = await process.Completion.WaitAsync(token);
            if (evidencePath is not null && ReadEvidence(evidencePath) != OpenSshHybridEvidence.Result.Verified)
                return null;
            return await error is not null && exit == 0 ? await output : null;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or
            UnauthorizedAccessException or Win32Exception or OperationCanceledException)
        {
            return null;
        }
        finally
        {
            if (evidencePath is not null)
            {
                try { File.Delete(evidencePath); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static OpenSshHybridEvidence.Result ReadEvidence(string file)
    {
        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        WindowsManagementStorage.VerifyFile(input);
        var bytes = new byte[128 * 1024];
        var count = input.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        return count == bytes.Length ? OpenSshHybridEvidence.Result.Refused :
            OpenSshHybridEvidence.Read(Encoding.ASCII.GetString(bytes, 0, count));
    }

    private static async Task<string?> ReadResultAsync(Stream stream, Action stop, CancellationToken token)
    {
        var bytes = new byte[256];
        try
        {
            var count = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, token);
            if (count < bytes.Length)
                return Encoding.ASCII.GetString(bytes, 0, count);
            stop();
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException) { }
        return null;
    }

    private bool HasExactHostPin(Stream input)
    {
        if (Convert.ToHexStringLower(SHA256.HashData(input)) != settings.KnownHostsSha256)
            return false;
        input.Position = 0;
        using var reader = new StreamReader(input, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var expected = settings.Port == 22 ? settings.Host : FormattableString.Invariant($"[{settings.Host}]:{settings.Port}");
        var line = reader.ReadLine()?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (line is not [var host, "ssh-ed25519", var key] || host != expected || reader.ReadLine() is not null)
            return false;
        Span<byte> keyBytes = stackalloc byte[51];
        return Convert.TryFromBase64String(key, keyBytes, out var count) && count == keyBytes.Length &&
            keyBytes[..19].SequenceEqual("\0\0\0\x0bssh-ed25519\0\0\0\x20"u8);
    }

    private bool HasDirectInterface()
    {
        var local = IPAddress.Parse(settings.LocalAddress);
        var guest = IPAddress.Parse(settings.Host);
        var localBits = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(local.GetAddressBytes());
        var guestBits = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(guest.GetAddressBytes());
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
            .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
            .Count(address => address.Address.Equals(local) && address.PrefixLength is >= 24 and <= 30 &&
                (localBits ^ guestBits) >> (32 - address.PrefixLength) == 0) == 1;
    }

    private static bool IsNativeExecutable(Stream executable)
    {
        var architecture = RuntimeInformation.OSArchitecture;
        var machine = architecture switch { Architecture.X64 => 0x8664, Architecture.Arm64 => 0xaa64, _ => 0 };
        if (machine == 0 || RuntimeInformation.ProcessArchitecture != architecture || executable.Length < 64)
            return false;
        using var reader = new BinaryReader(executable, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt16() != 0x5a4d)
            return false;
        executable.Position = 60;
        var offset = reader.ReadUInt32();
        if (offset < 64 || offset > executable.Length - 6)
            return false;
        executable.Position = offset;
        var native = reader.ReadUInt32() == 0x4550 && reader.ReadUInt16() == machine;
        executable.Position = 0;
        return native;
    }

    private static bool IsSha256(string? value) => value is { Length: 64 } &&
        value.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    private static bool PrivateIpv4(string? host) => IPAddress.TryParse(host, out var address) &&
        address.AddressFamily == AddressFamily.InterNetwork && address.ToString() == host &&
        address.GetAddressBytes() is [10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _];
}
