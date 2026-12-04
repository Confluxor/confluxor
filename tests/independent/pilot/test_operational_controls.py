"""Offline stop controls preserve existing admission, dispatch, claims and accounting contracts."""
from pathlib import Path
import subprocess
import sys
import unittest

ROOT = Path(__file__).resolve().parents[3]


class OperationalControls(unittest.TestCase):
    def run_checks(self, project, expected):
        result = subprocess.run(["dotnet", "run", "--project", str((Path(__file__).parent / project))],
                                cwd=ROOT, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=180)
        print(result.stdout, end="")
        self.assertEqual(0, result.returncode, result.stdout)
        self.assertIn(expected, result.stdout)

    def test_dispatch_and_configuration(self):
        self.run_checks("dispatch/ControlChecks.csproj", "T07 operational controls: 9 passed, 0 failed, 0 skipped.")

    @unittest.skipUnless(sys.platform in ("darwin", "linux"), "Private Git candidate store requires macOS or Linux")
    def test_workflow_and_publication(self):
        self.run_checks("workflow/WorkflowControlChecks.csproj", "T07 workflow controls: 27 passed, 0 failed, 0 skipped.")


if __name__ == "__main__":
    unittest.main(verbosity=2)
