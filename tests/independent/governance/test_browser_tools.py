"""Offline regression coverage for the supported local browser verification path."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "scripts"))
import browser_tools


class BrowserToolsTests(unittest.TestCase):
    def test_project_local_discovery_and_independent_overrides(self):
        root = ROOT
        defaults = browser_tools.environment(root, {})
        self.assertEqual(defaults["PLAYWRIGHT_MODULE"], str(root / "diagnostics/browser-tools/node_modules/playwright"))
        self.assertEqual(defaults["PLAYWRIGHT_BROWSERS_PATH"], str(root / "diagnostics/browser-tools/browsers"))
        for key in defaults:
            env = browser_tools.environment(root, {key: "/explicit"})
            self.assertEqual(env, {**defaults, key: "/explicit"})

    def test_missing_node(self):
        with self.assertRaisesRegex(ValueError, "Node.js"):
            browser_tools.inspect(browser_tools.environment(inherited={"PATH": ""}))

    def test_mismatched_package_rejected_before_loading_it(self):
        with tempfile.TemporaryDirectory() as directory:
            module = Path(directory)
            (module / "index.js").write_text("throw new Error('unvalidated package executed')")
            package = {"name": "playwright", "version": "1.0.0"}
            (module / "package.json").write_text(json.dumps(package))
            env = browser_tools.environment(inherited={**os.environ, "PLAYWRIGHT_MODULE": directory})
            with self.assertRaisesRegex(ValueError, "Expected playwright 1.65.2"):
                browser_tools.inspect(env)
            package["version"] = "1.65.2"
            (module / "package.json").write_text(json.dumps(package))
            with self.assertRaisesRegex(ValueError, "integrity mismatch"):
                browser_tools.inspect(env)

    def test_failed_override_cannot_install_or_use_another_browser(self):
        with tempfile.TemporaryDirectory() as directory, patch.dict(os.environ, {"PLAYWRIGHT_MODULE": directory}):
            before = list(Path(directory).iterdir())
            with self.assertRaisesRegex(ValueError, "explicit browser configuration failed validation"):
                browser_tools.bootstrap()
            self.assertEqual(before, list(Path(directory).iterdir()))

    def test_verification_reports_missing_browser_and_exits_nonzero(self):
        with tempfile.TemporaryDirectory() as directory:
            suite = "browser-PortalBrowserChecks"
            result = subprocess.run([sys.executable, "-I", "-B", "scripts/verify-v02.py", "--only", suite],
                                    env={**os.environ, "PLAYWRIGHT_MODULE": directory},
                                    cwd=ROOT, text=True, capture_output=True)
            self.assertEqual(result.returncode, 1, result.stderr)
            self.assertIn(suite + " unavailable", result.stdout)
            report = json.loads((ROOT / result.stdout.splitlines()[0] / "summary.json").read_text())
            self.assertFalse(report["complete"])
            self.assertEqual(report["suites"][0]["status"], "unavailable")
            self.assertIsNone(report["suites"][0]["exit"])


if __name__ == "__main__":
    unittest.main()
