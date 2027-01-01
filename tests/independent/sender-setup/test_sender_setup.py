"""The setup of the personal ChatGPT guard and sender: what it writes, what it refuses, and that it can always be undone.

Builds the setup program, the guard and the checks from source, then runs them as the current user in a temporary folder.
macOS's account and service tools are simulated, so no account, service or administrator right is used. On macOS the real
guard starts with the written settings, and macOS's real network limit is tried with a small probe. Nothing leaves this
computer, and no real sign-in is used.
Usage: test_sender_setup.py
"""
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import unittest

HERE = Path(__file__).resolve().parent
CHECKS = HERE / "SenderSetupChecks/SenderSetupChecks.csproj"
GUARD = HERE.parents[2] / "src/Confluxor.CredentialGuard/Confluxor.CredentialGuard.csproj"
REFRESH = HERE.parents[2] / "src/Confluxor.CertificateLists.Refresh/Confluxor.CertificateLists.Refresh.csproj"
BUILD = ["--disable-build-servers", "-p:UseSharedCompilation=false", "-p:TreatWarningsAsErrors=true"]


class SenderSetup(unittest.TestCase):
    def test_sender_setup(self):
        # A short path: a private socket's name may use at most 104 bytes on macOS.
        with tempfile.TemporaryDirectory(prefix="ss-", dir="/tmp") as folder:
            fixture = Path(folder).resolve()
            checks, guard, probe = fixture / "checks", fixture / "guard", fixture / "probe"
            parts = [["simulated"], ["setup-interrupted"], ["removal-interrupted"], ["finish"], ["lists"],
                     *([f"{then}-{stop}"] for then in ("finish", "removal") for stop in ("failure", "power-failure-before", "power-failure-after"))]
            self.build(CHECKS, checks)
            if sys.platform == "darwin":
                self.build(GUARD, guard)
                subprocess.run(["/usr/bin/cc", "-Wall", "-Werror", "-o", str(probe), str(HERE / "probe.c")], check=True, timeout=120)
                parts.append(["real-macos", str(guard), str(probe)])
                refresh, files = fixture / "refresh", fixture / "lists-probe"
                self.build(REFRESH, refresh)
                subprocess.run(["/usr/bin/cc", "-Wall", "-Werror", "-o", str(files), str(HERE / "lists-probe.c")], check=True, timeout=120)
                parts.append(["real-lists", str(refresh), str(probe), str(files)])
            else:
                print("The real guard and the network limit need macOS, so they were not checked.")
            running = []
            for number, part in enumerate(parts):
                (fixture / str(number)).mkdir()
                running.append((part[0], subprocess.Popen(
                    ["dotnet", str(checks / "Confluxor.SenderSetup.Checks.dll"), str(fixture / str(number)), *part],
                    stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)))
            results = [(part, process.communicate(timeout=600)[0], process.returncode) for part, process in running]
        for part, output, code in results:
            print(output)
            with self.subTest(part):
                self.assertEqual(code, 0)
                self.assertRegex(output, re.compile(rf"^Sender setup, {part}: [1-9]\d* passed, 0 failed\.$", re.M))

    @staticmethod
    def build(project, output):
        subprocess.run(["dotnet", "build", str(project), *BUILD, "-o", str(output)], check=True, timeout=600, stdout=subprocess.DEVNULL)


if __name__ == "__main__":
    unittest.main()
