"""Exercise the public connection source on two migrated, disposable PostgreSQL databases."""
from pathlib import Path
import unittest

from test_t05_postgresql import DisposablePostgreSqlFixture


class V05Checkouts(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v05/runtime-checkouts"

    @classmethod
    def prepare_databases(cls):
        for db, prefix in (("engineering_orchestrator_test", "orchestrator_test"),
                           ("orchestrix_test", "orchestrix_test")):
            cls.create_database(db, prefix + "_owner", prefix + "_migrator", prefix)
        project = Path(__file__).with_name("V05Checkouts") / "V05Checkouts.csproj"
        artifacts = cls.root / "artifacts"
        cls.command("dotnet", "build", str(project), "--artifacts-path", str(artifacts),
                    "--disable-build-servers", "-m:1")
        cls.dll = artifacts / "bin/V05Checkouts/debug/V05Checkouts.dll"

    def test_pooled_checkout_preserves_schema_authority(self):
        result = self.command("dotnet", str(self.dll), "--disposable-test-cluster", str(self.port),
                              data=self.password + "\n")
        self.assertIn("V05 concurrent checkouts verified both lineages", result.stdout)
