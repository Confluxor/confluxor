"""Exercise installed sender database commands with offline PostgreSQL stand-ins."""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

CHECKS = Path(__file__).resolve().parent / "HostDatabaseChecks/HostDatabaseChecks.csproj"


class HostDatabase(unittest.TestCase):
    def test_host_database(self):
        with tempfile.TemporaryDirectory() as folder:
            result = subprocess.run(
                ["dotnet", "run", "--project", str(CHECKS), "--disable-build-servers", "-p:UseSharedCompilation=false",
                 "--", str(Path(folder).resolve())],
                capture_output=True, text=True, timeout=900)
        print(result.stdout, result.stderr, sep="")
        self.assertEqual(result.returncode, 0)
        counts = (25, 0) if sys.platform == "darwin" else (0, 25)
        self.assertEqual(result.stdout.splitlines()[-1], f"Host database: {counts[0]} passed, 0 failed, {counts[1]} skipped.")


if __name__ == "__main__":
    unittest.main()
