"""Exercise the distinction between installed browser and portal build prerequisites."""
import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import browser_tools


class PortalPrerequisites(unittest.TestCase):
    def setUp(self):
        folder = self.enterContext(tempfile.TemporaryDirectory())
        self.root = Path(folder)
        portal = self.root / "frontend/portal"
        self.modules = portal / "node_modules"
        (self.modules / ".bin").mkdir(parents=True)
        packages = {}
        for name, tool in (("typescript", "tsc"), ("vite", "vite")):
            packages["node_modules/" + name] = {"version": "1.0.0"}
            package = self.modules / name
            package.mkdir()
            (package / "package.json").write_text(json.dumps({"name": name, "version": "1.0.0", "bin": {tool: tool}}))
            entry = package / tool
            entry.touch(mode=0o700)
            (self.modules / ".bin" / tool).symlink_to(entry)
        (portal / "package-lock.json").write_text(json.dumps({"packages": packages}))

    def test_both_exact_local_tools_are_discovered(self):
        browser_tools.inspect_portal_build(self.root)

    def test_browser_install_does_not_substitute_for_missing_compiler(self):
        (self.modules / ".bin" / "tsc").unlink()
        with self.assertRaisesRegex(ValueError, "typescript is unavailable"):
            browser_tools.inspect_portal_build(self.root)

    def test_unlocked_version_or_external_launcher_is_denied(self):
        package = self.modules / "vite/package.json"
        data = json.loads(package.read_text())
        package.write_text(json.dumps({**data, "version": "2.0.0"}))
        with self.assertRaisesRegex(ValueError, "vite is unavailable"):
            browser_tools.inspect_portal_build(self.root)
        package.write_text(json.dumps(data))
        launcher = self.modules / ".bin/vite"
        launcher.unlink()
        launcher.symlink_to(self.modules / "typescript/tsc")
        with self.assertRaisesRegex(ValueError, "vite is unavailable"):
            browser_tools.inspect_portal_build(self.root)


if __name__ == "__main__":
    unittest.main()
