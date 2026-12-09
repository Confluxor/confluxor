using System.Text;

namespace Orchestrix.Worker.Management;

internal static class PostgreSqlLoginEpoch
{
    // This public reference names a provisioned credential version, never a digest of its password.
    internal static string ReadVersion(Stream approved, string database, string role)
    {
        using var reader = new StreamReader(approved, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
        var fields = reader.ReadToEnd().Split('\n');
        if (fields.Length != 5 || fields[0] != "orchestrix-postgres-login-v1" || fields[1] != database ||
            fields[2] != role || fields[4].Length != 0 || fields[3].Length != 32 ||
            !fields[3].All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
            throw new InvalidOperationException("The approved PostgreSQL login version does not match this runtime.");
        return fields[3];
    }
}
