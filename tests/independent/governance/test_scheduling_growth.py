"""Structural scorer checks; all input is synthetic PostgreSQL CSV/JSON."""
import importlib.util
import json
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[3]
spec = importlib.util.spec_from_file_location("growth", ROOT / "benchmarks/scheduling_growth.py")
growth = importlib.util.module_from_spec(spec)
spec.loader.exec_module(growth)


class GrowthAttribution(unittest.TestCase):
    def row(self, message, details=""):
        fields = [""] * 26
        fields[13:15] = [message, details]
        fields[22] = "growth-empty-0"
        return fields

    def plan(self, relation, rows, probe=False, schema="orchestration", node="Seq Scan"):
        query = ("SELECT EXISTS (SELECT FROM orchestration.scheduled_jobs j WHERE state=0) "
                 "FROM orchestration.scheduler_state") if probe else "SELECT payload FROM fixture"
        return self.row("duration: 0.001 ms  plan:\n" + json.dumps({
            "Query Text": query,
            "Plan": {"Node Type": node, "Actual Rows": rows, "Actual Loops": 1,
                     "Plans": [{"Node Type":"Index Scan", "Relation Name":relation, "Schema":schema}]}}))

    def report(self):
        data = [self.row("statement: BEGIN"), self.row("execute <unnamed>: SELECT allowed"),
                self.plan("pg_class",1,schema="pg_catalog"), self.row("statement: ROLLBACK"),
                self.row("execute <unnamed>: SELECT EXISTS (...)"), self.plan("scheduled_jobs",1,True),
                self.row("execute <unnamed>: SELECT EXISTS (...)"), self.plan("scheduled_jobs",1,True)]
        return data

    def test_ignores_other_process_and_separates_preflight_from_data(self):
        rows = self.report()
        other = self.row("statement: INSERT INTO fixture VALUES(1)")
        other[22] = "other-role"
        rows += [other, self.row("QUERY STATISTICS", "! 0.001500 s user, 0.002000 s system"),
                 self.row("process 100 acquired ShareLock on transaction 12 after 1.25 ms")]
        report = growth.summarize_plans(rows, "growth-empty-0")
        self.assertEqual(5,report["sqlStatements"])
        self.assertEqual(3,report["rowsReturned"])
        self.assertEqual(2,len(report["dataQueries"]))
        self.assertEqual(1,report["explicitTransactions"])
        self.assertEqual(0,report["writeStatements"])
        self.assertEqual(3.5,report["serverCpuMs"])
        self.assertEqual(1.25,report["loggedLockWaitMs"])

    def test_history_read_write_or_row_lock_fails_even_with_two_scalar_results(self):
        good = growth.summarize_plans(self.report(), "growth-empty-0")
        observed = {"empty":good,"authority":good,"checkpoint":good}
        growth.check_structural(observed)
        for extra in (self.plan("settlement_events",31,schema="accounting"),
                      self.row("statement: UPDATE orchestration.scheduler_state SET version=9"),
                      self.plan("scheduler_state",1,node="LockRows")):
            with self.subTest(extra=extra[13][:20]), self.assertRaises(AssertionError):
                growth.check_structural({**observed, "empty":growth.summarize_plans(self.report()+[extra],"growth-empty-0")})

    def test_missing_runtime_profiles_never_pass_as_empty(self):
        with self.assertRaisesRegex(AssertionError, "no statement/plan"):
            growth.summarize_plans(self.report(), "missing-process")


if __name__ == "__main__":
    unittest.main()


class ExactNativeReceiptTests(unittest.TestCase):
    def test_full_receipt_must_match_candidate_and_complete_ordered_inventory(self):
        import runpy
        from tempfile import TemporaryDirectory
        gate = runpy.run_path(str(Path(__file__).resolve().parents[3] / "scripts/verify-native-candidate.py"))
        revision = "a" * 40
        expected = ["offline", "browser", "excluded"]
        with TemporaryDirectory() as directory:
            def write(name, ids, source=revision):
                target = Path(directory) / name
                target.write_text(json.dumps({"suites": [{"id": item} for item in ids], "revision": source}))
                return target
            nested = write("nested", ["browser"])
            wrong_order = write("reordered", list(reversed(expected)))
            stale = write("stale", expected, "b" * 40)
            full = write("full", expected)
            others = [nested, wrong_order, stale]
            self.assertEqual(gate["registered_receipt"]([*others, full], expected, revision)[0], full)
            with self.assertRaises(ValueError):
                gate["registered_receipt"](others, expected, revision)
            with self.assertRaises(ValueError):
                gate["registered_receipt"]([full, write("duplicate", expected)], expected, revision)
