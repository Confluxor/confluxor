"""Verify private held computation is durably recorded without posting a debit."""
import importlib.util
from pathlib import Path
import re
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location(
    "pending_fixture", Path(__file__).with_name("test_pending_metered_graph.py"))
pending = importlib.util.module_from_spec(spec)
spec.loader.exec_module(pending)


class HeldRuntime(pending.PendingRuntime):
    @classmethod
    def prepare(cls, case):
        driver = pending.funded.DRIVER.replace(
            'var baseline = acquisition.Baseline', '''
if (action == "observe-held")
{
    var intent = acquisition.Intent;
    var (held, _) = await workflow.ContinueAsync(workspaceId, intent.Task, actor, intent.Run, ct, Current);
    Require(held.Status == SchedulingStatus.Deferred, "defer workflow before final debit");
    return 75;
}
var baseline = acquisition.Baseline''')
        with patch.object(pending.funded, "DRIVER", driver):
            super().prepare(case)


class HeldComputationRecord(pending.PendingGraph):
    Runtime = HeldRuntime
    test_pending_and_settled_across_restart = None

    def test_durable_nonterminal_observation(self):
        with patch.object(pending.local, "MODEL", pending.QWEN):
            self.exercise(False)

    def exercise(self, revise):
        command = self.runtime.command

        def track(*args, **kwargs):
            if len(args) >= 3 and args[0] == "dotnet" and args[2] == "execute":
                self.resume_held = lambda: command(*args[:2], "observe-held", *args[3:], **kwargs)
            return command(*args, **kwargs)

        with patch.object(self.runtime, "command", track):
            super().exercise(revise)

    def accepting_sender(self, funding, provider, calls, failures):
        endpoint, der, finalize = super().accepting_sender(funding, provider, calls, failures)
        if funding != "MeteredMonetary":
            return endpoint, der, finalize

        def observe():
            def row():
                return self.runtime.sql("orchestrix_test", """
                    SELECT e.event_id, e.evidence_reference, e.terminal_confirmed,
                        e.observations::text, j.terminal_confirmed
                    FROM accounting.settlement_events e
                    JOIN orchestration.scheduled_jobs j USING(job_id)
                    WHERE e.evidence_reference LIKE 'held-computation:%'
                    """).stdout.strip()
            before = row()
            self.assertRegex(before, re.compile(r"^[0-9a-f-]{36}\|held-computation:[0-9A-F]{64}\|f\|\[\]\|f$"))
            held = self.resume_held()
            self.assertEqual(75, held.returncode)
            self.assertEqual(before, row(), "resume must retain exactly the original nonterminal observation")
            self.assertEqual(1, len(calls), "recovering observation must never repeat the original provider call")
            finalize()

        return endpoint, der, observe


if __name__ == "__main__":
    unittest.main(defaultTest="HeldComputationRecord")
