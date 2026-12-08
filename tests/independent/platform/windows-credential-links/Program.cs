using System.Reflection;
using System.Runtime.InteropServices;
using Orchestrix.Worker.Management;

if (!OperatingSystem.IsWindows() || args is not [var parent] || !Path.IsPathFullyQualified(parent))
{
    Console.Error.WriteLine("A private native NTFS verification directory is required.");
    return 2;
}

var storage = typeof(ManagementHost).Assembly.GetType("Orchestrix.Worker.Management.WindowsManagementStorage", true)!;
const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
storage.GetMethod("VerifyDirectory", flags)!.Invoke(null, [new DirectoryInfo(parent)]);
var read = storage.GetMethod("LoadDatabasePassword", flags)!.CreateDelegate<Func<string, bool, string>>();
var root = Directory.CreateDirectory(Path.Combine(parent, "v06-credential-links-" + Guid.NewGuid().ToString("N")));
var path = Path.Combine(root.FullName, "test-runtime");
var link = Path.Combine(root.FullName, "other-link");
try
{
    File.WriteAllText(path, "disposable-fixture");
    if (read(root.FullName, true) != "disposable-fixture") return 1;
    if (!Native.CreateHardLink(link, path, IntPtr.Zero))
        throw new InvalidOperationException($"Could not stage the NTFS hard-link fixture ({Marshal.GetLastWin32Error()}).");
    try
    {
        _ = read(root.FullName, true);
        return 1;
    }
    catch (InvalidOperationException) { }
    File.Delete(link);
    if (read(root.FullName, true) != "disposable-fixture") return 1;
    Console.WriteLine("Windows credential link checks: 3 passed, 0 failed, 0 skipped.");
    return 0;
}
finally
{
    File.Delete(link);
    File.Delete(path);
    root.Delete();
}

internal static class Native
{
    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CreateHardLink(string link, string existing, IntPtr reserved);
}
