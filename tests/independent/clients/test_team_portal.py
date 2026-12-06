"""Independent shipped portal script contract checks; no issuer/network access."""
import pathlib
import shutil
import subprocess
import unittest
import tempfile
from xml.sax.saxutils import escape


class TeamPortalChecks(unittest.TestCase):
    def test_public_registration_contract(self):
        root = pathlib.Path(__file__).resolve().parents[3]
        with tempfile.TemporaryDirectory(prefix="orchestrix-portal-") as directory:
            project = pathlib.Path(directory) / "Check.csproj"
            project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>'
                               '<OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>'
                               '<ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>'
                               '<JsonSerializerIsReflectionEnabledByDefault>false</JsonSerializerIsReflectionEnabledByDefault>'
                               '</PropertyGroup><ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App" />'
                               f'<Compile Include="{escape(str(root / "src/Orchestrix.Worker/Management/TeamPortal.cs"))}" />'
                               f'<Compile Include="{escape(str(root / "tests/independent/clients/TeamPortalRegistrationChecks.cs"))}" />'
                               '</ItemGroup></Project>')
            result = subprocess.run(["dotnet", "run", "--project", str(project), "-p:BuildInParallel=false"],
                                    cwd=root, capture_output=True, text=True, timeout=120)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            self.assertIn("11 portal registration checks passed", result.stdout)
            print(result.stdout.strip())

    def test_shipped_script_contract(self):
        root = pathlib.Path(__file__).resolve().parents[3]
        node = shutil.which("node")
        self.assertIsNotNone(node, "Node.js is required for the independent portal contract check")
        result = subprocess.run([node, str(root / "tests/independent/clients/team_portal_checks.cjs")],
                                cwd=root, capture_output=True, text=True, timeout=30)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("29 portal contract checks passed", result.stdout)
        print(result.stdout.strip())


if __name__ == "__main__":
    unittest.main()
