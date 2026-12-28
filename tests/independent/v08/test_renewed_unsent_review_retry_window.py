"""A renewed Build run keeps its approved retry window open for a review that only a recovery may retry.

docs/troubleshooting.md: a successor must start by StageAvailableAt + ScheduleToClose - StartToClose.
The installed journey seals 5/20/30 s for its review stage, so the start limit is 5 s and the retry
window is 10 s after the renewal. A review without an earlier attempt keeps the start limit. The same
window applies to a sent, unresolved attempt that a stage renewal named; the uncertain-revision scenario
covers it, because a stage renewal refuses this journey's adopted author.
"""
import importlib.util
from pathlib import Path
import time
import unittest
from unittest import mock
import uuid

HERE = Path(__file__).resolve().parent


def load(name, file):
    spec = importlib.util.spec_from_file_location(name, HERE / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


legacy = load("legacy_review_journey", "test_legacy_review_installed_journey.py")
inflight = load("inflight_build_authority", "test_personal_build_inflight_authority.py")

START_LIMIT_SECONDS = 5
RETRY_WINDOW_SECONDS = 30 - 20


class RetryWindowVerified(Exception):
    """Raised once the retry window has been verified; publication is covered by the parent journey."""


class RenewedUnsentReviewJourney(legacy.PersonalNativeUnsentReviewInstalledJourney):
    test_joined_installed_review_only_successor = None
    runtime_log_directory = "v02/v08-renewed-unsent-review-retry-window"
    # Seconds after the renewal at which the operator acts: past the start limit, with the pump running.
    observe_at = None

    def run_journey(self):
        with self.assertRaises(RetryWindowVerified):
            super().test_joined_installed_review_only_successor()

    def reconcile_and_retry_unsent_review(self, task, run, route, calls, job, dispatch, version,
                                          first_reference, exposure):
        runtime, api = self.runtime, self.runtime.api

        def after_renewal(method, path, *args, **kwargs):
            answer = api(method, path, *args, **kwargs)
            if method == "POST" and "/renew-admitted-review?" in path and answer[0] == 200:
                runtime.api = api
                self.verify_window(run, route, calls, job, dispatch)
                raise RetryWindowVerified()
            return answer

        runtime.api = after_renewal
        try:
            return super().reconcile_and_retry_unsent_review(task, run, route, calls, job, dispatch, version,
                                                             first_reference, exposure)
        finally:
            runtime.api = api

    def available(self, run):
        """The moment the latest renewal made the review stage available."""
        (available,), = self.sql("SELECT max((payload->>'RecordedAt')::timestamptz)::text "
            f"FROM orchestration.clarification_events WHERE job_id='{uuid.UUID(run)}' AND event_kind=8")
        return f"'{available}'::timestamptz"

    def verify_window(self, run, route, calls, job, dispatch):
        available = self.available(run)
        self.assertEqual(3, len(calls), "The renewal sends nothing")
        self.wait(lambda: self.sql(f"SELECT clock_timestamp() >= {available} + "
                                   f"interval '{self.observe_at} seconds'") == [["t"]],
                  "the observation time after the renewal", seconds=60)
        (elapsed, state, reason), = self.sql(
            f"SELECT round(extract(epoch FROM clock_timestamp() - {available}), 2), state, "
            f"coalesce(blocked_reason::text,'') FROM orchestration.engineering_runs WHERE run_id='{uuid.UUID(run)}'")
        print(f"Observed {elapsed} s after the renewal: state={state} reason={reason or 'none'}", flush=True)
        self.assertEqual((3, 1), (len(calls), len(self.review_jobs(run))),
                         "The background worker neither sends nor registers a retry by itself")
        self.verify_position(run, float(elapsed), (state, reason), route, calls, job, dispatch)

    def retry(self, route, job, dispatch):
        successor = str(uuid.uuid4())
        (version,), = self.sql(f"SELECT version FROM orchestration.scheduled_jobs WHERE job_id='{uuid.UUID(job)}'")
        expires = (legacy.datetime.now(legacy.timezone.utc) + legacy.timedelta(minutes=10)).strftime("%Y-%m-%dT%H:%M:%SZ")
        return successor, self.runtime.api("POST", route + f"/continue/recovery?approval={uuid.uuid4()}&predecessor={job}"
            f"&dispatch={dispatch}&version={version}&successor={successor}&attempt=2&expiresAt={expires}",
            subject="owner")[0]

    def timeline(self, run):
        available = self.available(run)
        return dict(
            run=self.sql(f"SELECT state,blocked_reason,round(extract(epoch FROM updated_at-{available}),2) "
                         f"FROM orchestration.engineering_runs WHERE run_id='{uuid.UUID(run)}'"),
            reviews=self.sql(f"SELECT state,reason,round(extract(epoch FROM enqueued_at-{available}),2),dispatch_id IS NOT NULL "
                             "FROM orchestration.scheduled_jobs WHERE work_reference LIKE "
                             f"'v02-stage:{uuid.UUID(run).hex}:%:review:%' ORDER BY enqueued_at"))

    def retry_evidence(self, run, job):
        """Synthetic fixture records that say how far a retry got and who settled it."""
        available, job = self.available(run), uuid.UUID(job)
        return dict(
            settlements=self.sql(f"SELECT evidence_reference,terminal_confirmed,round(extract(epoch FROM recorded_at-{available}),2) "
                                 f"FROM accounting.settlement_events WHERE job_id='{job}' ORDER BY recorded_at"),
            events=self.sql("SELECT event_kind,job_version,round(extract(epoch FROM "
                            f"(payload->>'RecordedAt')::timestamptz-{available}),2) "
                            f"FROM orchestration.clarification_events WHERE job_id='{job}' ORDER BY job_version"),
            operational=self.sql("SELECT to_jsonb(o)::text FROM observability.operational_events o "
                                 f"WHERE to_jsonb(o)::text LIKE '%{job}%' LIMIT 20"),
            lookups=self.native_lookups, outcomes=len(self.outcome_requests))


class ApprovedRetryInsideTheWindow:
    observe_at = 7
    # The send itself must also begin inside the window: the database checks it again at the handoff. An installed
    # recovery takes about 3 s to get there, so this test seals a 40 s stage, a 20 s window, around the same 5 s start limit.
    stage_close_seconds = 40

    def run_journey(self):
        seal, sealed = legacy.journey._local_policy, []

        def seal_stage_close(path, document):
            for policy in document.get("policies", []):
                if "buildPolicy" in policy:
                    stages = policy["buildPolicy"]["stages"]
                    self.assertEqual((START_LIMIT_SECONDS, 20),
                                     (stages[2]["scheduleToStartSeconds"], stages[2]["startToCloseSeconds"]))
                    stages[2] = dict(stages[2], scheduleToCloseSeconds=self.stage_close_seconds)
                    sealed.append(path)
            return seal(path, document)

        with mock.patch.object(legacy.journey, "_local_policy", seal_stage_close):
            super().run_journey()
        self.assertTrue(sealed, "The wider review stage was sealed")

    def verify_position(self, run, elapsed, position, route, calls, job, dispatch):
        self.assertGreater(elapsed, START_LIMIT_SECONDS)
        self.assertLess(elapsed, RETRY_WINDOW_SECONDS, "This Mac was too slow to observe the open window")
        self.assertEqual(("4", ""), position,
                         "The run stays Reviewing while an approved retry can still start and finish")
        successor, status = self.retry(route, job, dispatch)
        if status not in (200, 202):
            self.retain_worker_log("renewed-review-refusal")
        self.assertIn(status, (200, 202), ("The approved retry is accepted inside its window", self.timeline(run),
            [line for line in (self.runtime.root / "worker.log").read_text(errors="replace").splitlines()
             if "refused" in line][-3:]))
        # 202 alone can also mean deferred, and an accepted retry must still be dispatched inside the window.
        try:
            self.wait(lambda: len(calls) == 4 and any(row[0] == successor and row[3:5] == ["5", "t"]
                                                      for row in self.review_jobs(run)),
                      "the approved retry to be sent and settled", seconds=45)
        except AssertionError as error:
            self.retain_worker_log("renewed-review-retry")
            self.fail(f"{error}; calls={len(calls)} {self.timeline(run)} {self.retry_evidence(run, successor)}")
        self.assertEqual([[f"execution:{uuid.UUID(calls[3]['dispatch']).hex}"]], self.sql(
            "SELECT evidence_reference FROM accounting.settlement_events "
            f"WHERE job_id='{uuid.UUID(successor)}' AND terminal_confirmed"), "The retried review was sent and completed")
        self.assertEqual(2, len(self.review_jobs(run)), "One approved retry only")
        print("Retried review settled:", self.timeline(run), flush=True)


class LateRetryIsRefused:
    observe_at = 16

    def verify_position(self, run, elapsed, position, route, calls, job, dispatch):
        self.assertGreaterEqual(elapsed, RETRY_WINDOW_SECONDS)
        self.assertEqual(("11", "12"), position, "ExecutionDeadlineExceeded once the retry window has closed")
        (blocked,), = self.sql(f"SELECT round(extract(epoch FROM updated_at - {self.available(run)}), 2) "
                               f"FROM orchestration.engineering_runs WHERE run_id='{uuid.UUID(run)}'")
        print(f"Run blocked {blocked} s after the renewal", flush=True)
        self.assertGreaterEqual(float(blocked), RETRY_WINDOW_SECONDS,
                                "The run stays open for its whole retry window before it blocks")
        self.assertEqual(422, self.retry(route, job, dispatch)[1], "A late retry is refused")
        self.assertEqual((3, 1), (len(calls), len(self.review_jobs(run))), "Nothing was registered or sent")


class RenewedRunWaitsForItsApprovedRetry(ApprovedRetryInsideTheWindow, RenewedUnsentReviewJourney):
    def test_the_run_waits_for_the_approved_retry_past_the_start_limit(self):
        self.run_journey()


class RenewedRunBlocksAfterItsRetryWindow(LateRetryIsRefused, RenewedUnsentReviewJourney):
    def test_the_run_blocks_once_no_retry_can_finish(self):
        self.run_journey()


class FreshReviewKeepsItsStartLimit(RenewedUnsentReviewJourney):
    """A renewed run whose review has no earlier attempt still blocks at the start limit, not at the retry window."""

    def test_a_review_without_an_earlier_attempt_blocks_at_the_start_limit(self):
        self.run_journey()

    def recover_expired_personal_review(self, successor, route, original_catalog):
        super().recover_expired_personal_review(successor, route, original_catalog)
        # Dispatch is still disabled. The restart that enables it then completes just after the start limit.
        available = self.available(successor["run"])
        self.wait(lambda: self.sql(f"SELECT clock_timestamp() >= {available} + interval '4.5 seconds'") == [["t"]],
                  "a restart that misses the start limit", seconds=30)

    def uncertain_successor_review(self, task, run, calls):
        self.wait(lambda: self.sql("SELECT state FROM orchestration.engineering_runs "
                                   f"WHERE run_id='{uuid.UUID(run)}'") == [["11"]], "the blocked review", seconds=30)
        (reason, elapsed), = self.sql(
            f"SELECT blocked_reason, round(extract(epoch FROM updated_at - {self.available(run)}), 2) "
            f"FROM orchestration.engineering_runs WHERE run_id='{uuid.UUID(run)}'")
        print(f"Fresh review blocked {elapsed} s after the renewal: reason={reason}", flush=True)
        self.assertEqual("12", reason, "ExecutionDeadlineExceeded")
        self.assertGreaterEqual(float(elapsed), START_LIMIT_SECONDS)
        self.assertLess(float(elapsed), RETRY_WINDOW_SECONDS,
                        "The run blocks at its start limit (or this Mac was too slow to tell the two limits apart)")
        self.assertEqual((2, []), (len(calls), self.review_jobs(run)), "No review was registered or sent")
        raise RetryWindowVerified()


class RenewedUncertainRevisionWaitsForItsAuthorizedRetry(inflight.TypedNativeUncertainRevision):
    """The whole uncertain-revision scenario, with the background continuation between the renewal and the explicit
    recovery running past the revision's start limit (30 s) but inside its retry window (1020 - 900 = 120 s). The
    scenario itself checks that this continuation neither sends, registers a stage nor blocks the run, and that the
    explicitly authorized successor is then sent and accepted once."""
    start_limit = 30

    def test_explicit_successor_retries_an_unresolved_revision_once(self):
        seal, command = inflight.journey._local_policy, self.runtime.command
        renewed, observed = [], []

        def seal_start_limit(path, document):
            for policy in document.get("policies", []):
                if "buildPolicy" in policy:
                    stages = policy["buildPolicy"]["stages"]
                    stages[3] = dict(stages[3], scheduleToStartSeconds=self.start_limit)
            return seal(path, document)

        def continue_past_the_start_limit(tool, *arguments, **options):
            action = arguments[1] if len(arguments) > 1 else None
            if action == "resume" and renewed and not observed:
                time.sleep(max(0.0, renewed[0] + self.start_limit + 5 - time.monotonic()))
                observed.append(time.monotonic() - renewed[0])
                print(f"Background continuation starts {observed[0]:.1f} s after the renewal", flush=True)
            result = command(tool, *arguments, **options)
            if action == "renew-uncertain-stage" and result.returncode == 0 and not renewed:
                renewed.append(time.monotonic())
            return result

        with mock.patch.object(inflight.journey, "_local_policy", seal_start_limit), \
                mock.patch.object(self.runtime, "command", continue_past_the_start_limit):
            super().test_explicit_successor_retries_an_unresolved_revision_once()
        self.assertEqual(1, len(observed), "The background continuation ran past the start limit")


if __name__ == "__main__":
    unittest.main()
