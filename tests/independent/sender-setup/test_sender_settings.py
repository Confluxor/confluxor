"""The sender's own code accepts the settings file that the setup writes.

Builds the Worker from source, so it takes longer than test_sender_setup.py. It uses a temporary folder and no
administrator right, and it starts no service.
Usage: test_sender_settings.py
"""
from pathlib import Path
import re
import subprocess
import tempfile
import unittest

CHECKS = Path(__file__).resolve().parent / "SenderSettingsChecks/SenderSettingsChecks.csproj"


class SenderSettings(unittest.TestCase):
    def test_sender_settings(self):
        with tempfile.TemporaryDirectory(prefix="ss-", dir="/tmp") as folder:
            result = subprocess.run(
                ["dotnet", "run", "--project", str(CHECKS), "--disable-build-servers", "-p:UseSharedCompilation=false",
                 "--", str(Path(folder).resolve())], capture_output=True, text=True, timeout=900)
        print(result.stdout, result.stderr, sep="")
        self.assertEqual(result.returncode, 0)
        self.assertRegex(result.stdout, re.compile(r"^Sender settings: 4 passed, 0 failed\.$", re.M))


if __name__ == "__main__":
    unittest.main()
