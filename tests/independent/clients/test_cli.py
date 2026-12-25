"""Standalone CLI contract and clean local tool-install verification; no server or inference."""
from pathlib import Path
import os
import json
import subprocess
import tempfile
import unittest
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[3]


class CliTests(unittest.TestCase):
    def test_client_contract(self):
        result = subprocess.run(["dotnet", "run", "--project", str(ROOT / "tests/independent/clients/CliChecks.csproj")],
                                cwd=ROOT, text=True, capture_output=True, timeout=180)
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertIn("CLI checks: 59 passed; 0 failed.", result.stdout)
        self.assertIn("CLI publication deadline checks: 5 passed; 0 failed.", result.stdout)
        self.assertIn("CLI subscription input limit checks: 8 passed; 0 failed.", result.stdout)

    def test_clean_tool_install(self):
        with tempfile.TemporaryDirectory(prefix="confluxor-cli-") as directory:
            base = Path(directory)
            packages, installed = base / "packages", base / "installed"
            result = subprocess.run(["dotnet", "pack", str(ROOT / "tools/ConfluxorCli/ConfluxorCli.csproj"),
                                     "--output", str(packages)], cwd=ROOT, text=True, capture_output=True, timeout=180)
            self.assertEqual(0, result.returncode, result.stdout + result.stderr)
            config = ET.Element("configuration")
            sources = ET.SubElement(config, "packageSources")
            ET.SubElement(sources, "clear")
            ET.SubElement(sources, "add", {"key": "local", "value": str(packages)})
            config_file = base / "NuGet.Config"
            ET.ElementTree(config).write(config_file, encoding="unicode")
            result = subprocess.run(["dotnet", "tool", "install", "Confluxor.Engineer.Cli", "--version", "0.1.0",
                                     "--tool-path", str(installed), "--configfile", str(config_file)],
                                    cwd=base, text=True, capture_output=True, timeout=180)
            self.assertEqual(0, result.returncode, result.stdout + result.stderr)
            executable = installed / ("confluxor.exe" if os.name == "nt" else "confluxor")
            result = subprocess.run([str(executable), "help"], cwd=base, text=True, capture_output=True, timeout=30)
            self.assertEqual(0, result.returncode, result.stdout + result.stderr)
            self.assertIn("candidate", result.stdout)
            result = subprocess.run([str(executable), "--origin", "https://unreachable.invalid/", "--workspace",
                                     "11111111-1111-4111-8111-111111111111", "--token-stdin", "--json",
                                     "candidate", "approve", "22222222-2222-4222-8222-222222222222",
                                     "33333333-3333-4333-8333-333333333333"], cwd=base, input="", text=True,
                                    capture_output=True, timeout=5)
            self.assertEqual(5, result.returncode, result.stdout + result.stderr)
            self.assertIn("interactive-approval-required", result.stdout)
            for origin in ("http://invalid.example/", "https://management.example/"):
                result = subprocess.run([str(executable), "--origin", origin, "--workspace",
                                         "11111111-1111-4111-8111-111111111111", "--token-stdin", "--json", "balance"],
                                        cwd=base, input="", text=True, capture_output=True, timeout=5)
                self.assertEqual(2, result.returncode)
                self.assertEqual(1, json.loads(result.stdout)["version"])
            self.assertFalse(list(installed.rglob("Confluxor.Worker.dll")))
            self.assertFalse(list(installed.rglob("Confluxor.Core.dll")))
            self.assertFalse(list(installed.rglob("*.html")))


if __name__ == "__main__":
    unittest.main(verbosity=2)
