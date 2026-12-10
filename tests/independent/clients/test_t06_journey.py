"""CLI plus portal-contract HTTP journey against real API handlers and synthetic providers."""
from pathlib import Path
import subprocess
import tempfile
import unittest
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[3]


class JourneyChecks(unittest.TestCase):
    def test_shared_api_journey(self):
        with tempfile.TemporaryDirectory(prefix="orchestrix-journey-project-") as temporary:
            folder = Path(temporary).resolve()
            (folder / "Program.cs").write_text(Path(__file__).with_name("T06JourneyChecks.cs").read_text())
            include = ["tests/Orchestrix.Workflows.Tests/WorkflowFixtures.cs",
                       "tests/independent/clients/ReceiptRecoveryJourney.cs",
                       "tests/independent/clients/T06WorkspaceProjection.cs"]
            projects = ["src/Orchestrix.Worker/Orchestrix.Worker.csproj", "tools/OrchestrixCli/OrchestrixCli.csproj"]
            items = ''.join(f'<Compile Include="{escape(str(ROOT / item))}" />' for item in include)
            items += ''.join(f'<ProjectReference Include="{escape(str(ROOT / item))}" />' for item in projects)
            (folder / "Journey.csproj").write_text(f'''<Project Sdk="Microsoft.NET.Sdk.Web">
<PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup>
<ItemGroup>{items}</ItemGroup></Project>''')
            built = subprocess.run(["dotnet", "build", str(folder / "Journey.csproj"), "-m:1",
                                    "--disable-build-servers", "-p:UseSharedCompilation=false",
                                    "-p:NuGetAudit=true", "-p:NuGetAuditMode=all"],
                                   cwd=ROOT, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=240)
            self.assertEqual(0, built.returncode, built.stdout)
            result = subprocess.run(["dotnet", str(folder / "bin/Debug/net10.0/Journey.dll")],
                                    cwd=ROOT, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=240)
            print(result.stdout, end="")
            self.assertEqual(0, result.returncode, result.stdout)
            self.assertIn("PASS interrupted publication claim", result.stdout)
            self.assertIn("PASS direct publication recovery before and after receipt commit.", result.stdout)
            self.assertIn("PASS receipt recovery API and CLI", result.stdout)
            self.assertIn("T06 journey checks: 37 passed, 0 failed, 0 skipped.", result.stdout)


if __name__ == "__main__":
    unittest.main(verbosity=2)
