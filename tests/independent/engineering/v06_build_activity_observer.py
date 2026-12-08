"""Run the unchanged client journey and retain only bounded reporting evidence."""
from datetime import datetime
import json
import os
from pathlib import Path
import unittest
from urllib.parse import parse_qs, urlsplit
from uuid import UUID

from v06_shared_client_balances import SharedClientBalances


class ObservedSharedClients(SharedClientBalances):
    log_directory = "v06/build-activity-observer"

    def api(self, method, path, *args, **kwargs):
        response = super().api(method, path, *args, **kwargs)
        url = urlsplit(path)
        if method == "POST" and "/runs/" in url.path and url.query == "mode=Build":
            self.observed_run = UUID(url.path.rsplit("/", 1)[1])
        if method == "GET" and url.path.endswith("/activity/self") and response[0] == 200:
            self.observe_build(response[1], parse_qs(url.query))
        return response

    def observe_build(self, report, period):
        begin, end = (datetime.fromisoformat(period[key][0]).isoformat() for key in ("fromUtc", "toUtc"))
        run, workspace, owner, task = map(UUID, (str(self.observed_run), self.workspace, self.owner, self.task))
        outcome = self.sql("orchestrix_test", f"""
BEGIN READ ONLY;
WITH parent AS (
    SELECT j.* FROM orchestration.scheduled_jobs j
    JOIN orchestration.tasks t USING (task_key)
    WHERE j.job_id='{run}' AND t.task_id='{task}'
), evidence AS (
    SELECT s.* FROM accounting.settlement_events s JOIN parent p USING (job_id)
    WHERE s.terminal_confirmed
), events AS (
    SELECT kind, state FROM observability.operational_events
    WHERE workspace_id='{workspace}' AND task_id='{task}' AND run_id='{run}'
)
SELECT json_build_object(
    'parentTerminal', (SELECT count(*) FROM parent WHERE terminal_confirmed),
    'attributedBuildRegistrations', (SELECT count(*) FROM orchestration.clarification_events c
        JOIN parent p USING (job_id) WHERE c.event_kind=5
          AND (c.payload#>>'{{Inputs,Authority,Scope,Workspace}}')::uuid='{workspace}'
          AND (c.payload#>>'{{Inputs,Authority,Scope,Task}}')::uuid='{task}'
          AND (c.payload#>>'{{Inputs,Authority,Requester}}')::uuid='{owner}'
          AND c.payload#>>'{{Inputs,Definition,Mode}}'='1'
          AND c.payload#>>'{{Inputs,Authority,Scope,Revision}}'=p.work_version),
    'admissionInUtcPeriod', (SELECT count(*) FROM parent
        WHERE enqueued_at >= '{begin}' AND enqueued_at < '{end}'),
    'candidateSettlements', (SELECT count(*) FROM evidence WHERE evidence_reference LIKE 't04-candidate:%'),
    'candidateSettlementsInUtcPeriod', (SELECT count(*) FROM evidence
        WHERE evidence_reference LIKE 't04-candidate:%' AND recorded_at >= '{begin}' AND recorded_at < '{end}'),
    'parentCoordinatorCompletions', (SELECT count(*) FROM observability.execution_completions c
        JOIN parent p ON p.dispatch_id=c.execution_id),
    'jobEvents', (SELECT count(*) FROM events WHERE kind='job'),
    'clarificationEvents', (SELECT count(*) FROM events WHERE kind='clarification'),
    'dispatchInputEvents', (SELECT count(*) FROM events WHERE kind='dispatch-input'),
    'settlementEvents', (SELECT count(*) FROM events WHERE kind='settlement'),
    'successfulVerificationEvents', (SELECT count(*) FROM events WHERE kind='verification' AND state=1),
    'approvalEvents', (SELECT count(*) FROM events WHERE kind='draft-approval'),
    -- DraftPublisher.cs reserves states 0/1 for claims/confirmed receipts.
    -- ReviewPresented (8) shares the kind but carries no external effect.
    'publicationEvents', (SELECT count(*) FROM events WHERE kind='draft-publication'),
    'publicationReviewPresented', (SELECT count(*) FROM events WHERE kind='draft-publication' AND state=8),
    'publicationClaims', (SELECT count(*) FROM events WHERE kind='draft-publication' AND state=0),
    'confirmedPublicationEffects', (SELECT count(*) FROM events WHERE kind='draft-publication' AND state=1)
);
ROLLBACK;
""").stdout.strip()
        counts = json.loads(outcome)
        row = next(row for row in report["modes"] if row["mode"] in (1, "Build"))
        counts.update({name: row[name] for name in ("distinctRequested", "distinctProduced", "distinctCompleted")})
        if not all(type(value) is int and 0 <= value <= 1024 for value in counts.values()):
            raise ValueError("Invalid bounded reporting observation.")
        target = Path(os.environ["ORCHESTRIX_BUILD_ACTIVITY_OBSERVATION"])
        with target.open("x", encoding="utf-8") as output:
            json.dump(counts, output, sort_keys=True)
            output.write("\n")
        for name in ("parentTerminal", "attributedBuildRegistrations", "admissionInUtcPeriod",
                     "candidateSettlements", "candidateSettlementsInUtcPeriod", "successfulVerificationEvents"):
            self.assertEqual(1, counts[name], name)
        self.assertEqual(0, counts["parentCoordinatorCompletions"])
        self.assertGreater(counts["approvalEvents"], 0)
        for name in ("distinctRequested", "distinctProduced", "distinctCompleted"):
            self.assertEqual(1, counts[name], name)
        self.assertGreater(counts["publicationReviewPresented"], 0)
        self.assertEqual(counts["publicationReviewPresented"], counts["publicationEvents"])
        self.assertEqual(0, counts["publicationClaims"])
        self.assertEqual(0, counts["confirmedPublicationEffects"])


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([ObservedSharedClients("test_client_quota_conflict_and_reporting")])
