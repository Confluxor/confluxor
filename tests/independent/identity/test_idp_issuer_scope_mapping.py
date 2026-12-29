"""Run the deterministic Cognito per-issuer scope mapping fixture."""
from pathlib import Path
import shutil
import subprocess
import unittest

ROOT = Path(__file__).resolve().parents[3]
PROJECT = ROOT / "tests/independent/identity-scopes/IdpIssuerScopeMappingChecks/IdpIssuerScopeMappingChecks.csproj"


class IdpScopeMapping(unittest.TestCase):
    def test_scope_mapping_contract(self):
        dotnet = shutil.which("dotnet")
        self.assertIsNotNone(dotnet, ".NET 10 SDK is required for this fixture")
        build = subprocess.run(
            [dotnet, "build", "-m:1", "--nologo", str(PROJECT)],
            cwd=ROOT, capture_output=True, text=True, timeout=180)
        self.assertEqual(0, build.returncode, build.stdout + build.stderr)
        result = subprocess.run(
            [dotnet, "run", "--no-build", "--no-restore", "--project", str(PROJECT)],
            cwd=ROOT, capture_output=True, text=True, timeout=60)
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertIn("IDP issuer scope mapping checks: 28 passed; 0 failed.", result.stdout)
        print(result.stdout.strip())


if __name__ == "__main__":
    unittest.main(verbosity=2)
