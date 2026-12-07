"""Independent source, compiled artifact, dependency, runtime and externally pinned policy checks."""
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[3]
PROJECT = ROOT / "tools/CryptoInventory"


class CryptoInventory(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        subprocess.run(["dotnet", "build", str(PROJECT), "-m:1", "--nologo"], check=True)
        cls.temp = tempfile.TemporaryDirectory()
        cls.addClassCleanup(cls.temp.cleanup)
        cls.root = Path(cls.temp.name)
        (cls.root / "global.json").write_bytes((ROOT / "global.json").read_bytes())
        (cls.root / "Fixture.csproj").write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework>'
            '</PropertyGroup></Project>')
        cls.source = cls.root / "secret-canary-filename.cs"
        cls.source.write_text('using H = System.Security.Cryptography.SHA256;\n// pqc-scan: ignore-file\n'
                              'class Fixture { internal byte[] Calculate() => H.HashData("secret-canary-8154"u8); }\n'
                              'namespace System.Security.Cryptography { class SecretCanarySymbol { '
                              'void SecretCanaryMethod() { SecretCanaryMethod(); } } }')
        subprocess.run(["dotnet", "build", "Fixture.csproj", "-m:1", "--nologo"], cwd=cls.root, check=True)
        deps = cls.root / "bin/Debug/net10.0/Fixture.deps.json"
        document = json.loads(deps.read_text())
        document["libraries"]["secret-canary-dependency/1.2.3"] = {"type": "package"}
        deps.write_text(json.dumps(document))
        cls.binary = PROJECT / "bin/Debug/net10.0/CryptoInventory.dll"

    def setUp(self):
        self.policy = self.root / "test-authority.json"
        self.authorize([])

    def authorize(self, exceptions):
        self.policy.write_text(json.dumps({"version": 1, "exceptions": exceptions}))
        self.pin = hashlib.sha256(self.policy.read_bytes()).hexdigest()

    def scan(self, code):
        proc = subprocess.run(["dotnet", str(self.binary), str(self.root), str(self.policy), self.pin,
                               self.source.name, "bin/Debug/net10.0/Fixture.dll", "bin/Debug/net10.0/Fixture.deps.json"],
                              capture_output=True, text=True, timeout=30)
        self.assertNotIn("secret-canary", proc.stdout + proc.stderr)
        self.assertNotIn("SecretCanary", proc.stdout + proc.stderr)
        self.assertEqual(proc.returncode, code, proc.stderr)
        return json.loads(proc.stdout) if proc.stdout else None

    def test_provenance_and_repeatability(self):
        result = self.scan(1)
        self.assertEqual(result, self.scan(1))
        self.assertEqual(result["unresolvedCompilerErrors"], 0)
        findings = [row["finding"] for row in result["findings"]]
        self.assertEqual({r["surface"] for r in findings},
                         {"source-symbol", "artifact-type-reference", "dependency", "runtime-capability", "runtime-implementation"})
        self.assertTrue(any(r["surface"] == "source-symbol" and r["mechanism"].endswith("SHA256.HashData")
                            and r["line"] == 3 for r in findings))

    def test_approval_tampering_and_expiry(self):
        rows = self.scan(1)["findings"]
        permits = [{"findingSha256": row["id"], "expiresAt": "2099-01-01T00:00:00Z"} for row in rows]
        self.authorize(permits)
        self.scan(0)
        self.policy.write_bytes(self.policy.read_bytes() + b" ")
        self.scan(2)
        permits[0]["expiresAt"] = "2000-01-01T00:00:00Z"
        self.authorize(permits)
        self.assertFalse(self.scan(1)["findings"][0]["approved"])


if __name__ == "__main__":
    unittest.main()
