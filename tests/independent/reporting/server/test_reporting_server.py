"""Offline reporting service contracts through a real loopback listener; no inference."""
import pathlib
import shutil
import subprocess
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[4]


class ReportingServerChecks(unittest.TestCase):
    def test_reporting_server(self):
        self.assertIsNotNone(shutil.which("dotnet"))
        result = subprocess.run(["dotnet", "run", "--project", str(pathlib.Path(__file__).with_name("Server.csproj"))],
                                cwd=ROOT, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=240)
        print(result.stdout, end="")
        self.assertEqual(result.returncode, 0, result.stdout)
        self.assertRegex(result.stdout, r"T08 reporting server: [1-9][0-9]* passed, 0 failed, 0 skipped\.")


if __name__ == "__main__":
    unittest.main()
