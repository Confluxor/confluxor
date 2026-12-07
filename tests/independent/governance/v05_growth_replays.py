"""Focused growth scorer regression. Run directly with python3 -I -B."""
import runpy
import sqlite3
import unittest
from pathlib import Path
from types import SimpleNamespace


growth = runpy.run_path(str(Path(__file__).resolve().parents[3] / "benchmarks/scheduling_growth.py"))


class ReplayProjection(unittest.TestCase):
    def setUp(self):
        self.db = sqlite3.connect(":memory:")
        self.addCleanup(self.db.close)
        self.db.execute("ATTACH DATABASE ':memory:' AS observability")
        self.db.execute("CREATE TABLE observability.operational_events(workspace_id, job_id, kind, state)")
        self.tenants = [f"{i:08x}-0005-0001-0000-000000000000" for i in range(2)]
        self.control_jobs = ["fffffffe", "ffffffff"]
        self.measured_jobs = ["fffffff6", "fffffff5"]

    def event(self, tenant, job, kind="security-decision", state=8):
        self.db.execute("INSERT INTO observability.operational_events VALUES(?, ?, ?, ?)",
                        (self.tenants[tenant], job+"-0001-0001-0000-000000000000", kind, state))

    def sql(self, database, query):
        self.assertEqual(database, "orchestrix_test")
        rows = self.db.execute(query)
        return SimpleNamespace(stdout="\n".join("|".join(map(str, row)) for row in rows))

    def check(self, measured=False):
        expected = [f"{tenant}|{job}-0001-0001-0000-000000000000|1"
                    for tenant, job in zip(self.tenants, self.measured_jobs)] if measured else []
        growth["check_replay_projection"](self, expected)

    def test_control_then_measured_in_both_tenants_at_all_history_sizes(self):
        for size in growth["SIZES"]:
            with self.subTest(size=size):
                self.db.execute("DELETE FROM observability.operational_events")
                for i in range(size):
                    self.event(i % 2, f"{i+1:08x}", "settlement", 5)
                for tenant, job in enumerate(self.control_jobs):
                    self.event(tenant, job)
                self.check()
                for tenant, job in enumerate(self.measured_jobs):
                    self.event(tenant, job)
                self.check(measured=True)

    def test_missing_duplicate_foreign_or_unexpected_replays_fail(self):
        correct = list(enumerate(self.control_jobs)) + list(enumerate(self.measured_jobs))
        for label, rows in (
                ("missing control", correct[1:]), ("missing measured", correct[:-1]),
                ("duplicate control", correct + correct[:1]), ("duplicate measured", correct + correct[-1:]),
                ("foreign tenant", correct[:-1] + [(0, self.measured_jobs[1])]),
                ("unrelated replay", correct + [(0, "00000001")])):
            with self.subTest(fault=label):
                self.db.execute("DELETE FROM observability.operational_events")
                for tenant, job in rows:
                    self.event(tenant, job)
                with self.assertRaises(growth["GrowthInvariant"]):
                    self.check(measured=True)


if __name__ == "__main__":
    unittest.main()
