using System.Text;
using Confluxor.Worker.Management;

var version = new string('a', 32);
var reference = $"orchestrix-postgres-login-v1\nconfluxor_test\nconfluxor_test\n{version}\n";
string Read(string value)
{
    using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(value));
    return PostgreSqlLoginEpoch.ReadVersion(bytes, "confluxor_test", "confluxor_test");
}

if (Read(reference) != version) throw new InvalidOperationException("Unrecognised approved public version.");
void Reject(string rejected)
{
    try { Read(rejected); }
    catch (InvalidOperationException) { return; }
    throw new InvalidOperationException("Accepted invalid public login reference.");
}

Reject(reference.Replace("\nconfluxor_test\nconfluxor_test\n", "\nforeign_database\nconfluxor_test\n"));
Reject(reference.Replace("\nconfluxor_test\nconfluxor_test\n", "\nconfluxor_test\nforeign_role\n"));
var cases = 2; // Valid reference and the independently checked database/role mismatch category.
foreach (var rejected in new[] {
    reference.Replace("-v1", "-v2"), reference.Replace(version, "../sibling"),
    reference.Replace(version, version.ToUpperInvariant()), reference.TrimEnd(),
    "\uFEFF" + reference, reference + "extra\n", reference.Replace("\n", "\r\n") })
{
    Reject(rejected);
    cases++;
}
Console.WriteLine($"Public PostgreSQL login reference: {cases} passed, 0 failed, 0 skipped.");
