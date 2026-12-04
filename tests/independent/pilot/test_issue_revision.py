"""Source revision compatibility: isolated historical oracle, reflection-disabled production."""
import pathlib
import subprocess
import tempfile
import unittest
from xml.sax.saxutils import escape

ROOT = pathlib.Path(__file__).resolve().parents[3]
SOURCE = r'''
using System.Collections.Immutable;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.WorkSources;
var issue = new SourceIssue("7", "42", "https://example.invalid/42",
    new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), new(2026, 2, 3, 4, 5, 6, TimeSpan.FromHours(2)),
    "", "quote\" <>&+' é 😀\n\t", null, "open", ["9", "2"]);
if (args[0] == "reference") {
    // Test-only historical oracle; never used by production or normal verification.
    var options = new JsonSerializerOptions { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
    File.WriteAllBytes(args[1], JsonSerializer.SerializeToUtf8Bytes(issue, options));
    return;
}
if (JsonSerializer.IsReflectionEnabledByDefault) throw new Exception("Reflection enabled");
var expected = File.ReadAllBytes(args[1]);
var contextType = typeof(HttpIssueSource).Assembly.GetType("Orchestrix.Worker.WorkSources.IssueSourceJsonContext")!;
var context = (JsonSerializerContext)contextType.GetProperty("Default")!.GetValue(null)!;
var actual = JsonSerializer.SerializeToUtf8Bytes(issue, context.GetTypeInfo(typeof(SourceIssue))!);
if (!actual.SequenceEqual(expected)) throw new Exception("Historical JSON bytes changed");
var hash = Convert.ToHexStringLower(SHA256.HashData(expected));
if (hash != "8ec5ebd754594c3b66a9418dceca2cd8505f1a4337242b2117a4b5115c00f4dd") throw new Exception("Historical oracle vector changed");
if (Probe.Seal(issue).Revision != hash) throw new Exception("Historical revision changed");
Console.WriteLine("Historical source SHA256: " + hash);
Console.WriteLine("Tests passed: 3; failed: 0; skipped: 0");
sealed class Probe() : HttpIssueSource(new HttpClient(), new AuthenticationHeaderValue("Bearer", "synthetic"), TimeProvider.System) {
    public static SourceIssue Seal(SourceIssue value) => Version(value);
    protected override Task<WorkSourcePage> ReadAsync(string? cursor, DateTimeOffset? since, CancellationToken token) => throw new NotSupportedException();
}
'''

class IssueRevisionCompatibility(unittest.TestCase):
    def test_historical_source_revision(self):
        with tempfile.TemporaryDirectory(prefix="orchestrix-source-revision-") as folder:
            path = pathlib.Path(folder).resolve()
            (path / "Program.cs").write_text(SOURCE)
            worker = escape(str(ROOT / "src/Orchestrix.Worker/Orchestrix.Worker.csproj"))
            project = path / "Revision.csproj"
            project.write_text(f'''<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
<OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
<ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
<JsonSerializerIsReflectionEnabledByDefault>false</JsonSerializerIsReflectionEnabledByDefault>
</PropertyGroup><ItemGroup><ProjectReference Include="{worker}"/></ItemGroup></Project>''')
            vector = path / "historical.json"
            for mode in ("reference", "verify"):
                result = subprocess.run(["dotnet", "run", "--project", str(project), "--", mode, str(vector)],
                                        cwd=ROOT, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=180)
                print(result.stdout, end="")
                self.assertEqual(result.returncode, 0, result.stdout)
            self.assertIn("Tests passed: 3; failed: 0; skipped: 0", result.stdout)

if __name__ == "__main__":
    unittest.main()
