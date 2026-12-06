"""Verify fault journal linkage and reuse without a daemon or product effects."""
import hashlib
import json
from pathlib import Path
import runpy
import tempfile
import unittest
from unittest.mock import patch

SOURCE = Path(__file__).resolve().parents[3] / "scripts"
NATIVE = runpy.run_path(str(SOURCE / "verify-native-candidate.py"))
REVISION = "1" * 40
SUITE = "tests-independent-persistence-test_v05_crash_postgresql"
BOUNDARIES = ["interrupted-claim", "contended-same-job", "shared-global-prepaid-ceiling", "member-ceiling",
              "effect", "interrupted-settle", "concurrent-replay-after-settlement-commit", "intent", "database-restart-verified"]


def save(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value))


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


class NativeReceipt(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).resolve()
        self.fault = self.root / "diagnostics/v05/crash-fixture/summary.json"
        self.full = self.root / "diagnostics/registered" / REVISION / "evaluation.json"
        self.gate = self.root / "diagnostics/native-candidates/gate-fixture/summary.json"
        self.log = self.full.with_name(SUITE + ".0001.log")
        self.details = dict(revision=REVISION, dirty=False, passed=True, completedBoundaries=BOUNDARIES)
        self.run = dict(revision=REVISION, complete=True, stable_inputs=True, uncommitted_inputs=False,
                        input_sha256="fixture", suites=[dict(id=SUITE, status="passed", exit=0, log=str(self.log.relative_to(self.root)))])
        save(self.fault, self.details)
        save(self.full, self.run)
        self.log.write_text("Ran 1 test\nOK\n" + str(self.fault.relative_to(self.root)) + "\n")

    def fresh(self, *paths):
        return NATIVE["verify_fault_receipt"](self.root, paths, self.run, REVISION)

    def test_fresh_requires_exact_scope_and_outcomes(self):
        self.assertEqual(str(self.fault.relative_to(self.root)), self.fresh(self.fault)["receipt"])
        for paths in [[], [self.fault,self.fault]]:
            with self.subTest(paths=paths), self.assertRaises(ValueError):
                self.fresh(*paths)
        for change in [dict(dirty=True), dict(passed=False), dict(revision="2"*40),
                       dict(completedBoundaries=BOUNDARIES[:-1]), dict(completedBoundaries=BOUNDARIES[::-1]),
                       dict(completedBoundaries=BOUNDARIES+[BOUNDARIES[0]])]:
            with self.subTest(change=change), self.assertRaises(ValueError):
                save(self.fault,self.details | change)
                self.fresh(self.fault)
        save(self.fault,self.details)
        self.run["suites"][0]["status"] = "unavailable"
        with self.assertRaises(ValueError):
            self.fresh(self.fault)

    def test_resume_revalidates_archived_journal_and_registering_log(self):
        # The paired performance and growth receipts are valid unaffected siblings.
        arm = dict(workers=2,sessions=2,runs=100,sampleSeconds=1,runsPerSecond=10,idleCpuCores=0,
                   idleRssBytes=1,peakLoadRssBytes=1,postCommitVisibilityMs={"p95":1},
                   authenticatedQueryMs={"p95":1},eventPageDiscrepancies=0,
                   receiverDelivery=dict(missingMeasuredEvents=0,healthyTraceDrops=0,expiredEvents=0))
        artifacts = [self.fault,self.full]
        for first in [False,True]:
            pair = self.root / f"diagnostics/v04/paired-{first}/summary.json"
            save(pair,dict(revision=REVISION,idleSeconds=60,targets=dict.fromkeys(NATIVE["TARGETS"],True),
                           arms=[arm | {"optionalTelemetry": first}, arm | {"optionalTelemetry": not first}]))
            artifacts.append(pair)
        growth = self.root / "diagnostics/v041/growth-fixture/summary.json"
        save(growth,dict(passed=True,source=dict(revision=REVISION,uncommittedInputs=False),historySizes=[0,100,1000,10000],
                         arms=[{"seededTerminalJobs": n} for n in [0,100,1000,10000]]))
        artifacts.append(growth)
        relative = lambda p: str(p.relative_to(self.root))
        self.run["artifacts"] = [relative(p) for p in artifacts if p != self.full]
        save(self.full, self.run)
        record = dict(accepted=True,branch="candidate/v05",revision=REVISION,regressionExit=0,governanceExit=0,
                      ipcBefore=dict(supported=True,allocated=1),ipcAfter=dict(supported=True,allocated=1),
                      evidenceSha256={relative(p):digest(p) for p in artifacts if p != self.full},
                      registeredReceipt=relative(self.full), registeredSha256=digest(self.full),
                      faultEvidence=self.fresh(self.fault))
        save(self.gate,record)
        def resume():
            NATIVE["verify_sealed"](self.gate,"candidate/v05",REVISION)
        # Exercise the native decision after local witness authentication. The
        # registered-evaluator and migration boundaries have separate independent tests.
        with patch.dict(NATIVE["verify_sealed"].__globals__,ROOT=self.root,
                        evaluated=lambda rev:(self.full, self.run),migrations=lambda:None):
            resume()
            self.fault.unlink()
            with self.assertRaises(FileNotFoundError):
                resume()
            save(self.fault,self.details | {"passed":False})
            with self.assertRaisesRegex(ValueError,"fault evidence"):
                resume()
            save(self.fault,self.details)
            original = self.log.read_bytes()
            self.log.write_bytes(original + b"changed\n")
            with self.assertRaisesRegex(ValueError,"evidence changed"):
                resume()
            self.log.write_text("diagnostics/v05/crash-other/summary.json\n")
            with self.assertRaisesRegex(ValueError,"did not identify"):
                resume()
            self.log.write_bytes(original)
            self.run["artifacts"].remove(relative(self.fault))
            with self.assertRaisesRegex(ValueError,"exactly one"):
                resume()


if __name__ == "__main__":
    unittest.main()
