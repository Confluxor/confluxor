#!/usr/bin/env python3
"""The native portal's project setup launch flag."""
import pathlib
import subprocess
import sys
import tempfile
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[3]
SOURCE = ROOT / "deploy/distribution/native/LocalPortal.swift"
ENTRY = "MainActor.assumeIsolated {"

CASES = r'''
private func expect(_ condition: Bool, _ what: String) {
    if !condition { print("FAIL " + what); exit(1) }
}
private let offered = portalArguments(["portal", "https://127.0.0.1:1/", "/ca.pem", "trial", "--project-setup"])
expect(offered.projectSetup && !offered.practice, "the flag")
expect(offered.values == ["portal", "https://127.0.0.1:1/", "/ca.pem", "trial"], "positional arguments")
private let plain = portalArguments(["portal", "https://127.0.0.1:1/", "/ca.pem"])
expect(!plain.projectSetup && plain.values.count == 3, "not offered")
print("PASS")
'''


@unittest.skipUnless(sys.platform == "darwin", "the native portal is built on macOS")
class LocalProjectSetup(unittest.TestCase):
    def test_launch_flag(self):
        source = SOURCE.read_text(encoding="utf-8")
        self.assertEqual(1, source.count(ENTRY))
        with tempfile.TemporaryDirectory() as temporary:
            base = pathlib.Path(temporary).resolve()
            harness = base / "main.swift"
            harness.write_text(source[:source.index(ENTRY)] + CASES, encoding="utf-8")
            built = subprocess.run(["swiftc", str(harness), "-o", str(base / "cases")], capture_output=True, text=True)
            self.assertEqual(0, built.returncode, built.stderr[-3000:])
            ran = subprocess.run([str(base / "cases")], capture_output=True, text=True)
            self.assertEqual("PASS", ran.stdout.strip(), ran.stdout + ran.stderr)


if __name__ == "__main__":
    unittest.main()
