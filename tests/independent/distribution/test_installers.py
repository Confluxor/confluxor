"""Inspect candidate metadata and package files without installing on the host."""

from pathlib import Path
import hashlib
import importlib.util
import json
import shutil
import subprocess
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET


SCRIPT = Path(__file__).resolve().parents[3] / "scripts/distribution/installers.py"
SPEC = importlib.util.spec_from_file_location("distribution_installers", SCRIPT)
INSTALLERS = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(INSTALLERS)


class InstallerTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix="confluxor-installers-test-")
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.payload = self.root / "stage"
        self.packages = self.root / "packages"

    def execute(self, *arguments):
        return subprocess.run(
            [sys.executable, "-I", "-B", str(SCRIPT), *map(str, arguments)],
            capture_output=True, text=True, check=False,
        )

    def fixture(self, product, rid):
        root = self.payload / product / rid
        root.mkdir(parents=True)
        extension = ".exe" if rid.startswith("win-") else ""
        paths = ["confluxor"] if product == "cli" else ["Confluxor.Worker", "host/ConfluxorHost"]
        for name in paths:
            path = root / (name + extension)
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"fixture binary")
            path.chmod(0o755)
        if product == "runtime":
            (root / "onboarding.html").write_text("<title>Fixture onboarding</title>", encoding="utf-8")
        manifest = {
            "schemaVersion": 1, "sourceRevision": "0123456789abcdef" * 2 + "01234567",
            "product": product, "version": "0.7.1", "rid": rid,
            "files": [
                {"path": path.relative_to(root).as_posix(), "size": path.stat().st_size,
                 "sha256": hashlib.sha256(path.read_bytes()).hexdigest()}
                for path in root.rglob("*") if path.is_file()
            ],
        }
        (root / "distribution.json").write_text(json.dumps(manifest), encoding="utf-8")
        return root

    def build(self, package_format, product, rid):
        return self.execute(
            "build", "--format", package_format, "--product", product, "--rid", rid,
            "--version", "0.7.1", "--payload", self.payload, "--output", self.packages,
        )

    def test_build_rejects_symlink_and_wrong_platform_before_packaging(self):
        source = self.fixture("cli", "osx-arm64")
        destination = self.root / "outside.txt"
        destination.write_text("must stay outside packages", encoding="utf-8")
        try:
            (source / "link").symlink_to(destination)
        except OSError as failure:
            self.skipTest(f"cannot create a test symlink: {failure}")
        invalid = self.build("pkg", "cli", "osx-arm64")
        self.assertEqual(1, invalid.returncode)
        self.assertIn("link or special file", invalid.stderr)
        wrong = self.build("msi", "cli", "osx-arm64")
        self.assertEqual(1, wrong.returncode)
        self.assertIn("incompatible with msi", wrong.stderr)
        self.assertFalse(self.packages.exists())

    def test_build_rejects_missing_onboarding_before_packaging(self):
        source = self.fixture("runtime", "win-x64")
        (source / "onboarding.html").unlink()
        result = self.build("msi", "runtime", "win-x64")
        self.assertEqual(1, result.returncode)
        self.assertIn("missing runtime onboarding", result.stderr)
        self.assertFalse(self.packages.exists())

    def test_build_rejects_payload_changes_after_the_producer_inventory(self):
        source = self.fixture("cli", "win-x64")
        (source / "confluxor.exe").write_bytes(b"modified")
        result = self.build("msi", "cli", "win-x64")
        self.assertEqual(1, result.returncode)
        self.assertIn("differ from the producer inventory", result.stderr)
        self.assertEqual([], list(self.packages.iterdir()))

    def test_channel_metadata_pins_both_architectures_to_the_exact_file_digests(self):
        self.packages.mkdir()
        for channel, package_format, rids in [
            ("homebrew", "pkg", ("osx-arm64", "osx-x64")),
            ("winget", "msi", ("win-arm64", "win-x64")),
        ]:
            output = self.root / channel
            expected = {}
            for rid in rids:
                name = f"confluxor-cli-0.7.1-{rid}.{package_format}"
                package = self.packages / name
                package.write_bytes(rid.encode())
                expected[name] = hashlib.sha256(rid.encode()).hexdigest()
            arguments = (
                "channels", channel, "--product", "cli", "--version", "0.7.1",
                "--packages", self.packages, "--output", output,
            )
            rejected = self.execute(*arguments, "--base-url", "https://user:pass@example.test")
            self.assertEqual(2, rejected.returncode)
            self.assertFalse(output.exists())
            injected = self.execute(*arguments, "--base-url", "https://example.test/\nfiles")
            self.assertEqual(2, injected.returncode)
            result = self.execute(*arguments, "--base-url", "https://example.test/downloads")
            self.assertEqual(0, result.returncode, result.stderr)
            metadata = "\n".join(path.read_text(encoding="utf-8") for path in output.rglob("*")
                                 if path.is_file())
            for digest in expected.values():
                self.assertIn(digest, metadata.lower())
            self.assertIn("https://example.test/downloads/", metadata)
            if channel == "winget":
                for name in expected:
                    self.assertIn(name, metadata)
                self.assertIn("Architecture: x64", metadata)
                self.assertIn("Architecture: arm64", metadata)
            else:
                self.assertIn('arch arm: "osx-arm64", intel: "osx-x64"', metadata)
                self.assertIn("io.github.mmeshref.confluxor.cli", metadata)

    def test_windows_products_use_separate_identity_and_scope(self):
        ns = {"wix": INSTALLERS.WIX, "ui": INSTALLERS.WIX_UI}
        identities = set()
        for product in ("cli", "runtime"):
            stage = self.fixture(product, "win-x64")
            work = self.root / product
            work.mkdir()
            definition = INSTALLERS.write_windows_source(stage, product, "0.7.1", "x64", work)
            package = ET.parse(definition).getroot().find("wix:Package", ns)
            self.assertEqual("perMachine", package.get("Scope"))
            self.assertEqual("0.7.1", package.get("Version"))
            checks = {check.get("Condition") for check in package.findall("wix:Launch", ns)}
            self.assertIn("Installed OR (WINDOWSBUILDNUMBER >= 22000)", checks)
            self.assertIn('Installed OR (WINDOWSNATIVEARCH ~= "AMD64")', checks)
            searches = package.findall(".//wix:RegistrySearch", ns)
            self.assertEqual(
                {"CurrentBuildNumber", "PROCESSOR_ARCHITECTURE"},
                {search.get("Name") for search in searches if search.get("Bitness") == "always64"},
            )
            self.assertEqual("afterInstallInitialize", package.find("wix:MajorUpgrade", ns).get("Schedule"))
            self.assertEqual("WixUI_Minimal", package.find("ui:WixUI", ns).get("Id"))
            identities.add(package.get("UpgradeCode"))
            launcher = package.find(".//wix:Shortcut", ns)
            path = package.find(".//wix:Environment", ns)
            if product == "runtime":
                self.assertEqual("Confluxor Setup Guide", launcher.get("Name"))
                self.assertIsNone(path)
            else:
                self.assertEqual("Path", path.get("Name"))
                self.assertIsNone(launcher)
            self.assertIsNone(package.find(".//wix:ServiceInstall", ns))
            self.assertIsNone(package.find(".//wix:CustomAction", ns))
        self.assertEqual(2, len(identities))

    @unittest.skipUnless(all(shutil.which(tool) for tool in ("pkgbuild", "productbuild", "pkgutil")),
                         "Apple installer tools are unavailable")
    def test_macos_packages_are_separate_and_have_architecture_and_version_metadata(self):
        for product in ("cli", "runtime"):
            self.fixture(product, "osx-arm64")
            result = self.build("pkg", product, "osx-arm64")
            self.assertEqual(0, result.returncode, result.stderr)
            package = self.packages / f"confluxor-{product}-0.7.1-osx-arm64.pkg"
            files = subprocess.check_output(["pkgutil", "--payload-files", package], text=True)
            unpacked = self.root / product
            subprocess.run(["pkgutil", "--expand", package, unpacked], check=True)
            distribution = ET.parse(unpacked / "Distribution")
            self.assertEqual("arm64", distribution.find("options").get("hostArchitectures"))
            self.assertEqual("14.0", distribution.find(".//os-version").get("min"))
            component = unpacked / f"{product}.pkg"
            package_info = ET.parse(component / "PackageInfo").getroot()
            self.assertEqual(f"io.github.mmeshref.confluxor.{product}", package_info.get("identifier"))
            self.assertEqual("0.7.1", package_info.get("version"))
            scripts = package_info.find("scripts")
            shipped = sorted(path.name for path in (component / "Scripts").glob("*"))
            if product == "cli":
                self.assertIsNone(scripts)
                self.assertEqual([], shipped)
            else:
                # Only the script that stops the running service is permitted.
                self.assertEqual([("preinstall", "./preinstall")],
                                 [(script.tag, script.get("file")) for script in scripts])
                # A Mac can store the file's extended attributes beside it; that is not a script.
                self.assertEqual(["preinstall"], [name for name in shipped if name != "._preinstall"])
                self.assertEqual(INSTALLERS.macos_runtime_preinstall(),
                                 (component / "Scripts/preinstall").read_text(encoding="utf-8"))
            if product == "cli":
                self.assertIn("./private/etc/paths.d/confluxor-cli", files)
                self.assertNotIn("onboarding.html", files)
            else:
                self.assertIn("./Applications/Confluxor/onboarding.html", files)
                self.assertNotIn("paths.d", files)
            collision = self.build("pkg", product, "osx-arm64")
            self.assertEqual(1, collision.returncode)
            self.assertIn("refusing to replace", collision.stderr)

        metadata = self.root / "metadata"
        accepted = self.execute("seal", "--packages", self.packages, "--output", metadata)
        self.assertEqual(0, accepted.returncode, accepted.stderr)
        records = json.loads((metadata / "native-packages.json").read_text(encoding="utf-8"))["packages"]
        self.assertEqual({"cli", "runtime"}, {item["product"] for item in records})
        for item in records:
            file = self.packages / item["artifact"]["path"]
            digest = hashlib.sha256(file.read_bytes()).hexdigest()
            self.assertEqual(digest, item["artifact"]["sha256"])
            self.assertIn(digest, (metadata / "NATIVE-SHA256SUMS").read_text(encoding="ascii"))
        package.write_bytes(package.read_bytes() + b"tampered")
        rejected = self.execute("seal", "--packages", self.packages, "--output", self.root / "bad")
        self.assertEqual(1, rejected.returncode)
        self.assertIn("does not match the artifact", rejected.stderr)
        self.assertFalse((self.root / "bad").exists())

    @unittest.skipUnless(shutil.which("dpkg-deb"), "dpkg-deb is unavailable")
    def test_debian_cli_package_owns_the_launcher_and_excludes_runtime(self):
        self.fixture("cli", "linux-arm64")
        result = self.build("deb", "cli", "linux-arm64")
        self.assertEqual(0, result.returncode, result.stderr)
        package = self.packages / "confluxor-cli-0.7.1-linux-arm64.deb"
        metadata = subprocess.check_output(["dpkg-deb", "-f", package], text=True)
        files = subprocess.check_output(["dpkg-deb", "-c", package], text=True)
        self.assertIn("Package: confluxor-cli", metadata)
        self.assertIn("Architecture: arm64", metadata)
        self.assertIn("./usr/bin/confluxor -> ../lib/confluxor/cli/confluxor", files)
        self.assertNotIn("onboarding.html", files)


if __name__ == "__main__":
    unittest.main()
