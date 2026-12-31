"""The sender's own code accepts the files that the setup writes, and refuses them when one value differs.

Builds the Worker from source, so it takes longer than test_sender_setup.py. It uses a temporary folder and no
administrator right, and it starts no service.
Usage: test_sender_settings.py, or with CONFLUXOR_HTTPS_LIBRARY=PATH also the sender's whole check command
"""
import os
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
                 "--", str(Path(folder).resolve()), *filter(None, [os.environ.get("CONFLUXOR_HTTPS_LIBRARY")])],
                capture_output=True, text=True, timeout=900)
        print(result.stdout, result.stderr, sep="")
        self.assertEqual(result.returncode, 0)
        self.assertRegex(result.stdout, re.compile(r"^Sender settings: [1-9]\d* passed, 0 failed\.$", re.M))


if __name__ == "__main__":
    unittest.main()
