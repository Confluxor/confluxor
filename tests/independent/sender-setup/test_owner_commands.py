"""The owner's commands of the setup: sign-in, confirmation, proof and sign-out, against the guard's real parts.

OpenAI, the browser and the owner's helper are simulated. Nothing leaves this computer, and no real sign-in is used.
Usage: test_owner_commands.py
"""
from pathlib import Path
import re
import subprocess
import tempfile
import unittest

CHECKS = Path(__file__).resolve().parent / "OwnerCommandChecks/OwnerCommandChecks.csproj"


class OwnerCommands(unittest.TestCase):
    def test_owner_commands(self):
        # A short path: a private socket's name may use at most 104 bytes on macOS.
        with tempfile.TemporaryDirectory(prefix="oc-", dir="/tmp") as folder:
            result = subprocess.run(
                ["dotnet", "run", "--project", str(CHECKS), "--disable-build-servers", "-p:UseSharedCompilation=false",
                 "--", str(Path(folder).resolve())], capture_output=True, text=True, timeout=600)
        print(result.stdout, result.stderr, sep="")
        self.assertEqual(result.returncode, 0)
        self.assertRegex(result.stdout, re.compile(r"^Owner commands: [1-9]\d* passed, 0 failed\.$", re.M))


if __name__ == "__main__":
    unittest.main()
