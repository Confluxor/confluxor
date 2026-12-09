"""Use the actual scheduler writer with a disposable PostgreSQL and strict HTTPS peer."""
import importlib.util
import os
from pathlib import Path
import sys
import tempfile
import unittest

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[3]
sys.path.insert(0, str(ROOT / "tests/independent/persistence"))
from test_t05_postgresql import DisposablePostgreSqlFixture

spec = importlib.util.spec_from_file_location("work_source_hybrid_wire", HERE / "test_hybrid_loopback.py")
wire = importlib.util.module_from_spec(spec)
spec.loader.exec_module(wire)


class NativeHybridWorkSource(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v06/work-source-hybrid"
    extra_tools = ("openssl",)

    @classmethod
    def prepare_databases(cls):
        cls.create_database("engineering_orchestrator_test", "orchestrator_test_owner",
                            "orchestrator_test_migrator", "orchestrator_test")
        cls.create_database("orchestrix_test", "orchestrix_test_owner", "orchestrix_test_migrator", "orchestrix_test")
        cls.command("dotnet", "build", "-m:1", "--nologo", str(HERE / "SourceInvocation.csproj"))

    def check_lineage(self, lineage):
        library = Path(os.environ["ORCHESTRIX_HYBRID_CURL_LIBRARY"]).resolve(strict=True)
        with tempfile.TemporaryDirectory(prefix="native-source-tls-", dir=self.root) as directory:
            for case, connections, writes in (("jira", 1, 1), ("between", 2, 1), ("actor", 1, 0)):
                case_root = Path(directory).resolve() / case
                case_root.mkdir(mode=0o700)
                wire.fixture(case_root, self.tools["openssl"],
                    HERE / "bin/Debug/net10.0/Orchestrix.Workflows.Tests.dll",
                    library, case, connections, writes, native=(lineage, self.port, self.password))

    def test_legacy_work_source_hybrid_invocation(self):
        self.check_lineage("legacy")

    def test_portable_work_source_hybrid_invocation(self):
        self.check_lineage("portable")


if __name__ == "__main__":
    unittest.main()
