"""Verify the exact private Bedrock hold can authorize review and fenced export."""
import importlib.util
import json
from pathlib import Path
import unittest
from unittest.mock import patch
import uuid

spec = importlib.util.spec_from_file_location(
    "pending_fixture", Path(__file__).with_name("test_pending_metered_graph.py"))
pending = importlib.util.module_from_spec(spec)
spec.loader.exec_module(pending)


class HeldExportRuntime(pending.PendingRuntime):
    @classmethod
    def prepare(cls, case):
        driver = pending.funded.DRIVER.replace(
            'Env("CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY"));',
            'Env("CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY"), personalInstallation: true);'
        ).replace('var baseline = acquisition.Baseline', '''
if (action == "settle-held")
{
    var state = await store.ReadAsync(ct);
    var authors = state.Jobs.Where(j => j.Work.WorkReference.StartsWith($"v02-stage:{acquisition.Intent.Run:N}:") &&
        (j.Work.WorkReference.Split(':')[3] is "author" or "author-revision")).ToArray();
    Require(authors.Length is 1 or 2, "find exact held authors");
    foreach (var author in authors)
    {
        var status = await new DurableScheduling(store).ReconcileProviderOutcomeAsync(workspaceId, author.Work.Id,
            author.DispatchId!.Value, registry, ct);
        Require(status == SchedulingStatus.Applied, "settle original held author");
    }
    return 0;
}
var baseline = acquisition.Baseline''').replace(
            '    Require(completed is { Status: SchedulingStatus.Applied, Job.State: ScheduledState.Completed },',
            '    if (completed.Status == SchedulingStatus.Deferred || completed.Job?.State == ScheduledState.ReconciliationRequired) { Console.WriteLine($"Deferred {completed.Status} {completed.Reason} {completed.RefusedResource}"); return 76; }\n'
            '    Require(completed is { Status: SchedulingStatus.Applied, Job.State: ScheduledState.Completed },')
        with patch.object(pending.funded, "DRIVER", driver):
            super().prepare(case)


class HeldReviewExport(pending.PendingGraph):
    Runtime = HeldExportRuntime
    test_pending_and_settled_across_restart = None

    def test_review_export_then_settle(self):
        with patch.object(pending.local, "MODEL", pending.QWEN), self.assertRaises(VerifiedHeldExport):
            self.exercise(False)

    def accepting_sender(self, funding, provider, calls, failures):
        if funding == "MeteredMonetary":
            endpoint, der, self.finalize = pending.mixed.FirstPassImportedBuild.accepting_sender(
                self, funding, provider, calls, failures)
            self.fixture_calls = calls
            return endpoint, der, lambda: None
        return super().accepting_sender(funding, provider, calls, failures)

    def exercise(self, revise):
        command = self.runtime.command

        def track(*args, **kwargs):
            result = command(*args, **kwargs)
            if len(args) >= 3 and args[0] == "dotnet" and args[2] == "resume" and result.returncode == 76 and revise:
                self.assertEqual(3, len(self.fixture_calls), (result.stdout, self.runtime.sql("orchestrix_test", """
                    SELECT j.provider_id,split_part(j.work_reference, ':', 4),j.state,j.reason,
                        count(e.event_id) FILTER (WHERE e.evidence_reference LIKE 'held-computation:%')
                    FROM orchestration.scheduled_jobs j LEFT JOIN accounting.settlement_events e USING(job_id)
                    GROUP BY j.job_id ORDER BY j.enqueued_at
                    """).stdout))
                result = command(*args, **kwargs)
            if len(args) >= 3 and args[0] == "dotnet" and args[2] == "resume" and result.returncode == 0:
                graph = json.loads(result.stdout.splitlines()[-1])
                author = next(stage for stage in graph["Stages"] if stage["Role"] == "author")
                expected_calls = 4 if revise else 2
                self.assertEqual("PendingReconciliation", author["BillingState"])
                self.assertTrue(author["OutcomeVerified"])
                self.assertFalse(author["TerminalConfirmed"])
                self.assertIsNone(author["Settlement"])
                self.assertTrue(all(row["Held"] == 0 and row["Actual"] == 0
                                    for row in author["Resources"] if row["Kind"] == "ConcurrentExecutions"))
                self.assertTrue(all(row["Held"] == row["Reserved"] and row["Actual"] is None
                                    for row in author["Resources"] if row["Kind"] == "MonetarySpend"))
                exported = command(*args[:2], "export", *args[3:], **kwargs)
                self.assertEqual(0, exported.returncode)
                self.assertEqual(graph["ExportDigest"], json.loads(exported.stdout.splitlines()[-1])["ExportDigest"])
                self.assertEqual(expected_calls, len(self.fixture_calls))
                if revise:
                    revised = next(stage for stage in graph["Stages"] if stage["Role"] == "author-revision")
                    self.assertEqual("PendingReconciliation", revised["BillingState"])
                    self.assertFalse(revised["TerminalConfirmed"])
                    self.assertTrue(all(row["Held"] == row["Reserved"] and row["Actual"] is None
                                        for row in revised["Resources"] if row["Kind"] == "MonetarySpend"))
                directory = Path(self.runtime.base_catalog["outputDirectory"])
                inbox = directory / (uuid.UUID(author["Dispatch"]).hex + ".dedicated-metered-debit-inbox")
                pending.mixed.journey._local_policy(inbox, {"malformed": "fixture"})
                refused = command(*args[:2], "export", *args[3:], **kwargs)
                self.assertNotEqual(0, refused.returncode)
                self.assertEqual(expected_calls, len(self.fixture_calls))
                inbox.rename(inbox.with_suffix(".retained-invalid-fixture"))
                self.finalize()
                self.assertEqual(0, command(*args[:2], "settle-held", *args[3:], **kwargs).returncode)
                final = command(*args[:2], "export", *args[3:], **kwargs)
                self.assertEqual(0, final.returncode)
                actual = json.loads(final.stdout.splitlines()[-1])
                self.assertEqual(graph["ExportDigest"], actual["ExportDigest"])
                author = next(stage for stage in actual["Stages"] if stage["Role"] == "author")
                self.assertTrue(author["TerminalConfirmed"])
                self.assertTrue(author["Settlement"])
                self.assertTrue(all(row["Held"] == 0 and row["Actual"] == .001
                                    for row in author["Resources"] if row["Kind"] == "MonetarySpend"))
                self.assertEqual(expected_calls, len(self.fixture_calls))
                raise VerifiedHeldExport
            return result

        with patch.object(self.runtime, "command", track):
            super().exercise(revise)


