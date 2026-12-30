"""The administrator's emergency stop for the personal ChatGPT sender: withdraw, restart and reactivate.

Builds the guard and its checks from source, then runs them as the current user with a stand-in for macOS's service
control and a simulated OpenAI on this computer. No real service, hidden account or administrator right is used.
Usage: test_emergency_stop.py
"""
from pathlib import Path
import re
import subprocess
import tempfile
import unittest

CHECKS = Path(__file__).resolve().parent / "EmergencyStopChecks/EmergencyStopChecks.csproj"


class EmergencyStop(unittest.TestCase):
    def test_emergency_stop(self):
        with tempfile.TemporaryDirectory(prefix="es-", dir="/tmp") as folder:
            fixture = Path(folder).resolve()
            result = subprocess.run(
                ["dotnet", "run", "--project", str(CHECKS), "--disable-build-servers", "-p:UseSharedCompilation=false", "--", str(fixture)],
                capture_output=True, text=True, timeout=600)
        print(result.stdout, result.stderr, sep="")
        self.assertEqual(result.returncode, 0)
        self.assertRegex(result.stdout, re.compile(r"^Emergency stop: 39 passed, 0 failed, 0 skipped\.$", re.M))


if __name__ == "__main__":
    unittest.main()
