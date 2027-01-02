#!/usr/bin/env python3
"""Developer ID signing and notarisation of the macOS release (refs #54).

Payload signing runs the real codesign with an ad-hoc identity. Apple's services and the installer
certificate are not available to a test, so the package steps run against a recording stand-in.
"""

import hashlib
import importlib.util
import json
import plistlib
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
SPEC = importlib.util.spec_from_file_location("mac_signing", ROOT / "scripts/distribution/mac_signing.py")
SIGNING = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(SIGNING)

APP = "Developer ID Application: Example (TEAM000000)"
INSTALLER = "Developer ID Installer: Example (TEAM000000)"
PACKAGES = ("confluxor-cli-1.0.0-osx-arm64.pkg", "confluxor-runtime-1.0.0-osx-arm64.pkg")


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def details(path):
    return subprocess.run(["/usr/bin/codesign", "-d", "--verbose=2", "--entitlements", "-", "--xml", str(path)],
                          capture_output=True, text=True, check=True)


def entitlements(path):
    text = details(path).stdout
    return plistlib.loads(text[text.index("<?xml"):].encode()) if "<?xml" in text else {}


class Apple:
    """Records each command and answers as the Apple tools would."""

    def __init__(self, status="Accepted"):
        self.calls, self.status = [], status

    def __call__(self, *command):
        command = [str(part) for part in command]
        self.calls.append(command)
        if command[0].endswith("productsign"):
            Path(command[-1]).write_bytes(Path(command[-2]).read_bytes() + b"signed")
        if "notarytool" in command:
            return json.dumps({"id": "11111111-2222-3333-4444-555555555555", "status": self.status})
        if "stapler" in command and "staple" in command:
            with Path(command[-1]).open("ab") as stream:
                stream.write(b"ticket")
        return ""

    def used(self, word):
        return [call for call in self.calls if word in call or call[0].endswith(word)]


class PayloadSigning(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temporary = tempfile.TemporaryDirectory(prefix="confluxor-signing-test-")
        cls.root = Path(cls.temporary.name) / "payload"
        cls.root.mkdir()
        source = cls.root.parent / "main.c"
        source.write_text("int main(void) { return 0; }\n")

        def compile_to(output, *options):
            output.parent.mkdir(parents=True, exist_ok=True)
            subprocess.run(["/usr/bin/xcrun", "clang", *options, str(source), "-o", str(output)], check=True)

        compile_to(cls.root / "host/Managed")
        (cls.root / "host/Managed.dll").write_bytes(b"managed code")
        compile_to(cls.root / "native-tool")
        compile_to(cls.root / "libnative.dylib", "-dynamiclib")
        app = cls.root / "Example.app/Contents"
        compile_to(app / "MacOS/Example")
        compile_to(app / "MacOS/helper")
        (app / "Info.plist").write_bytes(plistlib.dumps({
            "CFBundleIdentifier": "io.example.app", "CFBundleExecutable": "Example", "CFBundlePackageType": "APPL"}))
        cls.signed = SIGNING.sign_tree(cls.root, "-")

    @classmethod
    def tearDownClass(cls):
        cls.temporary.cleanup()

    def test_every_binary_has_the_hardened_runtime(self):
        for name in ("host/Managed", "native-tool", "libnative.dylib", "Example.app/Contents/MacOS/helper",
                     "Example.app/Contents/MacOS/Example"):
            self.assertIn("runtime", details(self.root / name).stderr.split("flags=")[1].split()[0], name)
        self.assertEqual(b"managed code", (self.root / "host/Managed.dll").read_bytes())

    def test_only_dotnet_programs_may_compile_code_at_run_time(self):
        self.assertEqual({"com.apple.security.cs.allow-jit": True}, entitlements(self.root / "host/Managed"))
        self.assertEqual({}, entitlements(self.root / "native-tool"))
        self.assertEqual({}, entitlements(self.root / "Example.app/Contents/MacOS/helper"))

    def test_the_app_bundle_verifies(self):
        subprocess.run(["/usr/bin/codesign", "--verify", "--deep", "--strict", str(self.root / "Example.app")],
                       check=True, capture_output=True)

    def test_a_real_identity_asks_for_a_secure_timestamp(self):
        apple = Apple()
        SIGNING.sign_tree(self.root, APP, run=apple)
        signing = [call for call in apple.calls if "--sign" in call]
        self.assertEqual(len(self.signed), len(signing))
        self.assertTrue(all("--timestamp" in call and APP in call for call in signing))


class PackageRelease(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix="confluxor-release-test-")
        self.addCleanup(temporary.cleanup)
        root = Path(temporary.name)
        self.unsigned, self.output = root / "unsigned", root / "release"
        self.unsigned.mkdir()
        for name in PACKAGES:
            (self.unsigned / name).write_bytes(name.encode())

    def signed(self):
        SIGNING.sign_packages(self.unsigned, self.output, INSTALLER, run=Apple())
        return self.output / "signed-packages.json"

    def test_signing_records_the_hashes_to_approve(self):
        manifest = json.loads(self.signed().read_text())
        self.assertEqual({name: digest(self.output / "signed" / name) for name in PACKAGES}, manifest)
        self.assertEqual(PACKAGES[0].encode(), (self.unsigned / PACKAGES[0]).read_bytes())

    def test_a_package_that_differs_from_the_approved_hash_is_not_submitted(self):
        manifest = self.signed()
        (self.output / "signed" / PACKAGES[1]).write_bytes(b"changed")
        apple = Apple()
        with self.assertRaisesRegex(ValueError, "approved"):
            SIGNING.notarize(self.output, manifest, "confluxor-notary", run=apple)
        self.assertEqual([], apple.used("submit"))

    def test_a_rejected_submission_staples_nothing(self):
        apple = Apple(status="Invalid")
        with self.assertRaisesRegex(ValueError, "Invalid"):
            SIGNING.notarize(self.output, self.signed(), "confluxor-notary", run=apple)
        self.assertEqual([], apple.used("staple"))
        self.assertFalse(list((self.output / "stapled").glob("*.pkg")))

    def test_accepted_packages_are_stapled_on_a_copy_and_assessed(self):
        manifest = self.signed()
        approved = json.loads(manifest.read_text())
        apple = Apple()
        SIGNING.notarize(self.output, manifest, "confluxor-notary", run=apple)
        final = json.loads((self.output / "stapled-packages.json").read_text())
        for name in PACKAGES:
            self.assertEqual(approved[name], digest(self.output / "signed" / name))
            self.assertEqual(digest(self.output / "stapled" / name), final[name])
            self.assertNotEqual(approved[name], final[name])
        self.assertEqual((2, 2, 2, 2), tuple(len(apple.used(word)) for word in
                                             ("submit", "staple", "validate", "/usr/sbin/spctl")))

    def test_a_recorded_submission_is_not_uploaded_again(self):
        manifest = self.signed()
        with self.assertRaisesRegex(ValueError, "In Progress"):
            SIGNING.notarize(self.output, manifest, "confluxor-notary", run=Apple(status="In Progress"))
        apple = Apple()
        SIGNING.notarize(self.output, manifest, "confluxor-notary", run=apple)
        self.assertEqual(1, len(apple.used("submit")))
        self.assertEqual(1, len(apple.used("info")))


if __name__ == "__main__":
    unittest.main()