class VerifiedHeldExport(Exception):
    pass


class HeldRevisionExport(HeldReviewExport):
    test_review_export_then_settle = None

    def test_review_revision_export_then_settle(self):
        journey = pending.mixed.journey
        publish = journey._local_policy
        inbox = {}
        self.settling = False

        def retain(path, content):
            if str(path).endswith(".dedicated-metered-debit-inbox") and "signature" in content and not self.settling:
                self.assertNotIn(path, inbox)
                inbox[path] = content
                return None
            return publish(path, content)

        def finalize():
            self.assertEqual(2, len(inbox))
            self.settling = True
            for path, debit in inbox.items():
                publish(path, debit)

        self.finalize = finalize
        query = self.runtime.sql

        def author_or_settled(database, statement, *args, **kwargs):
            prefix = "SELECT count(*) FROM accounting.settlement_events WHERE terminal_confirmed AND evidence_reference='execution:"
            if statement.startswith(prefix):
                # The shared synthetic responder normally requires prior settlement.
                # For this fixture the original dispatch may instead carry the private proof.
                dispatch = uuid.UUID(hex=statement[len(prefix):-1]).hex
                statement = f"""
                    SELECT count(*) FROM accounting.settlement_events e
                    JOIN orchestration.scheduled_jobs j USING(job_id)
                    WHERE j.dispatch_id='{dispatch}' AND
                        ((e.terminal_confirmed AND e.evidence_reference='execution:{dispatch}')
                         OR (NOT e.terminal_confirmed AND e.evidence_reference LIKE 'held-computation:%'))
                    """
            return query(database, statement, *args, **kwargs)

        with (patch.object(journey, "_local_policy", retain),
              patch.object(self.runtime, "sql", author_or_settled),
              patch.object(pending.local, "MODEL", pending.QWEN),
              self.assertRaises(VerifiedHeldExport)):
            self.exercise(True)

    def funded_recipient(self, funding, provider, calls, failures):
        if funding == "MeteredMonetary":
            self.fixture_calls = calls
        return super().funded_recipient(funding, provider, calls, failures)


if __name__ == "__main__":
    unittest.main(defaultTest=("HeldReviewExport", "HeldRevisionExport"))
