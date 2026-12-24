"""Explicit native regression: sender rebind after `run cancel` of a Build run with an unresolved request.

A personal subscription request that was sent but never answered (for example, cut off by the
transport bound) has no sender outcome. Reconciliation cannot settle it, so the scheduler keeps it
ReconciliationRequired / UncertainDispatch and counts each token reservation at its assumed ceiling.
After `run cancel` confirms the run job, the Host rebind history guard must treat that run as inert
history without settling, attesting or resuming the request, and must still refuse every other shape.

Option B (2026-12-24) adds a second, separate exemption: a Build run waiting, uncancelled, to retry such a request
through an explicit admitted stage renewal and recovery (RecoverableUncertainRun; its own negative cases are in
test_uncertain_stage_run_rebind.py). A live run with an unresolved request is therefore accepted when it has exactly
that waiting shape. This test keeps its original refusals of live runs against the guard with only that exemption
disabled, and asserts that the complete guard accepts the same live shapes.

Run only with an authorized stopped pilot whose history holds such a run, and an owner-private
evidence directory. The pilot database is only read, to make a private copy inside the evidence
directory. The exact Host rebind history guard is evaluated on that copy in single-user mode (no
listener). The cancellation and each variant are applied inside a transaction that is rolled back.
The copy is removed at the end. Nothing authenticates, dispatches or writes the pilot.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess

os.umask(0o077)
REFUSAL = "Subscription sender history does not match the preserved mixed quarantines"
# Persisted enum values (SchedulingContracts.cs, BuildRunMachine.cs).
QUEUED, LEASED, DISPATCHING, RECONCILIATION, COMPLETED, CANCELLED, REJECTED = 0, 2, 3, 4, 5, 6, 7
REASON_CANCELLED, UNCERTAIN_DISPATCH = 16, 10
AUTHORING, REVIEWING, VERIFYING, CANDIDATE_READY, AWAITING_APPROVAL, PUBLISHING = 3, 4, 6, 7, 8, 9
BLOCKED, FAILED = 11, 12
CUSTODY_LOST, RUN_DEADLINE, LIFECYCLE_UNCERTAIN, EXECUTION_DEADLINE, ARTIFACT_INTEGRITY = 2, 6, 11, 12, 14
OUTPUT_TOKENS, CONCURRENT, MEMBER_USD, ASSUMED_CEILING, PENDING = 5, 9, 11, 2, 3

parser = argparse.ArgumentParser()
parser.add_argument("--profile", type=Path, required=True)
parser.add_argument("--policy", type=Path)
parser.add_argument("--evidence", type=Path, required=True)
parser.add_argument("--dotnet", type=Path, required=True)
args = parser.parse_args()
profile = args.profile.resolve(strict=True)
evidence = args.evidence.resolve(strict=True)
source = profile / "postgres"
assert evidence.is_dir() and not evidence.is_relative_to(profile)
assert not (source / "postmaster.pid").exists(), "stop the pilot first"
policy_path = (args.policy or profile / "engineering/personal-output.json").resolve(strict=True)
policy = {k.lower(): v for k, v in json.loads(policy_path.read_text()).items()}
provider = policy["provider"]
assert re.fullmatch(r"[a-z0-9][a-z0-9-]{0,62}", provider)

project = Path(__file__).with_name("mixed_review_guard") / "mixed_review_guard.csproj"
subprocess.run([str(args.dotnet), "build", str(project), "-c", "Release", "-m:1"],
               check=True, capture_output=True, text=True, timeout=600)
assembly = project.parent / "bin/Release/net10.0/mixed_review_guard.dll"
sql = evidence / "unresolved-run-mixed-review-guard.sql"
subprocess.run([str(args.dotnet), str(assembly), str(policy_path), str(sql)],
               check=True, capture_output=True, text=True, timeout=60)
guard = " ".join(sql.read_text().splitlines())
assert not any(word in guard.upper() for word in (" UPDATE ", " INSERT ", " DELETE ", " DROP ", " ALTER "))
run_marker = "AND NOT ((j.state=6 AND j.terminal_confirmed AND j.governed AND j.claims=(SELECT count(DISTINCT own.lease_epoch)"
stage_marker = "AND NOT ((j.provider_id="
assert guard.count(run_marker) == 1, "cancelled-run exemption missing from the generated guard"
assert guard.count(stage_marker) == 1, "unresolved-request exemption missing from the generated guard"
# The waiting-run exemption, for the run job and for the unresolved request's parent; disabled, only the cancelled-run
# and unresolved-request exemptions above remain.
waiting_markers = (f"AND NOT ((j.state={QUEUED} AND j.governed AND j.claims=(SELECT count(DISTINCT own.lease_epoch)",
                   f"OR (parent.state={QUEUED} AND parent.governed AND parent.claims=(SELECT count(DISTINCT own.lease_epoch)")
assert all(guard.count(m) == 1 for m in waiting_markers), "waiting-run exemption missing from the generated guard"
without_waiting = guard
for marker in waiting_markers:
    without_waiting = without_waiting.replace(marker, marker.replace(f"state={QUEUED}", f"state=-{QUEUED + 1}"))
assert without_waiting != guard
pg_bin = Path(json.loads((profile / "local-settings").read_text())[0]).resolve(strict=True)


def inventory(root):
    return hashlib.sha256("\n".join(f"{p.relative_to(root)}:{p.stat().st_size}:{p.stat().st_mtime_ns}"
                                    for p in sorted(root.rglob("*")) if p.is_file()).encode()).hexdigest()


copy = evidence / "unresolved-run-copy"
assert not copy.exists()
before = inventory(source)
subprocess.run(["/usr/bin/ditto", str(source), str(copy)], check=True, timeout=900)
try:
    assert before == inventory(source) and before == inventory(copy), "pilot database changed while copied"
    assert not (source / "postmaster.pid").exists()
    (copy / "postgresql.auto.conf").write_text("listen_addresses = ''\nssl = off\narchive_mode = off\n")

    def session(text, label, read_only):
        command = [str(pg_bin / "postgres"), "--single", "-D", str(copy)]
        if read_only: command += ["-c", "default_transaction_read_only=on"]
        result = subprocess.run(command + ["orchestrix"], input=text + "\n", capture_output=True, text=True, timeout=120)
        (evidence / f"unresolved-run-{label}.stderr").write_text(result.stderr)
        assert result.returncode == 0, label
        return result

    def ids(query, label):
        result = session(" ".join(query.split()), label, True)  # single-user mode ends a statement at a newline
        assert "ERROR:" not in result.stderr, label
        return re.findall(r'id = "([0-9a-f-]{36})"', result.stdout)

    # The run whose only unsettled stage is an unresolved request at its assumed ceiling, still live or cancelled.
    found = re.findall(r'id = "([0-9a-f-]{36})\|([0-9a-f-]{36})"',
                       session(" ".join(f"""SELECT j.job_id::text || '|' || s.job_id::text AS id
        FROM orchestration.scheduled_jobs j JOIN orchestration.scheduled_jobs s
          ON starts_with(s.work_reference,'v02-stage:'||replace(j.job_id::text,'-','')||':')
        WHERE j.provider_id='{provider}' AND j.state IN ({QUEUED},{CANCELLED}) AND j.claims=0 AND j.dispatch_id IS NULL
          AND s.state={RECONCILIATION} AND s.reason={UNCERTAIN_DISPATCH} AND s.claims=1
          AND EXISTS (SELECT FROM accounting.resource_reservations r JOIN accounting.capacity_accounts a USING (account_id)
              WHERE r.job_id=s.job_id AND a.resource_kind={OUTPUT_TOKENS} AND r.settlement_basis={ASSUMED_CEILING})
        ORDER BY 1;""".split()), "preflight-pair", True).stdout)
    assert found, "expected a Build run with an unresolved assumed-ceiling request"
    state_of = {r: re.findall(r'id = "(\d+)"', session(" ".join(f"""SELECT state::text AS id FROM orchestration.scheduled_jobs
        WHERE job_id='{r}';""".split()), "run-state-" + r[:8], True).stdout)[0] for r, _ in found}
    live_runs = [pair for pair in found if state_of[pair[0]] == str(QUEUED)]
    # Several such runs may exist (each cut off, then cancelled). The subject is the one still live, if any;
    # every other one must already be cancelled, so the current-history verdict depends on the subject alone.
    assert len(live_runs) <= 1, "more than one live Build run with an unresolved request"
    run, stage = live_runs[0] if live_runs else found[-1]
    others = [r for r, _ in found if r != run]
    assert all(state_of[r] == str(CANCELLED) for r in others), "another unresolved run is not cancelled"
    completed = ids(f"""SELECT s.job_id AS id FROM orchestration.scheduled_jobs s WHERE s.provider_id='{provider}'
        AND s.state={COMPLETED} AND s.terminal_confirmed AND s.work_reference LIKE 'v02-stage:%' ORDER BY 1 LIMIT 1;""",
                    "preflight-completed")
    assert len(completed) == 1, "no settled stage in this history to model an unrelated active stage"

    def case(label, mutations=(), statement=guard):
        steps = [f"DO $case$ BEGIN {m}; IF NOT FOUND THEN RAISE EXCEPTION 'case matched nothing'; END IF; END $case$;"
                 for m in mutations]
        text = "\n".join(["BEGIN;", *steps, statement, "ROLLBACK;"]) if steps else statement
        errors = [line for line in session(text, label, not steps).stderr.splitlines() if "ERROR:" in line]
        return "refused" if errors and all(REFUSAL in e for e in errors) else "accepted" if not errors else "error"

    jobs, reservations, settlements, runs = ("orchestration.scheduled_jobs", "accounting.resource_reservations",
                                             "accounting.settlement_events", "orchestration.engineering_runs")
    on_run, on_stage = f"WHERE job_id='{run}'", f"WHERE job_id='{stage}'"
    on_lifecycle = f"WHERE run_id='{run}'"
    output_rows = (f"{on_stage} AND account_id IN (SELECT account_id FROM accounting.capacity_accounts "
                   f"WHERE resource_kind={OUTPUT_TOKENS})")
    # Exactly the row change of `run cancel` (SchedulingTransaction.Cancel); idempotent when already cancelled.
    cancel = [f"UPDATE {jobs} SET state={CANCELLED}, terminal_confirmed=true, lease_token=NULL, lease_expires_at=NULL, "
              f"reason={REASON_CANCELLED}, version=version+(state<>{CANCELLED})::int {on_run} AND claims=0 "
              f"AND dispatch_id IS NULL"]

    def blocked(reason, resume=AUTHORING):
        return [f"UPDATE {runs} SET state={BLOCKED}, blocked_reason={reason}, resume_to={resume} {on_lifecycle}"]

    accepted = {
        "cancelled-lifecycle-authoring": cancel + [f"UPDATE {runs} SET state={AUTHORING} {on_lifecycle}"],
        "cancelled-lifecycle-reviewing": cancel + [f"UPDATE {runs} SET state={REVIEWING} {on_lifecycle}"],
        "cancelled-blocked-execution-deadline": cancel + blocked(EXECUTION_DEADLINE),
        "cancelled-blocked-run-deadline": cancel + blocked(RUN_DEADLINE),
        "cancelled-blocked-uncertain-dispatch": cancel + blocked(LIFECYCLE_UNCERTAIN),
    }
    refused = {
        # Unresolved history that is still live, or not cancelled by `run cancel`.
        "run-live-queued": [f"UPDATE {jobs} SET state={QUEUED}, terminal_confirmed=false, reason=0 {on_run}",
                            f"UPDATE {runs} SET state={AUTHORING} {on_lifecycle}"],
        "run-cancelled-unconfirmed": cancel + [f"UPDATE {jobs} SET terminal_confirmed=false {on_run}"],
        "run-rejected": cancel + [f"UPDATE {jobs} SET state={REJECTED} {on_run}"],
        "run-claimed": cancel + [f"UPDATE {jobs} SET claims=1 {on_run}"],
        "run-ungoverned": cancel + [f"UPDATE {jobs} SET governed=false {on_run}"],
        "run-reservation": cancel + [f"INSERT INTO {reservations} SELECT '{run}', lease_epoch, account_id, reserved_amount, "
                                     f"0, 0, reservation_class, NULL, released_at FROM {reservations} "
                                     f"{on_stage} LIMIT 1"],
        "run-publication-intent": cancel + [f"INSERT INTO orchestration.draft_publication_intents VALUES "
                                            f"(repeat('A', 64), '{run}', '{{}}'::jsonb)"],
        # Lifecycles past the provider stages, or blocked for integrity, stay refused.
        **{f"lifecycle-{name}": cancel + [f"UPDATE {runs} SET state={state} {on_lifecycle}"]
           for name, state in (("verifying", VERIFYING), ("candidate-ready", CANDIDATE_READY),
                               ("awaiting-approval", AWAITING_APPROVAL), ("publishing", PUBLISHING))},
        "lifecycle-failed-confirmed": cancel + [f"UPDATE {runs} SET state={FAILED} {on_lifecycle}"],
        "blocked-custody-lost": cancel + blocked(CUSTODY_LOST),
        "blocked-artifact-integrity": cancel + blocked(ARTIFACT_INTEGRITY),
        "blocked-resume-verifying": cancel + blocked(EXECUTION_DEADLINE, VERIFYING),
        # The unresolved request must keep its unknown outcome and full conservative accounting.
        "stage-holding": cancel + [f"UPDATE {reservations} SET held_amount=reserved_amount, settlement_basis=NULL "
                                   f"{output_rows}"],
        "stage-usage-reported": cancel + [f"UPDATE {reservations} SET actual_amount=1, settlement_basis=1 {output_rows}"],
        "stage-reconciliation-pending": cancel + [f"UPDATE {reservations} SET settlement_basis={PENDING}, "
                                                  f"held_amount=reserved_amount {output_rows}"],
        "stage-one-output-scope": cancel + [f"UPDATE {reservations} SET settlement_basis=1, actual_amount=reserved_amount {output_rows} AND account_id="
                                            f"'{policy['provideraccount']}'"],
        "stage-reservation-tampered": cancel + [f"UPDATE {reservations} SET reserved_amount=reserved_amount-1 "
                                                f"{output_rows}"],
        "stage-occupancy-held": cancel + [f"UPDATE {reservations} SET held_amount=1, actual_amount=NULL {on_stage} AND "
                                          f"account_id IN (SELECT account_id FROM accounting.capacity_accounts "
                                          f"WHERE resource_kind={CONCURRENT})"],
        "stage-allowance-exposure": cancel + [f"UPDATE {reservations} SET reserved_amount=1, held_amount=0, settlement_basis=NULL {on_stage} AND account_id IN "
                                              f"(SELECT account_id FROM accounting.capacity_accounts "
                                              f"WHERE resource_kind={MEMBER_USD})"],
        "stage-terminal-settlement": cancel + [f"UPDATE {settlements} SET terminal_confirmed=true {on_stage}"],
        "stage-provisional-usage": cancel + [f"UPDATE {settlements} SET observations=jsonb_build_array(jsonb_build_object("
                                             f"'Amount', 1, 'Resource', jsonb_build_object('Kind', {OUTPUT_TOKENS}))) "
                                             f"{on_stage}"],
        "stage-confirmed": cancel + [f"UPDATE {jobs} SET terminal_confirmed=true {on_stage}"],
        "stage-lease-current": cancel + [f"UPDATE {jobs} SET lease_expires_at=clock_timestamp()+interval '1 hour' "
                                         f"{on_stage}"],
        "stage-metered": cancel + [f"UPDATE {jobs} SET funding=3 {on_stage}"],
        "stage-ungoverned": cancel + [f"UPDATE {jobs} SET governed=false {on_stage}"],
        "stage-foreign-provider": cancel + [f"UPDATE {jobs} SET provider_id='independent-foreign-provider' {on_stage}"],
        "stage-not-personal": cancel + [f"UPDATE orchestration.clarification_events SET payload=jsonb_set(payload, "
                                        f"'{{PersonalProviderManagedSubscription}}', 'false'::jsonb) {on_stage} "
                                        f"AND event_kind=7"],
        "stage-dispatching": cancel + [f"UPDATE {jobs} SET state={DISPATCHING} {on_stage}"],
        "stage-leased": cancel + [f"UPDATE {jobs} SET state={LEASED} {on_stage}"],
        # Unrelated active or unsettled operations stay protected.
        "unrelated-stage-leased": cancel + [f"UPDATE {jobs} SET state={LEASED}, terminal_confirmed=false "
                                            f"WHERE job_id='{completed[0]}'"],
        "unrelated-stage-unsettled": cancel + [f"UPDATE {settlements} SET terminal_confirmed=false "
                                               f"WHERE job_id='{completed[0]}'"],
        # A second attempt of the same cancelled run that is live or unsettled keeps both exemptions closed.
        "sibling-stage-leased": cancel + [f"UPDATE {jobs} SET work_reference='v02-stage:{run.replace('-', '')}:"
                                          f"{'0' * 32}:review-v3:{'0' * 64}', state={LEASED}, terminal_confirmed=false "
                                          f"WHERE job_id='{completed[0]}'"],
        "sibling-stage-unsettled": cancel + [f"UPDATE {jobs} SET work_reference='v02-stage:{run.replace('-', '')}:"
                                             f"{'0' * 32}:review-v3:{'0' * 64}' WHERE job_id='{completed[0]}'",
                                             f"UPDATE {settlements} SET terminal_confirmed=false "
                                             f"WHERE job_id='{completed[0]}'"],
        # With several unresolved runs, each one stays covered only while it is itself cancelled and confirmed.
        **{f"other-run-{other[:8]}-live": cancel + [f"UPDATE {jobs} SET state={QUEUED}, terminal_confirmed=false, reason=0 "
                                                      f"WHERE job_id='{other}'"] for other in others},
    }
    # Each new clause carries the decision on the real history: removing or tightening one refuses.
    tightened = {
        "run-exemption-absent": (run_marker, "AND NOT (false AND (j.state=6 AND j.terminal_confirmed AND j.governed "
                                             "AND j.claims=(SELECT count(DISTINCT own.lease_epoch)"),
        "stage-exemption-absent": (stage_marker, "AND NOT (false AND (j.provider_id="),
        "assumed-ceiling-excluded": ("r.settlement_basis=2", "r.settlement_basis=-2"),
    }
    # A live run with an unresolved request: refused without the waiting-run exemption, accepted with it. Its case
    # keeps its label for the restricted guard and gains a -waiting twin for the complete guard. current-history stays
    # the complete guard's verdict on the history as it stands, which the stopped-pilot procedures read.
    live_cases = ("run-live-queued", *(f"other-run-{other[:8]}-live" for other in others))
    outcomes = {label: case(label, steps) for label, steps in accepted.items()}
    outcomes |= {label: case(label, steps, statement=without_waiting if label in live_cases else guard)
                 for label, steps in refused.items()}
    outcomes |= {f"{label}-waiting": case(f"{label}-waiting", refused[label]) for label in live_cases}
    outcomes["current-history"] = case("current-history")
    outcomes["current-history-without-waiting"] = case("current-history-without-waiting", statement=without_waiting)
    for label, (exact, replacement) in tightened.items():
        assert guard.count(exact) >= 1, label
        outcomes[label] = case(label, cancel, statement=guard.replace(exact, replacement))
    live = session(" ".join(f"SELECT state AS id FROM {jobs} {on_run};".split()), "run-state", True).stdout
    run_live = 'id = "0"' in live
    expected = {**{k: "accepted" for k in accepted}, **{k: "refused" for k in refused},
                **{k: "refused" for k in tightened}, "current-history": "accepted",
                "current-history-without-waiting": "refused" if run_live else "accepted",
                **{f"{k}-waiting": "accepted" for k in live_cases}}
    (evidence / "unresolved-run-outcomes.json").write_text(json.dumps(
        {"run": run, "stage": stage, "otherCancelledRuns": others, "runLiveBeforeCancel": run_live,
         "outcomes": outcomes}, indent=2) + "\n")
    wrong = {k: (v, expected[k]) for k, v in outcomes.items() if v != expected[k]}
    assert not wrong, wrong
finally:
    shutil.rmtree(copy, ignore_errors=True)
assert not copy.exists() and before == inventory(source), "pilot database changed during the test"
print(f"PASS: cancelled Build run with an unresolved request accepted; {len(refused) + len(tightened)} "
      f"negative cases refused; pilot unchanged")
