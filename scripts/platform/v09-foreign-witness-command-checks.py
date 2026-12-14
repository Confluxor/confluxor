"""Exercise the witness command emitted by the macOS capsule renderer."""
from pathlib import Path
import platform
import subprocess
import sys
import tempfile
import unittest


RENDERER = Path(__file__).resolve().with_name("render-v09-foreign-witness-command.sh")
SHELLS = ("/bin/bash", "/bin/zsh")


class WitnessCommand(unittest.TestCase):
    def setUp(self):
        with_shell = self.enterContext(tempfile.TemporaryDirectory(prefix="v09-witness-command."))
        self.capsule = Path(with_shell).resolve() / "capsule with a 'quote' and [brackets]"
        self.capsule.mkdir(mode=0o700)
        self.manifest = self.capsule / "SHA256SUMS"
        self.target = self.capsule / "target.txt"
        self.target.write_text("disposable witness input\n")
        self.witness = self.capsule / "witness.sh"
        self.witness.write_text("printf 'invoked\\n' >> witness-effect\n")
        self.marker = self.capsule / "witness-effect"
        self.seal()
        rendered = subprocess.run(
            ["/bin/bash", RENDERER, self.capsule], capture_output=True, text=True, check=True
        )
        commands = rendered.stdout.splitlines()
        self.assertEqual(len(commands), 1)
        self.command = commands[0]

    def seal(self):
        digests = subprocess.check_output(
            ["/usr/bin/shasum", "-a", "256", self.target.name, self.witness.name],
            cwd=self.capsule,
        )
        self.manifest.write_bytes(digests)

    def run_command(self, shell: str):
        return subprocess.run([shell, "-c", self.command], capture_output=True, text=True)

    def test_both_shells_run_the_verified_capsule_at_its_quoted_path(self):
        for shell in SHELLS:
            with self.subTest(shell=shell):
                result = self.run_command(shell)
                self.assertEqual(0, result.returncode, result.stderr)
                self.assertIn("target.txt: OK", result.stdout)
                self.assertIn("witness.sh: OK", result.stdout)
        self.assertEqual("invoked\ninvoked\n", self.marker.read_text())

    def test_changed_manifest_cannot_authorize_a_resealed_witness(self):
        self.witness.write_text("printf 'tampered\\n' >> witness-effect\n")
        self.seal()
        for shell in SHELLS:
            with self.subTest(shell=shell):
                result = self.run_command(shell)
                self.assertEqual(1, result.returncode, result.stderr)
                self.assertNotIn("witness.sh: OK", result.stdout)
                self.assertFalse(self.marker.exists())

    def test_changed_file_cannot_reach_the_witness(self):
        self.target.write_text("changed witness input\n")
        for shell in SHELLS:
            with self.subTest(shell=shell):
                result = self.run_command(shell)
                self.assertEqual(1, result.returncode, result.stderr)
                self.assertIn("target.txt: FAILED", result.stdout)
                self.assertFalse(self.marker.exists())

    def test_witness_refusal_status_is_preserved(self):
        self.witness.write_text("exit 23\n")
        self.seal()
        self.command = subprocess.check_output(
            ["/bin/bash", RENDERER, self.capsule], text=True
        ).strip()
        for shell in SHELLS:
            with self.subTest(shell=shell):
                result = self.run_command(shell)
                self.assertEqual(23, result.returncode, result.stderr)
                self.assertIn("witness.sh: OK", result.stdout)
                self.assertFalse(self.marker.exists())


if __name__ == "__main__":
    try:
        bash = subprocess.check_output(["/bin/bash", "--version"], text=True)
        subprocess.run(["/bin/zsh", "--version"], stdout=subprocess.DEVNULL, check=True)
    except (OSError, subprocess.SubprocessError):
        print("UNAVAILABLE stock macOS Bash and zsh are required.", file=sys.stderr)
        sys.exit(77)
    if sys.platform != "darwin" or platform.machine() != "arm64" or "version 3.2." not in bash:
        print("UNAVAILABLE ordinary ARM64 macOS with stock Bash 3.2 is required.", file=sys.stderr)
        sys.exit(77)
    unittest.main(verbosity=2)
