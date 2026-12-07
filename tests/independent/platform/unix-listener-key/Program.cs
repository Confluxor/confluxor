using System.Text;
using Orchestrix.Persistence.PostgreSql;

if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS() ||
    args is not [var parent] || !Path.IsPathFullyQualified(parent))
    return 2;

const UnixFileMode privateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
const UnixFileMode privateDirectory = privateFile | UnixFileMode.UserExecute;
var root = Path.Combine(parent, "v06-listener-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root, privateDirectory);
try
{
    var key = Path.Combine(root, "listener-key.pem");
    var pem = Encoding.UTF8.GetBytes("-----BEGIN PRIVATE KEY-----\nV06 fixture\n-----END PRIVATE KEY-----\n");
    File.WriteAllBytes(key, pem);
    File.SetUnixFileMode(key, privateFile);
    var buffer = new byte[65537];
    if (PostgreSqlMountedCredential.ReadListenerKey(key, buffer) != pem.Length ||
        !buffer.AsSpan(0, pem.Length).SequenceEqual(pem)) return 1;

    var link = Path.Combine(root, "redirected.pem");
    File.CreateSymbolicLink(link, key);
    Reject(link);
    var alias = Path.Combine(root, "alias");
    Directory.CreateSymbolicLink(alias, root);
    Reject(Path.Combine(alias, "listener-key.pem"));
    File.SetUnixFileMode(root, privateDirectory | UnixFileMode.GroupWrite);
    Reject(key);
    File.SetUnixFileMode(root, privateDirectory);
    File.SetUnixFileMode(key, privateFile | UnixFileMode.OtherRead);
    Reject(key);
    File.SetUnixFileMode(key, privateFile);
    File.WriteAllBytes(key, new byte[65537]);
    Reject(key);
    Console.WriteLine("Unix listener key checks: 6 passed, 0 failed, 0 skipped.");
    return 0;

    void Reject(string path)
    {
        try { PostgreSqlMountedCredential.ReadListenerKey(path, buffer); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Unverified listener key was accepted.");
    }
}
finally
{
    Directory.Delete(root, true);
}
