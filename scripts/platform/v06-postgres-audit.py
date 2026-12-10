"""Exercise the delivered audit assertions on a private physical PostgreSQL cluster."""
import re
import sys
import unittest
from pathlib import Path

checkout = Path.cwd()
kind, lineage = sys.argv[1:]
sys.path.insert(0, str(checkout / "tests/independent/persistence"))
from test_t05_postgresql import DisposablePostgreSqlFixture

project, summary = {
    "finance": ("workspace-financial-delivery/WorkspaceFinancialDelivery", "financial delivery"),
    "workspace": ("workspace-mutation-commit/WorkspaceMutationCommit", "workspace mutation"),
}[kind]
prefix, database = {
    "legacy": ("orchestrator_test", "engineering_orchestrator_test"),
    "portable": ("orchestrix_test", "orchestrix_test"),
}[lineage]


class PhysicalAudit(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = f"v06/audit-{kind}-{lineage}"

    @classmethod
    def prepare_databases(cls):
        cls.create_database(database, prefix + "_owner", prefix + "_migrator", prefix)
        source = checkout / "tests/independent/governance" / (project + ".csproj")
        artifacts = cls.root / "audit-artifacts"
        cls.command("dotnet", "build", str(source), "--artifacts-path", str(artifacts),
                    "--disable-build-servers", "-m:1", "-c", "Release")
        cls.assembly = artifacts / "bin" / source.stem / "release" / "Orchestrix.Workflows.Tests.dll"

    def test_durable_audit_and_authority(self):
        output = self.command("dotnet", str(self.assembly), "native", lineage, str(self.port),
                              data=self.password + "\n").stdout
        checks = re.findall(r"^PASS .+$", output, re.M)
        self.assertEqual(len(checks), {"finance": 14, "workspace": 11}[kind])
        self.assertIn(f"Native {summary} {lineage}: {len(checks)} passed, 0 failed, 0 skipped.", output.splitlines())
        print(f"Native {summary} {lineage}: {len(checks)} predicates passed.", flush=True)


if __name__ == "__main__":
    unittest.main(argv=[sys.argv[0]], verbosity=2)
