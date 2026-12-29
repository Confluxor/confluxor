"""The credential guard's way out: one permitted call, one connection, for as long as its proof is valid.

Builds the guard and its checks from source, then runs them as the current user against a simulated OpenAI on this
computer. No real provider, credential, hidden account or administrator right is used.
Usage: test_exit.py
"""
from pathlib import Path
import re
import subprocess
import tempfile
import unittest

CHECKS = Path(__file__).resolve().parent / "CredentialGuardChecks/CredentialGuardChecks.csproj"


class Exit(unittest.TestCase):
    def test_exit(self):
        # A short path: a private socket's name may use at most 104 bytes on macOS.
        with tempfile.TemporaryDirectory(prefix="cg-", dir="/tmp") as folder:
            fixture = Path(folder).resolve()
            result = subprocess.run(
                ["dotnet", "run", "--project", str(CHECKS), "--disable-build-servers", "-p:UseSharedCompilation=false",
                 "-p:TreatWarningsAsErrors=true", "--", str(fixture), "exit"],
                capture_output=True, text=True, timeout=600)
        print(result.stdout, result.stderr, sep="")
        self.assertEqual(result.returncode, 0)
        self.assertRegex(result.stdout, re.compile(r"^Credential guard exit: 50 passed, 0 failed, 0 skipped\.$", re.M))


if __name__ == "__main__":
    unittest.main()
