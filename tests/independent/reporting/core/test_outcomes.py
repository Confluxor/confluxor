"""Pure T08 math, provenance, source-generated serialization and extension contracts."""
from pathlib import Path
import subprocess
import unittest

ROOT = Path(__file__).resolve().parents[4]


class OutcomeProjectionChecks(unittest.TestCase):
    def test_versioned_projection(self):
        result = subprocess.run(["dotnet", "run", "--project", str(Path(__file__).with_name("OutcomeChecks.csproj")),
                                 "--", str(ROOT / "docs/team-platform/assets/quality-fixture.json")],
                                cwd=ROOT, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=180)
        print(result.stdout, end="")
        self.assertEqual(0, result.returncode, result.stdout)
        self.assertIn("T08 outcome checks: 24 passed, 0 failed, 0 skipped.", result.stdout)


if __name__ == "__main__":
    unittest.main(verbosity=2)
