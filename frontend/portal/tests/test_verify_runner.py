"""Exercise the acceptance launcher without starting a browser or database."""
import importlib.util
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch


TOOLS = Path(__file__).resolve().parents[1] / "tools"
spec = importlib.util.spec_from_file_location("v061_verify", TOOLS / "verify.py")
verify = importlib.util.module_from_spec(spec)
spec.loader.exec_module(verify)


class VerificationRunner(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(prefix="v061-runner-unit-")
        self.addCleanup(folder.cleanup)
        self.evidence = Path(folder.name)
        for name, value in (("EVIDENCE", self.evidence), ("steps", {}), ("counts", {}), ("artifacts", {})):
            self.enterContext(patch.object(verify, name, value))

    def test_bound_capabilities_reference_named_pinned_cases(self):
        expectation = {"unit": {"one": 1}}
        valid = {"id":"one", "status":"bound", "caseRefs":{"unit":["one"]}}
        verify.verify_capabilities([valid, {"id":"pending","status":"backend-blocked"}], expectation)
        for bad in ({}, {"unit":["absent"]}, {"other":["one"]}, {"unit":[]}, {"unit":["one","one"]}):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                verify.verify_capabilities([{**valid,"caseRefs":bad}], expectation)
        with self.assertRaises(ValueError):
            verify.verify_capabilities([valid,valid], expectation)

        qualification = {"children":["one"], "scope":"Approved scope", "boundary":"Operator custody",
                         "missingFixtures":["Installed acceptance still needs a fixture"]}
        parent = {"id":"parent","status":"qualification-pending","qualification":qualification}
        mapped = verify.verify_capabilities([parent, valid], expectation)
        self.assertEqual({"parent": {"unpassedCases":{"unit":{"one":1}},
                                     "missingFixtures":qualification["missingFixtures"]}},
                         verify.qualification_holds(mapped, expectation, {}))
        passed = {"unit":verify.Counter({"one":1})}
        self.assertIn("parent", verify.qualification_holds(mapped, expectation, passed))
        covered = {**parent,"qualification":{**qualification,"missingFixtures":[]}}
        mapped = verify.verify_capabilities([covered, valid], expectation)
        self.assertEqual({}, verify.qualification_holds(mapped, expectation, passed))
        self.assertIn("parent", verify.qualification_holds(mapped, {"unit":{"one":2}}, passed))
        for changed in ({"children":[]}, {"children":["missing"]}, {"children":["parent"]},
                        {"children":["one","one"]}, {"missingFixtures":None}, {"missingFixtures":[""]}, {"scope":""}):
            with self.subTest(changed=changed), self.assertRaises(ValueError):
                verify.verify_capabilities([{**parent, "qualification":{**qualification, **changed}},valid], expectation)
        with self.assertRaises(ValueError):
            verify.verify_capabilities([{**parent, "status":"api-only"},valid], expectation)
        with self.assertRaises(ValueError):
            verify.verify_capabilities([{"id":"unknown","status":"not-registered"}], expectation)

    def test_case_inventory_rejects_substitution_and_lost_parameterized_cases(self):
        expected = ["one", "two", "two"]
        verify.require_exact(expected, verify.Counter(expected))
        for actual in (["one", "one", "two"], ["one", "two"], ["one", "two", "two", "three"]):
            with self.subTest(actual=actual), self.assertRaises(ValueError):
                verify.require_exact(expected, verify.Counter(actual))

    def test_browser_inventory_compares_project_and_case_independently_of_line_numbers(self):
        path = self.evidence / "browser.xml"
        path.write_text('<testsuites><testsuite hostname="firefox"><testcase classname="portal.spec.ts" name="withdrawn access"/></testsuite></testsuites>')
        case = "[firefox] › portal.spec.ts:42:7 › withdrawn access"
        verify.require_exact(verify.browser_list(case), verify.browser_junit(path))
        with self.assertRaises(ValueError):
            verify.require_exact(verify.browser_list(case.replace("firefox", "webkit")), verify.browser_junit(path))

        with self.assertRaises(ValueError):
            exact = verify.browser_junit(path)
            verify.require_exact(verify.browser_list(case), exact + exact)

    def list_browser(self, name, command, *_args, **_kwargs):
        self.assertIn("--list", command)
        self.assertIn("--reporter=list", command)
        self.assertEqual(["--project=chromium", "--project=webkit", "--project=mobile"],
                         [argument for argument in command if argument.startswith("--project=")])
        (self.evidence / (name + ".log")).write_text("Total: 7 tests in 1 file\n")
        return True

    def test_sandbox_inventory_never_launches_even_with_an_existing_pass_receipt(self):
        receipt = [{"browser": name, "status": "available"} for name in ("chromium", "webkit")]
        (self.evidence / "browser-prerequisites.json").write_text(json.dumps(receipt))
        with patch.object(verify, "step", side_effect=self.list_browser) as invoke:
            self.assertEqual(verify.NATIVE_ONLY, verify.browsers("full", verify.NATIVE_ONLY))
        invoke.assert_called_once()
        self.assertEqual({"selected": 7, "entered": 0, "passed": 0, "failed": 0, "skipped": 0, "blocked": 7},
                         verify.counts["browser"])

    def test_native_failure_stops_later_browser_lanes_but_continues_headless(self):
        with patch.object(verify, "step", return_value=True), patch.object(verify, "probe_ready", return_value=True), \
             patch.object(verify, "browsers", side_effect=["blocked by launch"] + [None] * 4) as browsers, \
             patch.object(verify, "disposable_backend") as backend, patch.object(verify, "static_proposal") as static:
            verify.native({}, False)
        self.assertEqual([
            ("cross-browser", None),
            ("security", "blocked by launch"),
            ("accessibility", "blocked by launch"),
            ("capture-visual", "blocked by launch"),
            ("visual", "blocked by launch"),
        ], [call.args for call in browsers.call_args_list])
        backend.assert_called_once_with("headless")
        static.assert_called_once()
        self.assertEqual(4, verify.counts["baseline"]["blocked"])

        required = json.loads((verify.MANIFEST.parent / "mandatory-cases.json").read_text())
        for lane in ("baseline","headless"):
            self.assertEqual(sum(required[lane].values()), verify.backend_case_count(lane, "integrated"))

    def test_native_preflight_failure_does_not_enable_an_engine_that_started_earlier(self):
        partial = [{"browser":"chromium", "status":"available"}, {"browser":"webkit", "status":"blocked"}]
        def step(name, *_args, **_kwargs):
            if name == "browser-prerequisites":
                (self.evidence / "browser-prerequisites.json").write_text(json.dumps(partial))
                return False
            return True
        with patch.object(verify, "step", side_effect=step), patch.object(verify, "browsers", return_value=None) as browsers, \
             patch.object(verify, "disposable_backend") as backend, patch.object(verify, "static_proposal"):
            verify.native({}, False)
        self.assertEqual(len(verify.NATIVE_BROWSER_LANES), browsers.call_count)
        self.assertTrue(all(call.args[1] for call in browsers.call_args_list))
        backend.assert_called_once_with("headless")
        self.assertFalse(verify.probe_ready(self.evidence / "browser-prerequisites.json"))

    def test_startup_failure_preserves_completed_assertions_and_blocks_pending_cases(self):
        def run(name, command, *_args, **_kwargs):
            if "--list" in command:
                return self.list_browser(name, command)
            self.assertIn("--max-failures=1", command)
            (self.evidence / "browser.log").write_text("Error: browserType.launch: bootstrap_check_in failed")
            (self.evidence / "browser.xml").write_text("""<testsuite>
              <testcase name="passed"/>
              <testcase name="functional failure"><failure message="Incorrect version values"/></testcase>
              <testcase name="never entered"><failure message="browserType.launch: setup failed"/></testcase>
              <testcase name="later case"><skipped/></testcase>
            </testsuite>""")
            return False
        with patch.object(verify, "step", side_effect=run):
            reason = verify.browsers("cross-browser", None)
        self.assertIn("startup failure", reason)
        self.assertEqual("blocked", verify.steps["browser"]["status"])
        self.assertEqual({"selected": 7, "entered": 2, "passed": 1, "failed": 1, "skipped": 0, "blocked": 5},
                         verify.counts["browser"])

    def test_failed_expectation_remains_a_test_failure(self):
        def run(name, command, *_args, **_kwargs):
            if "--list" in command:
                return self.list_browser(name, command)
            (self.evidence / "browser.log").write_text("Expected the correct revision.")
            (self.evidence / "browser.xml").write_text('<testsuite><testcase><failure message="Stale value"/></testcase></testsuite>')
            verify.steps["browser"] = {"status":"failed", "exit":1}
            return False
        with patch.object(verify, "step", side_effect=run):
            self.assertIsNone(verify.browsers("cross-browser", None))
        self.assertEqual("failed", verify.steps["browser"]["status"])
        self.assertEqual(1, verify.counts["browser"]["failed"])

    def test_timed_out_runner_gracefully_stops_its_child(self):
        # A standalone process receives the same deadline/termination path as real verifier subprocesses.
        marker = self.evidence / "termination.txt"
        script = """import pathlib, signal, sys, time
def stop(*_):
    pathlib.Path(sys.argv[1]).write_text("cleanup completed")
    raise SystemExit(0)
signal.signal(signal.SIGTERM, stop)
time.sleep(30)
"""
        self.assertFalse(verify.step("timeout", [sys.executable, "-I", "-B", "-c", script, str(marker)], timeout=0.8))
        self.assertEqual("cleanup completed", marker.read_text())
        self.assertEqual(124, verify.steps["timeout"]["exit"])

    def test_native_product_identity_requires_ancestry_and_matching_production_inputs(self):
        for ancestry, delta, expected in [(0, "", True), (0, "frontend/portal/src/auth.ts", False), (1, "", False)]:
            with self.subTest(ancestry=ancestry, delta=delta):
                with patch.object(verify.subprocess, "run", return_value=subprocess.CompletedProcess([], ancestry)), \
                     patch.object(verify, "git", return_value=delta) as git:
                    self.assertEqual(expected, verify.matches_product_checkpoint("test-candidate"))
                    if ancestry == 0:
                        self.assertEqual(verify.PRODUCT_PATHS, list(git.call_args.args[5:]))
                    else:
                        git.assert_not_called()

    def test_closed_native_receipt_requires_each_pinned_engine_to_be_ready(self):
        receipt = self.evidence / "prerequisite.json"
        for statuses, expected in [
            (["available", "available"], True),
            (["available", "blocked"], False),
            (["available"], False),
        ]:
            with self.subTest(statuses=statuses):
                receipt.write_text(json.dumps([{"browser":name, "status":status}
                    for name, status in zip(("chromium", "webkit"), statuses)]))
                self.assertEqual(expected, verify.probe_ready(receipt))
        receipt.write_text('{"incomplete":')
        self.assertFalse(verify.probe_ready(receipt))


if __name__ == "__main__":
    result = unittest.TextTestRunner(verbosity=2).run(unittest.defaultTestLoader.loadTestsFromTestCase(VerificationRunner))
    print("V061_RUNNER_CASES " + json.dumps({
        "selected": result.testsRun,
        "passed": result.testsRun - len(result.failures) - len(result.errors) - len(result.skipped),
        "failed": len(result.failures) + len(result.errors),
        "skipped": len(result.skipped),
    }))
    raise SystemExit(not result.wasSuccessful())
