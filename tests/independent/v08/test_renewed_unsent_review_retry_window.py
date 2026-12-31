"""A renewed Build run keeps its approved retry window open for a review that only a recovery may retry.

docs/troubleshooting.md: a successor must start by StageAvailableAt + ScheduleToClose - StartToClose.
The installed journey seals 5/20/30 s for its review stage, so the start limit is 5 s and the retry
window is 10 s after the renewal. A review without an earlier attempt keeps the start limit. The same
window applies to a sent, unresolved attempt that a stage renewal named; the uncertain-revision scenario
covers it, because a stage renewal refuses this journey's adopted author. Two further scenarios control what the
continuing worker observes: the exact end of the window, and a retry that is accepted while an older decision waits.
"""
import importlib.util
from pathlib import Path
import threading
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


# The scenario's driver gives the continuing worker its real database store behind a proxy. When asked, the proxy moves
# the time the worker observes to the last moment at which a retry could still finish, plus an offset in ticks of 100 ns.
# It can also hold the worker once, either after it read the stage's latest attempt or just before it records a fault.
# Every other call, and every other process, is unchanged; the database keeps its own clock.
CONTROLLED_STORE = r'''
public class ControlledStore : System.Reflection.DispatchProxy
{
    private PostgreSqlOrchestrationPersistence inner = null!;

    public static IAtomicSchedulingStorage Wrap(PostgreSqlOrchestrationPersistence store)
    {
        if ((Environment.GetEnvironmentVariable("FIXTURE_CUTOFF_OFFSET_TICKS") ??
             Environment.GetEnvironmentVariable("FIXTURE_ATTEMPT_HOLD")) is null) return store;
        var name = new System.Reflection.AssemblyName("ControlledStoreInterfaces");
        var type = System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly(name, System.Reflection.Emit.AssemblyBuilderAccess.Run)
            .DefineDynamicModule(name.Name!).DefineType("IControlledStore", System.Reflection.TypeAttributes.Public |
                System.Reflection.TypeAttributes.Interface | System.Reflection.TypeAttributes.Abstract);
        foreach (var contract in store.GetType().GetInterfaces()) type.AddInterfaceImplementation(contract);
        var proxy = (ControlledStore)Create(type.CreateType(), typeof(ControlledStore));
        proxy.inner = store;
        return (IAtomicSchedulingStorage)(object)proxy;
    }

    protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? arguments) => method!.Name switch
    {
        nameof(IBuildStageOutputStore.ReadBuildStageClockAsync) =>
            ObserveAsync((EngineeringRunIntent)arguments![0]!, (CancellationToken)arguments[1]!),
        nameof(IBuildRunFaultStore.RecordBuildRunFaultAsync) =>
            FaultAsync((EngineeringRunIntent)arguments![0]!, (BuildReasonCode)arguments[1]!, (CancellationToken)arguments[2]!,
                ((string, Guid)?)arguments[3]),
        nameof(IEngineeringSchedulingReads.ReadLatestStageAttemptAsync) =>
            LatestAsync((Guid)arguments![0]!, (string)arguments[1]!, (CancellationToken)arguments[2]!),
        _ => method.Invoke(inner, System.Reflection.BindingFlags.DoNotWrapExceptions, null, arguments, null)
    };

    private async Task<BuildStageClock?> ObserveAsync(EngineeringRunIntent intent, CancellationToken token)
    {
        if (await inner.ReadBuildStageClockAsync(intent, token) is not { } clock) return null;
        if (Environment.GetEnvironmentVariable("FIXTURE_CUTOFF_OFFSET_TICKS") is not { } ticks) return clock;
        var policy = intent.Policy.BuildPolicy!;
        var limits = policy.Stage(clock.Stage);
        var stageCloses = clock.StageAvailableAt.AddSeconds(limits.ScheduleToCloseSeconds);
        var runCloses = clock.AdmittedAt.AddSeconds(policy.RunSeconds);
        var cutoff = (stageCloses < runCloses ? stageCloses : runCloses).AddSeconds(-limits.StartToCloseSeconds);
        if (clock.ObservedAt >= cutoff) throw new InvalidOperationException("The real retry window closed before the check.");
        return clock with { ObservedAt = cutoff.AddTicks(long.Parse(ticks, CultureInfo.InvariantCulture)) };
    }

    private async Task<Guid?> LatestAsync(Guid run, string role, CancellationToken token)
    {
        var latest = await inner.ReadLatestStageAttemptAsync(run, role, token);
        await HoldAsync("FIXTURE_ATTEMPT_HOLD", latest?.ToString("D") ?? "none", token);
        return latest;
    }

    private static async Task HoldAsync(string point, string reached, CancellationToken token)
    {
        if (Environment.GetEnvironmentVariable(point) is not { } hold) return;
        await File.WriteAllTextAsync(hold + ".partial", reached, token);
        File.Move(hold + ".partial", hold + ".reached", true);
        for (var waited = 0; !File.Exists(hold + ".release"); waited++)
        {
            if (waited == 3000) throw new TimeoutException("The held worker was never released.");
            await Task.Delay(100, token);
        }
    }

    private async Task<bool> FaultAsync(EngineeringRunIntent intent, BuildReasonCode reason, CancellationToken token,
        (string, Guid)? onlyWhileLatest)
    {
        await HoldAsync("FIXTURE_FAULT_HOLD", reason.ToString(), token);
        return await inner.RecordBuildRunFaultAsync(intent, reason, token, onlyWhileLatest);
    }
}
'''


