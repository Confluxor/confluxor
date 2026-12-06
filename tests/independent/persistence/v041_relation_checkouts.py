"""Exercise concurrent Npgsql checkouts on an owned disposable PostgreSQL 17 cluster."""
import importlib.util
from pathlib import Path
import unittest

helper = Path(__file__).with_name("test_t05_postgresql.py")
spec = importlib.util.spec_from_file_location("relation_checkout_fixture", helper)
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)


class RelationCheckouts(fixture.DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v041/relation-checkouts"

    @classmethod
    def prepare_databases(cls):
        for database, prefix in (("engineering_orchestrator_test", "orchestrator_test"),
                                 ("orchestrix_test", "orchestrix_test")):
            cls.create_database(database, prefix + "_owner", prefix + "_migrator", prefix)
        project = Path(__file__).with_name("RelationResults") / "RelationResults.csproj"
        artifacts = cls.root / "artifacts"
        cls.command("dotnet", "build", str(project), "--artifacts-path", str(artifacts),
                    "--disable-build-servers", "-m:1")
        cls.dll = artifacts / "bin/RelationResults/debug/RelationResults.dll"

    def test_concurrent_checkouts_and_privilege_drift_in_a_reused_pool(self):
        result = self.command("dotnet", str(self.dll), "--disposable-test-cluster", str(self.port),
                              data=self.password + "\n")
        self.assertIn("Portable pool rejected drift and recovered.", result.stdout)


if __name__ == "__main__":
    unittest.main()
