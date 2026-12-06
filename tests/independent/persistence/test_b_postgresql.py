"""Run the original B scheduler and accounting groups on fresh isolated databases."""
import importlib.util
import json
from pathlib import Path
import unittest

HELPER = Path(__file__).with_name("test_t05_postgresql.py")
spec = importlib.util.spec_from_file_location("v02_disposable_postgresql", HELPER)
helpers = importlib.util.module_from_spec(spec)
spec.loader.exec_module(helpers)


class FreshSchedulingDatabase(helpers.DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v02/b-postgresql"

    @classmethod
    def prepare_databases(cls):
        for database, prefix in (("engineering_orchestrator_test", "orchestrator_test"),
                                 ("orchestrix_test", "orchestrix_test")):
            cls.create_database(database, prefix + "_owner", prefix + "_migrator", prefix)
        artifacts = cls.root / "artifacts"
        cls.command("dotnet", "build", str(helpers.ROOT / "tools/OrchestrixHost/projects/PortableEntryPoint.csproj"),
                    "--artifacts-path", str(artifacts), "-p:PortableEntryPoint=tests/MilestoneBDatabaseChecks.cs",
                    "--disable-build-servers", "-m:1", "-p:UseSharedCompilation=false", "-p:NuGetAudit=true",
                    "-p:NuGetAuditMode=all")
        cls.dll = artifacts / "bin/PortableEntryPoint/debug/MilestoneBDatabaseChecks.dll"

    def test_both_lineages_and_queue_effects(self):
        credentials = json.dumps({"Migrator": self.password, "Runtime": self.password})
        result = self.command("dotnet", str(self.dll), "--fresh-isolated-test", str(self.port), data=credentials + "\n")
        self.assertIn("Milestone B database checks: 23 passed, 0 failed, 0 skipped.", result.stdout)
        groups = [line for line in result.stdout.splitlines() if line.startswith("BDB PASS ")]
        self.assertEqual(23, len(set(groups)))
        for lineage in ("Legacy", "PortableV1"):
            self.assertIn(f"BDB PASS {lineage}/IndependentRowLocksAndConfirmedSerializationAbort", groups)
        print("B database groups: 20 isolated groups and 3 shared offline cases passed.")
