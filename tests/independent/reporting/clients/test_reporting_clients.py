"""T08 optional-client checks using synthetic API transports only."""
from pathlib import Path
import subprocess
import shutil
import unittest

ROOT = Path(__file__).resolve().parents[4]


class ReportingClientChecks(unittest.TestCase):
    def test_portal_contract(self):
        node = shutil.which("node")
        self.assertIsNotNone(node)
        result = subprocess.run([node, str(ROOT / "tests/independent/reporting/clients/reporting_portal_checks.cjs")],
                                cwd=ROOT, capture_output=True, text=True, timeout=30)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("Reporting portal checks: 11 passed, 0 failed.", result.stdout)
        print(result.stdout.strip())

    def test_cli(self):
        result = subprocess.run(["dotnet", "run", "--project", str(ROOT / "tests/independent/reporting/clients/ReportingCliChecks.csproj")],
                                cwd=ROOT, capture_output=True, text=True, timeout=180)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("Reporting CLI checks: 22 passed, 0 failed.", result.stdout)
        print(result.stdout.strip())


if __name__ == "__main__":
    unittest.main()
