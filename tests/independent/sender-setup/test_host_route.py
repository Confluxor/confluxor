"""Compare the Host's route with the installer and Worker offline."""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

CHECKS = Path(__file__).resolve().parent / "HostRouteChecks/HostRouteChecks.csproj"


class HostRoute(unittest.TestCase):
    def test_host_route(self):
        with tempfile.TemporaryDirectory(prefix="hr-", dir="/tmp") as folder:
            result = subprocess.run(
                ["dotnet", "run", "--project", str(CHECKS), "--disable-build-servers", "-p:UseSharedCompilation=false",
                 "--", str(Path(folder).resolve())],
                capture_output=True, text=True, timeout=900)
        print(result.stdout, result.stderr, sep="")
        self.assertEqual(result.returncode, 0)
        counts = (43, 0) if sys.platform == "darwin" else (36, 7)
        self.assertEqual(result.stdout.splitlines()[-1], f"Host route: {counts[0]} passed, 0 failed, {counts[1]} skipped.")


if __name__ == "__main__":
    unittest.main()
