"""Offline T06 shared API contracts through a real zero-body-default Kestrel listener."""
import pathlib
import shutil
import subprocess
import tempfile
import unittest
from xml.sax.saxutils import escape

ROOT = pathlib.Path(__file__).resolve().parents[3]


class WorkspaceClientContracts(unittest.TestCase):
    def test_server_contracts(self):
        self.run_fixture("T06ServerChecks.cs", "T06 server checks: 68 passed, 0 failed, 0 skipped.")

    def test_workspace_membership_lifecycle(self):
        self.run_fixture("MembershipLifecycleChecks.cs", "PASS 21 direct workspace membership requests")

    def run_fixture(self, source, expected):
        self.assertIsNotNone(shutil.which("dotnet"))
        with tempfile.TemporaryDirectory(prefix="orchestrix-t06-server-") as temporary:
            folder = pathlib.Path(temporary).resolve()
            (folder / "Program.cs").write_text((pathlib.Path(__file__).with_name(source)).read_text())
            worker = escape(str(ROOT / "src/Orchestrix.Worker/Orchestrix.Worker.csproj"))
            cli = escape(str(ROOT / "tools/OrchestrixCli/OrchestrixCli.csproj"))
            projection = escape(str(pathlib.Path(__file__).with_name("T06WorkspaceProjection.cs")))
            helpers = f'<Compile Include="{projection}" />' if source == "T06ServerChecks.cs" else ""
            (folder / "Server.csproj").write_text(f'''<Project Sdk="Microsoft.NET.Sdk.Web">
<PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
<ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup>
<ItemGroup><ProjectReference Include="{worker}" /><ProjectReference Include="{cli}" />{helpers}</ItemGroup></Project>''')
            result = subprocess.run(["dotnet", "run", "--project", str(folder / "Server.csproj")],
                                    cwd=ROOT, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=240)
            print(result.stdout, end="")
            self.assertEqual(result.returncode, 0, result.stdout)
            self.assertIn(expected, result.stdout)


if __name__ == "__main__":
    unittest.main()
