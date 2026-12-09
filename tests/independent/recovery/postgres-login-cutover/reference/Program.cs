using System.Text;
using Orchestrix.Worker.Management;

var version = new string('a', 32);
var reference = $"orchestrix-postgres-login-v1\norchestrix_test\norchestrix_test\n{version}\n";
string Read(string value)
{
    using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(value));
    return PostgreSqlLoginEpoch.ReadVersion(bytes, "orchestrix_test", "orchestrix_test");
}

if (Read(reference) != version) throw new InvalidOperationException("Unrecognised approved public version.");
var cases = 1;
foreach (var rejected in new[] {
    reference.Replace("-v1", "-v2"), reference.Replace("orchestrix_test\n", "orchestrix\n"),
    reference.Replace(version, "../sibling"), reference.Replace(version, version.ToUpperInvariant()),
    reference.TrimEnd(), "\uFEFF" + reference, reference + "extra\n", reference.Replace("\n", "\r\n") })
{
    try { Read(rejected); }
    catch (InvalidOperationException) { cases++; continue; }
    throw new InvalidOperationException("Accepted invalid public login reference.");
}
Console.WriteLine($"Public PostgreSQL login reference: {cases} passed, 0 failed, 0 skipped.");
