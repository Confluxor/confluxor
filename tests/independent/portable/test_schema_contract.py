"""Keep both migration lineages on the same baseline application schema."""
from pathlib import Path
import hashlib
import unittest

SQL = (Path(__file__).resolve().parents[3] /
       "src/Orchestrix.Persistence.PostgreSql/Migrations/Sql")


class PortableSchemaContract(unittest.TestCase):
    def test_portable_migration_bytes(self):
        expected = {
            "portable.1001__initial_schemas.sql": "66a6824688eb62456c9aa3edb289a3bf0a6a84839e62d81681c4b059e2d9964e",
            "portable.1002__execution_persistence.sql": "6cc6f38a19835af29d4fc2366bd587799372d5a9b5135dfd10e7c98b4be6bae3",
        }
        for name, checksum in expected.items():
            self.assertEqual(hashlib.sha256((SQL / name).read_bytes()).hexdigest(), checksum, name)

    def test_application_ddl_matches_legacy(self):
        self.assertEqual(self.application_ddl("2__execution_persistence.sql"),
                         self.application_ddl("portable.1002__execution_persistence.sql"))

    def test_persistence_grants_match_legacy(self):
        anchor = "    REVOKE ALL ON FUNCTION orchestration.guard_execution_transition()"
        legacy = (SQL / "2__execution_persistence.sql").read_text(encoding="utf-8")
        portable = (SQL / "portable.1002__execution_persistence.sql").read_text(encoding="utf-8")
        self.assertEqual(legacy[legacy.index(anchor):], portable[portable.index(anchor):])

    @staticmethod
    def application_ddl(name):
        content = (SQL / name).read_text(encoding="utf-8")
        return content[content.index("CREATE TABLE orchestration.projects"):content.index("DO $privileges$")]


if __name__ == "__main__":
    unittest.main(verbosity=2)
