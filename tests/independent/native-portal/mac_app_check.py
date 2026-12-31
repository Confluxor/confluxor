"""Confluxor.app: bundle contents, what opening it does, and a package that cannot be installed elsewhere.

The bundle is built with the packaging function. The launcher source is compiled with a probe instead of its entry
block, so a stand-in host and scripted answers replace the real installation and the dialogs. Nothing is installed or
started. Needs macOS with the Swift toolchain.
Usage: mac_app_check.py
"""
import os
from pathlib import Path
import plistlib
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "scripts/distribution"))
SOURCE = ROOT / "deploy/distribution/native/LocalLauncher.swift"
ENTRY = "\nMainActor.assumeIsolated {"

PROBE = r"""
let arguments = CommandLine.arguments
let answer = arguments[2] == "yes"
let status = openConfluxor(
    host: { hostCommand(URL(fileURLWithPath: arguments[1]), $0) },
    ask: { message, _, button in print("ask|\(message)|\(button)"); return answer },
    openSetup: { print("setup") })
print("exit|\(status)")
"""

# The stand-in records each command and answers from files beside it.
HOST = r"""#!/bin/bash
here="$(dirname "$0")"
echo "$*" >> "$here/calls"
name="$2"
[[ -f $here/$name.out ]] && cat "$here/$name.out"
[[ -f $here/$name.err ]] && cat "$here/$name.err" >&2
exit "$(cat "$here/$name.code" 2>/dev/null || echo 0)"
"""

READY = "Confluxor is ready at https://127.0.0.1:5001."
STOPPED = "Local installation prepared and stopped. State is in /x."
MISSING = "No local installation exists. Run local prepare first."
NOT_FOUND = "Local status found 1 problem, starting with PROFILE_NOT_FOUND. The services are not confirmed stopped."


@unittest.skipUnless(sys.platform == "darwin", "the macOS app can only be built on macOS")
class MacApp(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        import mac_app
        cls.temporary = tempfile.TemporaryDirectory()
        cls.work = Path(cls.temporary.name).resolve()
        cls.runtime = cls.work / "runtime"
        cls.runtime.mkdir()
        (cls.runtime / "local-portal").write_bytes(b"portal")
        (cls.runtime / "local-portal").chmod(0o755)
        mac_app.build(ROOT, cls.runtime, cls.work / "scratch", "1.2.3", dict(os.environ))
        cls.app = cls.runtime / "Confluxor.app"
        source = SOURCE.read_text(encoding="utf-8")
        assert source.count(ENTRY) == 1
        (cls.work / "main.swift").write_text(source.split(ENTRY)[0] + PROBE, encoding="utf-8")
        subprocess.run(["/usr/bin/swiftc", "-target", "arm64-apple-macos14.0", "-module-cache-path",
                        str(cls.work / "cache"), str(cls.work / "main.swift"), "-o", str(cls.work / "probe")],
                       check=True, timeout=600)

    @classmethod
    def tearDownClass(cls):
        cls.temporary.cleanup()

    def test_bundle_has_name_icon_and_both_executables(self):
        info = plistlib.loads((self.app / "Contents/Info.plist").read_bytes())
        self.assertEqual(("Confluxor", "Confluxor", "1.2.3", "APPL"),
                         (info["CFBundleName"], info["CFBundleExecutable"], info["CFBundleShortVersionString"],
                          info["CFBundlePackageType"]))
        icon = self.app / "Contents/Resources" / (info["CFBundleIconFile"] + ".icns")
        subprocess.run(["/usr/bin/iconutil", "-c", "iconset", str(icon), "-o", str(self.work / "out.iconset")],
                       check=True, timeout=60)
        self.assertIn("icon_512x512@2x.png", os.listdir(self.work / "out.iconset"))
        for name in ("Confluxor", "local-portal"):
            self.assertTrue(os.access(self.app / "Contents/MacOS" / name, os.X_OK), name)
        self.assertEqual(b"portal", (self.app / "Contents/MacOS/local-portal").read_bytes())

    def open_with(self, answer, **replies):
        folder = Path(tempfile.mkdtemp(dir=self.work))
        host = folder / "ConfluxorHost"
        host.write_text(HOST, encoding="utf-8")
        host.chmod(0o755)
        for name, (code, out, err) in replies.items():
            (folder / f"{name}.code").write_text(str(code))
            (folder / f"{name}.out").write_text(out)
            (folder / f"{name}.err").write_text(err)
        ran = subprocess.run([str(self.work / "probe"), str(host), answer], capture_output=True, text=True, timeout=60)
        calls = (folder / "calls").read_text().splitlines()
        return calls, ran.stdout.splitlines()

    def test_running_installation_opens_the_portal_without_asking(self):
        calls, out = self.open_with("no", status=(0, READY, ""))
        self.assertEqual((["local status", "local portal"], ["exit|0"]), (calls, out))

    def test_stopped_installation_starts_only_after_consent(self):
        calls, out = self.open_with("yes", status=(0, STOPPED, ""))
        self.assertEqual(["local status", "local start", "local portal"], calls)
        self.assertEqual("exit|0", out[-1])
        calls, _ = self.open_with("no", status=(0, STOPPED, ""))
        self.assertEqual(["local status"], calls)

    def test_missing_installation_offers_setup_and_prepares_nothing(self):
        for text in (MISSING, NOT_FOUND):
            calls, out = self.open_with("yes", status=(2, "", text))
            self.assertEqual(["local status"], calls)
            self.assertEqual(["ask|Confluxor is not set up yet.|Open Local Setup", "setup", "exit|2"], out)

    def test_failed_start_or_portal_is_reported(self):
        calls, out = self.open_with("yes", status=(0, STOPPED, ""), start=(1, "", "Start failed."))
        self.assertEqual(["local status", "local start"], calls)
        self.assertIn("ask|Start failed.|Open Local Setup", out)
        _, out = self.open_with("no", status=(0, READY, ""), portal=(2, "", "The portal could not open."))
        self.assertEqual(["ask|The portal could not open.|Open Local Setup", "exit|2"], out)

    def test_installer_never_relocates_the_app(self):
        import installers
        root = Path(tempfile.mkdtemp(dir=self.work))
        payload = root / "payload"
        subprocess.run(["/bin/cp", "-R", str(self.runtime), str(payload)], check=True)
        work, output = root / "work", root / "out.pkg"
        work.mkdir()
        installers.build_macos(payload, "runtime", "1.2.3", "arm64", work, output)
        subprocess.run(["/usr/sbin/pkgutil", "--expand", str(output), str(root / "expanded")], check=True, timeout=120)
        info = (root / "expanded/runtime.pkg/PackageInfo").read_text()
        self.assertNotIn("<relocate>", info)
        self.assertIn("Confluxor.app", info)
        components = plistlib.loads((work / "components.plist").read_bytes())
        self.assertTrue(components)
        for item in components:
            self.assertFalse(item["BundleIsRelocatable"])
            # A version-checked bundle would stay new when the rest of the installation goes back.
            self.assertFalse(item["BundleIsVersionChecked"])


if __name__ == "__main__":
    os.umask(0o077)
    unittest.main()
