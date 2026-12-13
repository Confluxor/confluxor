"""Check the cryptographic inventory's exact Roslyn inputs and approval boundary."""
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[3]
TOOL = ROOT / "tools/CryptoInventory"
SOURCE = """using System.Security.Cryptography;

internal static class InventoryFixture
{
    internal static byte[] Hash()
    {
#if SELECT_SHA256
        return SHA256.HashData("exact-compiler-canary"u8);
#else
        return SHA512.HashData("exact-compiler-canary"u8);
#endif
    }
#if SELECT_UNRESOLVED
    internal static ExactCompilerUnresolved CheckMissingReference() => new();
#endif
}
"""
SURFACES = {"source-symbol", "artifact-type-reference", "dependency",
            "runtime-capability", "runtime-implementation"}
MANIFEST = "compiler.json"
POLICY = "policy.json"


def digest(data):
    return hashlib.sha256(data).hexdigest()


def location(path):
    return "sha256-" + digest(path.encode())


def mechanism(api):
    return location("System.Security.Cryptography." + api + ".HashData")


class ExactCompilerInventory(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.scratch = tempfile.TemporaryDirectory(prefix="confluxor-exact-compiler-")
        cls.addClassCleanup(cls.scratch.cleanup)
        cls.root = Path(cls.scratch.name).resolve(strict=True)
        project = cls.root / "InventoryFixture.csproj"
        project.write_text("""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <DefineConstants>$(DefineConstants);SELECT_SHA256</DefineConstants>
  </PropertyGroup>
</Project>
""")
        (cls.root / "InventoryFixture.cs").write_text(SOURCE)
        cls.sdk("build", str(TOOL / "CryptoInventory.csproj"), "-c", "Release", "-m:1", "--nologo")
        cls.binary = TOOL / "bin/Release/net10.0/CryptoInventory.dll"
        output = cls.sdk("msbuild", str(project), "-restore", "-target:Build", "-maxcpucount:1", "-nologo",
                         "-getItem:ReferencePathWithRefAssemblies", "-getProperty:DefineConstants,LangVersion")
        metadata = json.loads(output[output.index("{"):])
        cls.define = metadata["Properties"]["DefineConstants"].split(";")
        cls.lang = metadata["Properties"]["LangVersion"]
        cls.refs = []
        for item in metadata["Items"]["ReferencePathWithRefAssemblies"]:
            path = Path(item["FullPath"])
            staged = cls.root / "refs" / path.name
            staged.parent.mkdir(exist_ok=True)
            if staged.exists():
                raise RuntimeError("Exact SDK reference input must have a unique fixture basename.")
            shutil.copyfile(path, staged)
            cls.refs.append(staged.relative_to(cls.root).as_posix())
        if "SELECT_SHA256" not in cls.define or not cls.refs:
            raise RuntimeError("SDK build did not provide an exact compiler profile for the fixture.")
        cls.artifact = "bin/Debug/net10.0/InventoryFixture.dll"
        cls.assets = "obj/project.assets.json"
        cls.dependencies = "bin/Debug/net10.0/InventoryFixture.deps.json"

    @classmethod
    def sdk(cls, *arguments):
        return subprocess.run(["dotnet", *arguments], cwd=cls.root, text=True,
                              capture_output=True, timeout=150, check=True).stdout

    def setUp(self):
        self.source = self.root / "InventoryFixture.cs"
        self.source.write_text(SOURCE)
        self.manifest = self.root / MANIFEST
        self.policy = self.root / POLICY
        self.set_compiler()
        self.authorize([])

    def set_compiler(self, *, define=None, references=None):
        payload = dict(version=1, assemblyName="InventoryFixture", outputType="Library", languageVersion=self.lang,
                       nullable="enable", allowUnsafe=False, checkOverflow=False,
                       define=self.define if define is None else define,
                       references=self.refs if references is None else references)
        self.manifest.write_text(json.dumps(payload, sort_keys=True))

    def authorize(self, rows):
        self.policy.write_text(json.dumps({"version": 1, "exceptions": [
            {"findingSha256": row["id"], "expiresAt": "2099-01-01T00:00:00Z"} for row in rows]}))
        self.pin = digest(self.policy.read_bytes())

    def run_scan(self, status, *, source="InventoryFixture.cs"):
        command = ["dotnet", str(self.binary), str(self.root), str(self.policy), self.pin,
                   "--compiler-manifest", MANIFEST, source, self.artifact, self.assets, self.dependencies]
        result = subprocess.run(command, capture_output=True, text=True, timeout=30)
        self.assertEqual(status, result.returncode, result.stderr)
        for marker in ("exact-compiler-canary", "ExactCompilerUnresolved", "InventoryFixture.cs", str(self.root)):
            self.assertNotIn(marker, result.stdout + result.stderr)
        return json.loads(result.stdout) if result.stdout else None

    def source_mechanisms(self, report):
        return {row["finding"]["mechanism"] for row in report["findings"]
                if row["finding"]["surface"] == "source-symbol"}

    def test_exact_compiler_and_distribution_inputs(self):
        report = self.run_scan(1)
        self.assertEqual(report, self.run_scan(1))
        self.assertEqual(0, report["unresolvedCompilerErrors"])
        self.assertEqual(SURFACES, {row["finding"]["surface"] for row in report["findings"]})
        self.assertEqual({mechanism("SHA256")}, self.source_mechanisms(report))
        expected_inputs = [MANIFEST, self.source.name, self.artifact, self.assets, self.dependencies, *self.refs]
        self.assertEqual({location(path): digest((self.root / path).read_bytes()) for path in expected_inputs},
                         report["inputs"])
        artifact_rows = [row["finding"] for row in report["findings"]
                         if row["finding"]["surface"] == "artifact-type-reference"]
        self.assertTrue(any(row["mechanism"] == "System.Security.Cryptography.SHA256" and
                            row["inputSha256"] == digest((self.root / self.artifact).read_bytes()) for row in artifact_rows))
        self.authorize(report["findings"])
        self.assertTrue(all(row["approved"] for row in self.run_scan(0)["findings"]))

    def test_preprocessor_switch_keeps_binary_and_source_distinct(self):
        baseline = self.run_scan(1)
        self.authorize(baseline["findings"])
        self.set_compiler(define=[value for value in self.define if value != "SELECT_SHA256"])
        switched = self.run_scan(1)
        self.assertEqual(0, switched["unresolvedCompilerErrors"])
        self.assertEqual({mechanism("SHA512")}, self.source_mechanisms(switched))
        self.assertNotEqual(baseline["inputs"][location(MANIFEST)], switched["inputs"][location(MANIFEST)])
        self.assertEqual(baseline["inputs"][location(self.artifact)], switched["inputs"][location(self.artifact)])
        unapproved = [row["finding"] for row in switched["findings"] if not row["approved"]]
        self.assertTrue(unapproved)
        self.assertTrue(all(row["surface"] == "source-symbol" and row["mechanism"] == mechanism("SHA512")
                            for row in unapproved))

    def test_current_finding_approvals_cannot_cover_compiler_errors(self):
        self.set_compiler(define=[*self.define, "SELECT_UNRESOLVED"])
        unresolved = self.run_scan(1)
        self.assertGreater(unresolved["unresolvedCompilerErrors"], 0)
        self.authorize(unresolved["findings"])
        still_blocked = self.run_scan(1)
        self.assertEqual(unresolved["unresolvedCompilerErrors"], still_blocked["unresolvedCompilerErrors"])
        self.assertTrue(still_blocked["findings"])
        self.assertTrue(all(row["approved"] for row in still_blocked["findings"]))

    def test_redirected_and_duplicate_compiler_references_refuse_before_report(self):
        self.addCleanup((self.root / "reference-alias.dll").unlink, missing_ok=True)
        (self.root / "reference-alias.dll").symlink_to(self.root / self.refs[0])
        self.set_compiler(references=["reference-alias.dll", *self.refs[1:]])
        self.assertIsNone(self.run_scan(2))
        self.set_compiler(references=[*self.refs, self.refs[0]])
        self.assertIsNone(self.run_scan(2))


def load_tests(loader, tests, pattern):
    return loader.loadTestsFromTestCase(ExactCompilerInventory)


if __name__ == "__main__":
    unittest.main()
