using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Confluxor.Worker.Inference;
using Microsoft.Win32.SafeHandles;

namespace Confluxor.CertificateLists;

internal sealed class StoredCertificateLists(string folder)
{
    private const UnixFileMode PublicRead = UnixFileMode.UserRead | UnixFileMode.UserWrite |
        UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private readonly string directory = Validate(folder);

    private static string Validate(string path)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (!Path.IsPathFullyQualified(path)) throw new IOException("An absolute folder path is required.");
        var info = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
        if (info.LinkTarget != null || !info.Exists ||
            (File.GetUnixFileMode(info.FullName) & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
            throw new IOException("Missing or unsafe certificate list folder.");
        return info.FullName;
    }

    private string Location(Uri address)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(address.AbsoluteUri));
        return Path.Combine(Validate(directory), Convert.ToHexStringLower(hash) + ".crl");
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int OpenReadOnly([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    internal byte[] Read(Uri address, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var path = Location(address);
        try
        {
            if (new FileInfo(path).LinkTarget != null) throw new IOException("Linked certificate list.");
            // Atomic replacement keeps this descriptor stable even if another reader holds flock.
            const int readOnly = 0;
            var closeOnExec = OperatingSystem.IsMacOS() ? 0x1000000 :
                OperatingSystem.IsLinux() ? 0x80000 : throw new PlatformNotSupportedException();
            var descriptor = OpenReadOnly(path, readOnly | closeOnExec);
            if (descriptor < 0) throw new IOException($"Cannot open certificate list (errno {Marshal.GetLastPInvokeError()}).");
            using var handle = new SafeFileHandle(descriptor, ownsHandle: true);
            using var file = new FileStream(handle, FileAccess.Read);
            var length = file.Length;
            if (length is <= 0 or > IssuerRevocationLists.MaximumBytes) throw new IOException("Invalid certificate list size.");
            var bytes = new byte[length];
            file.ReadExactly(bytes);
            if (file.ReadByte() != -1) throw new IOException("Certificate list grew while reading.");
            token.ThrowIfCancellationRequested();
            return bytes;
        }
        catch (UnauthorizedAccessException error) { throw new IOException("Cannot read certificate list.", error); }
    }

    internal void Save(Uri address, byte[] bytes, CancellationToken token)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        token.ThrowIfCancellationRequested();
        var path = Location(address);
        var temporary = path + ".new";
        File.Delete(temporary);
        using var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            file.Write(bytes);
            File.SetUnixFileMode(file.SafeFileHandle, PublicRead);
            file.Flush(flushToDisk: true);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }
}
