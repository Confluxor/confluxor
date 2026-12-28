"""Check the macOS runtime uninstaller contract without changing the host or installed packages."""

from pathlib import Path
import subprocess
import unittest


ROOT = Path(__file__).resolve().parents[3]
UNINSTALLER = ROOT / "deploy/distribution/runtime/uninstall-confluxor.command"


class MacLifecycleTests(unittest.TestCase):
    def script(self):
        self.assertTrue(UNINSTALLER.is_file(), "the runtime package must ship an uninstaller")
        return UNINSTALLER.read_text(encoding="utf-8")

    def test_uninstaller_is_shipped_in_the_runtime_overlay_and_is_valid_bash(self):
        self.script()
        result = subprocess.run(["bash", "-n", str(UNINSTALLER)], capture_output=True, text=True, check=False)
        self.assertEqual(0, result.returncode, result.stderr)

    def test_uninstaller_stops_services_before_any_file_is_removed(self):
        lines = self.script().splitlines()
        stop = next(i for i, line in enumerate(lines) if '"$host" local stop' in line)
        verify = next(i for i, line in enumerate(lines) if "launchctl print" in line and i > stop)
        remove = next(i for i, line in enumerate(lines) if "rm -rf" in line)
        self.assertLess(stop, verify)
        self.assertLess(verify, remove)

    def test_uninstaller_refuses_to_remove_while_confluxor_jobs_stay_loaded(self):
        text = self.script()
        self.assertIn("grep -qF 'org.confluxor.local'", text)
        after_check = text.split("grep -qF 'org.confluxor.local'", 1)[1]
        self.assertIn("exit 1", after_check.split("rm -rf", 1)[0])

    def test_uninstaller_forgets_the_receipt_only_after_removal_and_keeps_data(self):
        text = self.script()
        self.assertIn("io.github.mmeshref.confluxor.runtime", text)
        self.assertLess(text.index("rm -rf"), text.index("pkgutil --forget"))
        self.assertNotIn(".confluxor-local", text.split("rm -rf", 1)[1].split("\n", 1)[0])

    def test_uninstaller_only_removes_the_installed_runtime_folder(self):
        text = self.script()
        self.assertIn('[[ $root == /Applications/Confluxor ]]', text)


if __name__ == "__main__":
    unittest.main()
