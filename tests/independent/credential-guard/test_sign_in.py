"""The credential guard's sign-in: kept privately, renewed once at a time and ended by a sign-out.

Builds the guard and its checks from source, then runs them as the current user against a simulated OpenAI on this
computer. Every credential is made up. No real provider, hidden account or administrator right is used.
Usage: test_sign_in.py
"""
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import unittest

CHECKS = Path(__file__).resolve().parent / "CredentialGuardChecks/CredentialGuardChecks.csproj"


class SignIn(unittest.TestCase):
    def test_sign_in(self):
        # A short path: a private socket's name may use at most 104 bytes on macOS.
        with tempfile.TemporaryDirectory(prefix="cg-", dir="/tmp") as folder:
            fixture = Path(folder).resolve()
            result = subprocess.run(
                ["dotnet", "run", "--project", str(CHECKS), "--disable-build-servers", "-p:UseSharedCompilation=false",
                 "-p:TreatWarningsAsErrors=true", "--", str(fixture), "sign-in"],
                capture_output=True, text=True, timeout=600)
        print(result.stdout, result.stderr, sep="")
        self.assertEqual(result.returncode, 0)
        self.assertRegex(result.stdout, re.compile(r"^Credential guard sign-in: %d passed, 0 failed, 0 skipped\.$" % (57 if sys.platform == "darwin" else 56), re.M))


if __name__ == "__main__":
    unittest.main()
