"""Exercise the portable runner boundaries without invoking an SDK or a provider."""

import hashlib
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[3]
HOST = Path("tools/OrchestrixHost")


def file_state(root):
    return {
        path.relative_to(root): (hashlib.sha256(path.read_bytes()).digest(), path.stat().st_mode)
        for path in root.rglob("*") if path.is_file()
    }


class PortableRunnerSourcePreservation(unittest.TestCase):
    def check_runner(self, runner, arguments, source, build_exit, run_exit):
        with tempfile.TemporaryDirectory(prefix="portable-runner-fixture-") as directory:
            checkout = Path(directory).resolve()
            script = checkout / runner
            script.parent.mkdir()
            shutil.copyfile(ROOT / runner, script)

            project = HOST / "projects/PortableEntryPoint.csproj"
            sources = [
                source, "DeploymentConfiguration.cs", "HostComposition.cs",
                "DatabaseCredentials.cs", "verification/NativeInferenceFixture.cs",
            ]
            for relative in (project, *(HOST / name for name in sources)):
                path = checkout / relative
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(f"synthetic source for {relative}\n".encode())

            baseline = file_state(checkout)
            scratch = None
            invoked = []
            stem = Path(source).stem

            def fake_dotnet(command, *, cwd, env, **options):
                nonlocal scratch
                self.assertEqual(cwd, checkout)
                self.assertEqual(file_state(checkout), baseline)
                self.assertEqual(command[0], "fake-dotnet")
                if command[1:] == ["--version"]:
                    invoked.append("version")
                    return subprocess.CompletedProcess(command, 0, stdout="10.0.404\n")
                if command[1] == "build":
                    invoked.append("build")
                    self.assertEqual(Path(command[2]), checkout / project)
                    self.assertIn(f"-p:PortableEntryPoint={source}", command)
                    scratch = Path(command[command.index("--artifacts-path") + 1])
                    self.assertTrue(scratch.is_dir())
                    self.assertNotIn(checkout, scratch.parents)
                    (scratch / "obj").mkdir()
                    (scratch / "obj" / "partial").write_bytes(b"generated intermediate")
                    return subprocess.CompletedProcess(command, build_exit)
                self.assertIsNotNone(scratch, "Expected a conventional build before execution")
                expected = scratch / "bin/PortableEntryPoint/debug" / f"{stem}.dll"
                self.assertEqual(Path(command[1]), expected)
                self.assertEqual(command[2:], ["check"] if arguments == ["check"] else [])
                invoked.append("execute")
                return subprocess.CompletedProcess(command, run_exit)

            main = runpy.run_path(str(script))["main"]
            with patch.object(sys, "argv", [str(script), *arguments]), \
                    patch.object(shutil, "which", return_value="fake-dotnet"), \
                    patch.object(subprocess, "run", side_effect=fake_dotnet):
                self.assertEqual(main(), build_exit or run_exit)

            expected_calls = ["version"] if runner == "scripts/check-portable.py" else []
            expected_calls += ["build"] if build_exit else ["build", "execute"]
            self.assertEqual(invoked, expected_calls)
            self.assertEqual(file_state(checkout), baseline)
            self.assertIsNotNone(scratch)
            self.assertFalse(scratch.exists(), "Temporary build artifacts survived runner cleanup")

    def test_sources_and_cleanup_after_successful_build_and_execution(self):
        self.check_outcomes(0, 0)

    def test_sources_and_cleanup_after_failed_build(self):
        self.check_outcomes(19, 0)

    def test_sources_and_cleanup_after_failed_execution(self):
        self.check_outcomes(0, 23)

    def check_outcomes(self, build_exit, run_exit):
        for runner, arguments, source in (
            ("scripts/check-portable.py", ["check"], "OrchestrixHost.cs"),
            ("scripts/check-portable.py", ["tests"], "verification/MilestonePChecks.cs"),
            ("scripts/check-portable-p2.py", [], "tests/SyntheticChecks.cs"),
        ):
            with self.subTest(runner=runner, arguments=arguments):
                self.check_runner(runner, arguments, source, build_exit, run_exit)


if __name__ == "__main__":
    unittest.main(verbosity=2)
