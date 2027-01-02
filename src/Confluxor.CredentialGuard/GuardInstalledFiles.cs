using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Confluxor.Worker.Management;
using Microsoft.Win32.SafeHandles;

namespace Confluxor.CredentialGuard;

/// <summary>
/// Measures installed files for the proof. Every file and folder must belong to root or the guard, and nobody else may
/// be able to change them. A link is an error.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static class GuardInstalledFiles
{
    internal const string OpenFolder = "Others can change an installed folder.";
    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    /// <summary>The hash of a text with one line for each file: its hash, two spaces, its path and a newline, sorted by the path's bytes.</summary>
    internal static string Folder(string path)
    {
        using var root = Open(path);
        var names = new List<string>();
        Collect(new(path), "", names);
        if (names.Count == 0) throw new IOException("An installed program folder is empty.");
        names.Sort((first, second) => Encoding.UTF8.GetBytes(first).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(second)));
        var text = new StringBuilder();
        foreach (var name in names)
        {
            using var file = PosixPrivateStorage.OpenSourceFile(root, name);
            text.Append(Hash(file)).Append("  ").Append(name).Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    internal static string File(string path)
    {
        using var file = OpenFile(path);
        return Hash(file);
    }

    /// <summary>Opens one installed file. Only its own folder must be closed: a root-owned folder such as /tmp may be above that.</summary>
    internal static FileStream OpenFile(string path)
    {
        Open(Path.GetDirectoryName(path)!).Dispose();
        return PosixPrivateStorage.OpenDeploymentFile(path);
    }

    // The shared check accepts a root-owned sticky folder such as /tmp, where everyone may add files.
    private static SafeFileHandle Open(string path)
    {
        var folder = PosixPrivateStorage.OpenDirectory(path, requirePrivate: false);
        if ((System.IO.File.GetUnixFileMode(folder) & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) == 0) return folder;
        folder.Dispose();
        throw new IOException(OpenFolder);
    }

    private static void Collect(DirectoryInfo folder, string prefix, List<string> names)
    {
        foreach (var entry in folder.EnumerateFileSystemInfos("*", Everything))
        {
            if (entry.Name.Any(char.IsControl)) throw new IOException("An installed file has a wrong name.");
            if (entry is not DirectoryInfo child)
            {
                names.Add(prefix + entry.Name);
                continue;
            }
            Open(child.FullName).Dispose(); // Refuses a link, and an open folder also when it is empty.
            Collect(child, prefix + entry.Name + "/", names);
        }
    }

    private static string Hash(Stream file) => Convert.ToHexString(SHA256.HashData(file));
}