class ControlledWorkerScenario(inflight.TypedNativeUnsentReview):
    """The unsent-review scenario up to its renewal. The first continuation after it is the controlled worker."""
    test_a_renewal_and_one_recovery_retry_a_later_review_that_was_never_sent = None

    @classmethod
    def setUpClass(cls):
        compose = inflight.personal_catalogue_driver

        def controlled(**options):
            driver = inflight._replace_once(compose(**options), "new EngineeringWorkflowService(store, store,",
                                            "new EngineeringWorkflowService(ControlledStore.Wrap(store), store,")
            return driver + CONTROLLED_STORE

        with mock.patch.object(inflight, "personal_catalogue_driver", controlled):
            super().setUpClass()

    def finish_unsent_review(self, run, env, state, run_id, *rest):
        self.run_id, self.calls = uuid.UUID(run_id), state["calls"]
        return super().finish_unsent_review(run, env, state, run_id, *rest)

    def run_controlled(self, name):
        command, renewed = self.runtime.command, []

        def intercept(tool, *arguments, **options):
            action = arguments[1] if len(arguments) > 1 else None
            if action == "resume" and renewed:
                def driver(chosen, **settings):
                    return command(tool, arguments[0], chosen, *arguments[2:],
                                   **{**options, "env": {**options["env"], **settings}})
                self.verify_worker(driver)
                raise RetryWindowVerified()
            result = command(tool, *arguments, **options)
            if action == "renew-uncertain-stage" and result.returncode == 0:
                renewed.append(True)
            return result

        with mock.patch.object(self.runtime, "command", intercept), self.assertRaises(RetryWindowVerified):
            self.scenario(name, launch=7, reply_at=0, lead_ms=0)

    def position(self):
        return self.query("SELECT state, coalesce(blocked_reason::text,'') FROM orchestration.engineering_runs "
                          f"WHERE run_id='{self.run_id}'")

    def reviews(self):
        return self.query("SELECT state, dispatch_id IS NOT NULL, attempt FROM orchestration.scheduled_jobs "
                          f"WHERE work_reference LIKE 'v02-stage:{self.run_id.hex}:%:review-revision-2:%' ORDER BY attempt")


class RenewedRunWaitsUntilTheExactRetryCutoff(ControlledWorkerScenario):
    def test_the_run_waits_at_the_cutoff_and_blocks_one_tick_later(self):
        self.run_controlled("renewed-retry-cutoff")

    def verify_worker(self, driver):
        sent, reviews = len(self.calls), self.reviews()
        for ticks, expected in ((-1, ["4", ""]), (0, ["4", ""]), (1, ["11", "12"])):
            result = driver("resume", FIXTURE_CUTOFF_OFFSET_TICKS=str(ticks))
            print(f"Worker at the cutoff {ticks:+d} tick: position={self.position()}", flush=True)
            self.assertEqual((75, [expected]), (result.returncode, self.position()), (ticks, self.stages(result.stdout)))
            self.assertEqual((sent, reviews), (len(self.calls), self.reviews()), "Nothing is registered or sent")


class HeldWorker:
    """One real continuation in its own process, held at a chosen point until it is released."""

    def __init__(self, case, driver, name, point, **settings):
        self.case, hold = case, case.local / f"held-{name}"
        self.reached, self.release = Path(f"{hold}.reached"), Path(f"{hold}.release")
        self.results = []
        self.thread = threading.Thread(target=lambda: self.results.append(driver("resume", **{point: str(hold)}, **settings)))
        self.thread.start()

    def wait(self):
        while not self.reached.exists():
            self.case.assertTrue(self.thread.is_alive(), "The worker never reached its hold: " + str(
                [(result.returncode, self.case.stages(result.stdout)) for result in self.results]))
            time.sleep(0.1)
        return self.reached.read_text()

    def finish(self):
        self.release.touch()
        self.thread.join(120)
        self.case.assertFalse(self.thread.is_alive())
        result, = self.results
        self.case.assertEqual(75, result.returncode, self.case.stages(result.stdout))


