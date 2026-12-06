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

    def test_hydration_requires_an_exact_job_or_explicit_job_array(self):
        prefix = "SELECT job_id, lease_epoch, account_id, reserved_amount, held_amount, actual_amount FROM accounting.resource_reservations"
        for suffix, expected in ((" WHERE job_id=ANY($1)", True), (" WHERE job_id = $1", True), (" LIMIT 1", False)):
            row = self.plan("resource_reservations", 1, schema="accounting")
            row[13] = row[13].replace("SELECT payload FROM fixture", prefix + suffix)
            report = growth.summarize_plans([self.row("statement: " + prefix), row], "growth-empty-0")
            self.assertEqual(expected, report["dataQueries"][0]["identityBoundHydration"])

    def test_mutation_attribution_compares_each_shape_and_requires_an_audit_only_replay(self):
        import copy
        def sample(action):
            return {"explicitTransactions": 2, "commits": 1, "rollbacks": 1, "sqlStatements": 9, "plannedStatements": 5,
                    "writeStatements": 2, "writeTargets": [["Insert","observability","operational_streams"],
                    ["Insert","observability","operational_events"]], "dataQueries": [
                        {"shape": "bounded-job", "returned": 1, "relations": ["scheduled_jobs"]},
                        {"shape": "balance-totals", "returned": 3, "relations": ["resource_reservations"]}]}
        baseline = {f"{op}-{tenant}":sample(op) for op in growth.MUTATIONS for tenant in (0,1)}
        growth.check_mutations(baseline, baseline)
        for fault in ("extra-roundtrip", "offsetting-rows", "write-on-replay", "ledger-target", "missing-evidence", "wrong-shape", "missing-tenant", "unbounded-hydration", "over-budget"):
            candidate = copy.deepcopy(baseline)
            case = candidate["renew-1"]
            if fault == "extra-roundtrip":
                case["sqlStatements"] += 1
            elif fault == "offsetting-rows":
                case["dataQueries"][0]["returned"] += 1
                case["dataQueries"][1]["returned"] -= 1
            elif fault == "write-on-replay":
                candidate["replay-0"]["writeStatements"] = 1
            elif fault == "ledger-target":
                candidate["replay-1"]["writeTargets"][0] = ["Update","orchestration","scheduler_state"]
            elif fault == "missing-evidence":
                candidate["replay-0"]["writeTargets"] = []
            elif fault == "wrong-shape":
                case["dataQueries"][0]["shape"] = "unbounded"
            elif fault == "unbounded-hydration":
                case["dataQueries"][0]["identityBoundHydration"] = False
            elif fault == "missing-tenant":
                del candidate["dispatch-1"]
            else:
                candidate["recover-0"]["dataQueries"][1]["returned"] = 7
            with self.subTest(fault=fault), self.assertRaises(AssertionError):
                growth.check_mutations(candidate, candidate if fault=="over-budget" else baseline)

    def test_missing_runtime_profiles_never_pass_as_empty(self):
        with self.assertRaisesRegex(AssertionError, "no statement/plan"):
            growth.summarize_plans(self.report(), "missing-process")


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


class BenchmarkProgressTests(unittest.TestCase):
    def test_progress_rejects_unexpected_fields_labels_and_values(self):
        from benchmark_progress import Progress, PREFIX, parse_progress
        base = Progress("paired", order="on-first", arm="off", requiredWorkflows=100, completedWorkflows=0).event()
        self.assertEqual(parse_progress(PREFIX + json.dumps(base)), base)
        for invalid in ({"phase": "sensitive-input"}, {"arm": ["on"]}, {"secret": "token"},
                        {"elapsedSeconds": float("nan")}, {"completedWorkflows": 101},
                        {"completedWorkflows": 0.5}, {"workers": True},
                        {"lastActivityUtc": "secret"}, {"lastActivityUtc": "2026-02-31T00:00:00Z"}):
            with self.subTest(invalid=invalid):
                self.assertIsNone(parse_progress(PREFIX + json.dumps({**base, **invalid})))
        self.assertIsNone(parse_progress("arbitrary " + json.dumps(base)))
        self.assertIsNone(parse_progress(PREFIX + "[]"))

    def test_growth_progress_reports_only_monotonic_committed_batches(self):
        from benchmark_progress import Progress
        from tempfile import TemporaryDirectory
        with TemporaryDirectory() as directory:
            progress = Progress("growth", phase="seed", historySize=0, requiredHistorySize=1000)
            progress.seed_counter = Path(directory) / "committed"
            self.assertEqual(progress.event()["historySize"], 0)
            for contents, expected in (("100", 100), ("0", 100), ("1001", 100), ("token", 100), ("1000", 1000)):
                progress.seed_counter.write_text(contents)
                self.assertEqual(progress.event()["historySize"], expected)

    def test_waiting_stall_completion_and_failure_are_distinct(self):
        from benchmark_progress import Progress, parse_progress
        from contextlib import redirect_stdout
        from io import StringIO
        output = StringIO()
        with redirect_stdout(output), Progress("paired", requiredWorkflows=100, completedWorkflows=0) as progress:
            progress.update(phase="idle", state="waiting")
            progress.update(phase="load", state="executing")
            progress.last_activity -= 61
            self.assertEqual(progress.event()["state"], "stalled")
            progress.completed()
            self.assertEqual(progress.event()["completedWorkflows"], 1)
            self.assertEqual(progress.event()["state"], "executing")
        states = [parse_progress(line)["state"] for line in output.getvalue().splitlines()]
        self.assertEqual(states, ["executing", "waiting", "executing", "completed"])
        output = StringIO()
        with redirect_stdout(output), self.assertRaises(AssertionError), Progress("growth"):
            raise AssertionError("sensitive exception detail")
        self.assertEqual(parse_progress(output.getvalue().splitlines()[-1])["state"], "failed")
        self.assertNotIn("sensitive", output.getvalue())


if __name__ == "__main__":
    unittest.main()
