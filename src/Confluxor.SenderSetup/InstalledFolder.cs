using System.Runtime.Versioning;
using Confluxor.Worker.Management;

namespace Confluxor.SenderSetup;

/// <summary>Reads and writes files that only the administrator can change. Every mode is set, whatever the caller's umask is.</summary>
[UnsupportedOSPlatform("windows")]
internal static class InstalledFolder
{
    internal const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    internal const UnixFileMode Open = Private | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
    internal const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode Readable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    /// <summary>Called before each change of a file or folder, and in the middle of a change that has two parts. Only the offline
    /// checks set it, to stop the setup there.</summary>
    internal static Action? Changing { get; set; }

    internal static void Create(string path, UnixFileMode mode)
    {
        Changing?.Invoke();
        if (Exists(path)) throw new IOException("A folder of the setup already exists.");
        Directory.CreateDirectory(path, mode);
        Changing?.Invoke();
        File.SetUnixFileMode(path, mode);
    }

    internal static void Write(string path, ReadOnlySpan<byte> contents, UnixFileMode mode = Readable)
    {
        using var file = New(path);
        file.Write(contents);
        Finish(file, mode);
    }

    /// <summary>Also true for a link that leads nowhere.</summary>
    internal static bool Exists(string path) => File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null;

    /// <summary>Refuses a folder when anyone except the installer could change it or one above it.</summary>
    internal static void Check(string path, uint installer)
    {
        using var folder = PosixPrivateStorage.OpenInstallerFolder(path, out var chain);
        if (!PosixPrivateStorage.InstallerChain(chain, installer)) throw new IOException("Others can change an installed folder.");
    }

    /// <summary>Copies a whole folder, or only checks it without a target. A link, a special file, or an entry that others
    /// can change is an error.</summary>
    internal static void Copy(string from, string? to, uint installer)
    {
        Check(from, installer);
        if (to is not null) Create(to, Open);
        using var source = PosixPrivateStorage.OpenInstallerFolder(from, out _);
        foreach (var entry in new DirectoryInfo(from).EnumerateFileSystemInfos("*", Everything))
        {
            var target = to is null ? null : Path.Combine(to, entry.Name);
            if (entry is DirectoryInfo)
            {
                Copy(entry.FullName, target, installer);
                continue;
            }
            using var file = PosixPrivateStorage.OpenSourceFile(source, entry.Name);
            if (target is null) continue;
            using var copy = New(target);
            file.CopyTo(copy);
            Finish(copy, (File.GetUnixFileMode(file.SafeFileHandle) & UnixFileMode.UserExecute) != 0 ? Open : Readable);
        }
    }

    internal static bool Runs(string path) => File.Exists(path) && (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != 0;

    /// <summary>Puts a renamed file on the disk. macOS empties the drive's own cache only for the last call.</summary>
    internal static void Sync(string file)
    {
        using var folder = PosixPrivateStorage.OpenInstallerFolder(Path.GetDirectoryName(file)!, out _);
        PosixPrivateStorage.Sync(folder);
        using var renamed = new FileStream(file, FileMode.Open, FileAccess.ReadWrite);
        renamed.Flush(flushToDisk: true);
    }

    internal static void Delete(string file)
    {
        Changing?.Invoke();
        File.Delete(file);
    }

    internal static void Move(string from, string to)
    {
        Changing?.Invoke();
        Directory.Move(from, to);
    }

    /// <summary>Removes links, and never follows them.</summary>
    internal static void DeleteFolder(string folder)
    {
        Changing?.Invoke();
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    private static FileStream New(string path)
    {
        Changing?.Invoke();
        var file = new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = PrivateFile });
        try { Changing?.Invoke(); }
        catch { file.Dispose(); throw; }
        return file;
    }

    private static void Finish(FileStream file, UnixFileMode mode)
    {
        File.SetUnixFileMode(file.SafeFileHandle, mode);
        file.Flush(flushToDisk: true);
    }
}