class RetryRegisteredJustBeforeTheFault(ControlledWorkerScenario):
    """Workers looked at the stage before an approved retry was registered, and act on what they saw only afterwards.

    An older deadline decision must not block the run of the newer retry. A revocation, or a run deadline that has
    really passed, still must. Each worker is real and saw the refused attempt as the latest one."""

    RUN_SECONDS = 2400

    def test_an_accepted_retry_is_not_blocked_by_an_older_decision(self):
        self.run_controlled("renewed-retry-before-fault")

    def verify_worker(self, driver):
        sent, unsent = len(self.calls), str(uuid.UUID(self.calls[5]["dispatch"]))
        (refused,), = self.query(f"SELECT job_id FROM orchestration.scheduled_jobs WHERE dispatch_id='{unsent}'")
        (project, principal), = self.query("SELECT project_id, principal_id FROM orchestration.engineering_run_intents "
                                           f"WHERE run_id='{self.run_id}'")
        (self.available,), = self.query(f"SELECT updated_at FROM orchestration.engineering_runs WHERE run_id='{self.run_id}'")
        scopes = {"installation": (1, "installation"), "project": (4, project), "principal": (5, principal)}
        workers = {}
        try:
            # One after another: the Docker readiness check refuses a worker while another one is inside it.
            held = {name: ("FIXTURE_ATTEMPT_HOLD", {}) for name in (*scopes, "expired")}
            held["stage"] = "FIXTURE_FAULT_HOLD", {"FIXTURE_CUTOFF_OFFSET_TICKS": "1"}
            held["run"] = "FIXTURE_FAULT_HOLD", {"FIXTURE_CUTOFF_OFFSET_TICKS": str(self.RUN_SECONDS * 10_000_000)}
            saw = {}
            for name, (point, settings) in held.items():
                workers[name] = HeldWorker(self, driver, name, point, **settings)
                saw[name] = workers[name].wait()
            self.assertEqual({**dict.fromkeys((*scopes, "expired"), refused), "stage": "ExecutionDeadlineExceeded",
                              "run": "RunDeadlineExceeded"}, saw)
            self.assertEqual([["4", ""]], self.position())
            recovered = driver("recover-uncertain-stage", FIXTURE_UNCERTAIN_DISPATCH=unsent)
            self.assertEqual(77, recovered.returncode, self.stages(recovered.stdout))
            self.assertEqual(2, len(self.reviews()), "The approved retry was accepted and registered")

            for name, (kind, scope) in scopes.items():
                with self.subTest(revoked=name):
                    self.still_blocks(workers[name], "3",
                        "INSERT INTO orchestration.engineering_revocations (revocation_id,scope_kind,scope_id,reason,revoked_at,"
                        f"revoked_by) VALUES (gen_random_uuid(),{kind},'{scope}',3,clock_timestamp(),'{principal}')",
                        f"DELETE FROM orchestration.engineering_revocations WHERE scope_kind={kind} AND scope_id='{scope}'")
            # Only a changed admission time can make 40 minutes pass here; the original value is put back afterwards.
            with self.subTest("the run deadline has really passed"):
                (event, admitted), = self.query("SELECT event_id, payload->>'RecordedAt' FROM orchestration.clarification_events "
                                                f"WHERE job_id='{self.run_id}' AND event_kind=8 ORDER BY job_version DESC LIMIT 1")
                moved = ("UPDATE orchestration.clarification_events SET payload=jsonb_set(payload,'{RecordedAt}',%s) "
                         f"WHERE event_id='{event}'")
                self.still_blocks(workers["expired"], "6",
                    moved % f"to_jsonb('{admitted}'::timestamptz - interval '{self.RUN_SECONDS} seconds')",
                    moved % f"to_jsonb('{admitted}'::text)")
            with self.subTest("the run deadline that the worker saw has not passed"):
                workers["run"].finish()
                position = self.position()
                self.reopen()
                self.assertEqual([["4", ""]], position, "The run keeps the retry")

            # The retry is sent and answered before the window really closes. The oldest decision arrives only now.
            resumed = driver("resume")
            self.assertEqual((75, [["6", ""]]), (resumed.returncode, self.position()), self.stages(resumed.stdout))
            workers["stage"].finish()
            print(f"After the older decision: position={self.position()} sent={len(self.calls) - sent} "
                  f"reviews={self.reviews()}", flush=True)
            self.assertEqual([["6", ""]], self.position(), "The run keeps the retry that was sent before the fault")
            self.assertEqual(sent + 1, len(self.calls), "The accepted retry is sent once")
        finally:
            for worker in workers.values():
                worker.release.touch()
            for worker in workers.values():
                worker.thread.join(120)

    def still_blocks(self, worker, reason, change, restore):
        """Applies one fact without notifying other processes, releases its worker, and then puts the run back."""
        replica = "SET session_replication_role=replica; "
        self.query(replica + change)
        try:
            worker.finish()
            position = self.position()
        finally:
            self.query(replica + restore)
            self.reopen()
        self.assertEqual([["11", reason]], position, "A newer retry does not keep this run open")

    def reopen(self):
        self.query("SET session_replication_role=replica; UPDATE orchestration.engineering_runs SET state=resume_to, "
                   "resume_to=NULL, blocked_reason=NULL, version=version-1, "
                   f"updated_at='{self.available}' WHERE run_id='{self.run_id}' AND state=11")


if __name__ == "__main__":
    unittest.main()
