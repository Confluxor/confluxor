"""Explicit native regression: sender rebind with an unresolved request of a finished run, and between revision rounds.

Two shapes the rebind history guard must accept, and only as described:

1. A Build run that finished (its lifecycle Failed, its job Rejected) after one of its stages was retried past a sent
   request whose outcome is still unresolved. The request keeps its uncertain outcome and its full assumed output
   ceiling, as it does for a cancelled run; the finished run can never send it again.
2. A Build run at a revision stage of any round that was never registered: its grant lapsed first (the lifecycle stays
   Revising or Reviewing) or the scheduler blocked it on a pinned deadline. Every attempt belongs to an earlier stage and is settled (or is such an unresolved request). It sends
   nothing until an admitted stage renewal proves continuity under the new qualification. The waiting stage may itself
   have an attempt only when that attempt is confirmed output-limited, and the run is blocked on it or retired it, or
   when the sender attested it as never sent and the run is open or blocked on a pinned deadline. A run that waits for
   its final verification, or was blocked there on a pinned deadline, has only finished stages.

Run only with an authorized stopped pilot (or a verified cold copy of one) and an owner-private evidence directory. The
history must hold a failed run with an unresolved request, and a failed run with settled stages only, which the second
shape is derived from inside a rolled-back transaction. Like test_uncertain_stage_run_rebind.py, the pilot database is
only read to make a private copy, the exact Host guard is evaluated on that copy in single-user mode, and the copy is
removed at the end. Nothing authenticates, dispatches or writes the pilot.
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
QUEUED, LEASED, RECONCILIATION, COMPLETED, REJECTED_JOB = 0, 2, 4, 5, 7      # ScheduledState
UNCERTAIN = 10                                                               # SchedulingReason.UncertainDispatch
REVIEW, AUTHOR_REVISION, REVIEW_REVISION, VERIFY = 3, 4, 5, 6                           # BuildStage
REVIEWING, REVISING, VERIFYING, BLOCKED, FAILED = 4, 5, 6, 11, 12                          # BuildRunState
RUN_DEADLINE, EXECUTION_DEADLINE, REVIEW_REJECTED, INPUT_LIMIT, OUTPUT_LIMIT = 6, 12, 17, 23, 7                # BuildReasonCode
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
sql = evidence / "finished-and-waiting-mixed-review-guard.sql"
subprocess.run([str(args.dotnet), str(assembly), str(policy_path), str(sql)],
               check=True, capture_output=True, text=True, timeout=60)
guard = re.sub(r"\s+", " ", sql.read_text())
assert not any(word in guard.upper() for word in (" UPDATE ", " INSERT ", " DELETE ", " DROP ", " ALTER "))
clauses = {
    "finished-stage": (f"AND NOT ((j.state={REJECTED_JOB} AND NOT j.terminal_confirmed", 1),
    "finished-parent": (f"OR (parent.state={REJECTED_JOB} AND NOT parent.terminal_confirmed", 1),
    "waiting-position": (f"AND (run.stage={AUTHOR_REVISION} AND run.resume_to={REVISING} "
                         f"OR run.stage={REVIEW_REVISION} AND run.resume_to={REVIEWING})", 2),
    "lapsed-position": (f"AND (run.stage={AUTHOR_REVISION} AND run.state={REVISING} "
                        f"OR run.stage={REVIEW_REVISION} AND run.state={REVIEWING} ", 2),
    "released-claims": ("(own.held_amount<>0 OR own.actual_amount IS DISTINCT FROM 0)", 9),
    "earlier-only": (">= (run.stage_ordinal, run.stage::integer)", 2),
}
for name, (text, count) in clauses.items():
    found = guard.count(text)
    assert found == count, f"clause {name}: {found} occurrences in the generated guard"
pg_bin = Path(json.loads((profile / "local-settings").read_text())[0]).resolve(strict=True)


def inventory(root):
    return hashlib.sha256("\n".join(f"{p.relative_to(root)}:{p.stat().st_size}:{p.stat().st_mtime_ns}"
                                    for p in sorted(root.rglob("*")) if p.is_file()).encode()).hexdigest()


copy = evidence / "finished-and-waiting-copy"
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
        (evidence / f"finished-and-waiting-{label}.stderr").write_text(result.stderr)
        assert result.returncode == 0, label
        return result

    def ids(query, label):
        result = session(" ".join(query.split()), label, True)
        assert "ERROR:" not in result.stderr, label
        return re.findall(r'id = "([0-9a-f-]{36})"', result.stdout)

    prefix = "'v02-stage:'||replace(j.job_id::text,'-','')||':'"
    unresolved = f"s.state={RECONCILIATION} AND s.reason={UNCERTAIN} AND NOT s.terminal_confirmed"
    failed = (f"SELECT j.job_id AS id FROM orchestration.scheduled_jobs j JOIN orchestration.engineering_runs run ON "
              f"run.run_id=j.job_id WHERE j.provider_id='{provider}' AND j.state={REJECTED_JOB} AND run.state={FAILED} "
              f"AND run.stage={REVIEW_REVISION} AND EXISTS (SELECT FROM orchestration.scheduled_jobs s "
              f"WHERE starts_with(s.work_reference,{prefix}))")
    some = f"(SELECT FROM orchestration.scheduled_jobs s WHERE starts_with(s.work_reference,{prefix}) AND {unresolved})"
    finished, *_ = ids(f"{failed} AND EXISTS {some} ORDER BY 1;", "preflight-finished") or [None]
    settled, *_ = ids(f"{failed} AND NOT EXISTS {some} ORDER BY 1;", "preflight-settled") or [None]
    assert finished and settled, "this history lacks a failed run with an unresolved request or one without"

    def stage_job(run, role, state=COMPLETED):
        return ids(f"""SELECT s.job_id AS id FROM orchestration.scheduled_jobs s WHERE s.state={state} AND
            starts_with(s.work_reference,'v02-stage:{run.replace('-', '')}:')
            AND split_part(s.work_reference,':',4)='{role}';""", f"preflight-{role}-{state}")[0]

    request = stage_job(finished, "author-revision", RECONCILIATION)
    successor = stage_job(finished, "author-revision")
    reviewed = stage_job(settled, "review-revision")

    def case(label, mutations=(), statement=None):
        statement = statement or guard
        steps = [f"DO $case$ BEGIN {m}; IF NOT FOUND THEN RAISE EXCEPTION 'case matched nothing'; END IF; END $case$;"
                 for m in mutations]
        text = "\n".join(["BEGIN;", *steps, statement, "ROLLBACK;"]) if steps else statement
        errors = [line for line in session(text, label, not steps).stderr.splitlines() if "ERROR:" in line]
        return "refused" if errors and all(REFUSAL in e for e in errors) else "accepted" if not errors else "error"

    jobs, runs = "orchestration.scheduled_jobs", "orchestration.engineering_runs"
    reservations, settlements = "accounting.resource_reservations", "accounting.settlement_events"
    on = lambda job: f"WHERE job_id='{job}'"

    def waiting(run=settled, stage=AUTHOR_REVISION, ordinal=2, resume=REVISING, reason=EXECUTION_DEADLINE):
        return [f"UPDATE {jobs} SET state={QUEUED}, reason=0, terminal_confirmed=false {on(run)}",
                f"UPDATE {runs} SET state={BLOCKED}, stage={stage}, stage_ordinal={ordinal}, resume_to={resume}, "
                f"blocked_reason={reason} WHERE run_id='{run}'"]

    def lapsed(run=settled, stage=AUTHOR_REVISION, ordinal=2, state=REVISING):
        return [f"UPDATE {jobs} SET state={QUEUED}, reason=0, terminal_confirmed=false {on(run)}",
                f"UPDATE {runs} SET state={state}, stage={stage}, stage_ordinal={ordinal}, resume_to=NULL, "
                f"blocked_reason=NULL WHERE run_id='{run}'"]

    def role(job, name):
        return f"UPDATE {jobs} SET work_reference=regexp_replace(work_reference, ':[a-z0-9-]+:([A-Fa-f0-9]+)$', ':{name}:\\1') {on(job)}"

    def returned(run, claims=1, held="0", actual="0"):
        """The run job was claimed for a local check that failed: its reservation was released with zero use."""
        return [f"INSERT INTO {reservations} SELECT '{run}', 1, account_id, reserved_amount, {held}, {actual}, "
                f"reservation_class, settlement_basis, released_at FROM {reservations} {on(reviewed)} "
                f"AND reserved_amount>0 LIMIT 1",
                f"UPDATE {jobs} SET claims={claims}, maximum_claims=greatest(maximum_claims, {claims}) {on(run)}"]

    OUTPUTS, EVENTS = "orchestration.engineering_stage_outputs", "orchestration.clarification_events"
    limit = f"'build-output-limit:'||replace((SELECT dispatch_id::text FROM {jobs} {on(reviewed)}),'-','')"

    def limited(reason=OUTPUT_LIMIT, reference=limit):
        """The settled run's last review becomes a confirmed output-limited attempt of the stage the run waits at."""
        return [*waiting(stage=REVIEW_REVISION, ordinal=1, resume=REVIEWING, reason=reason),
                f"DELETE FROM {OUTPUTS} {on(reviewed)}",
                f"UPDATE {settlements} SET evidence_reference={reference} {on(reviewed)} AND terminal_confirmed"]

    def retired(job=reviewed):
        """The same run after the renewal that retired the attempt: its checkpoint names it and the stage is open."""
        return [*limited(), f"UPDATE {runs} SET state={REVIEWING}, resume_to=NULL, blocked_reason=NULL WHERE run_id='{settled}'",
                f"UPDATE {EVENTS} SET payload=jsonb_set(payload,'{{Inputs,RetiredBuildStages}}',(SELECT jsonb_build_array("
                f"jsonb_build_object('Job',job_id,'Dispatch',dispatch_id)) FROM {jobs} {on(job)})) {on(settled)} AND job_version="
                f"(SELECT max(job_version) FROM {EVENTS} {on(settled)})"]

    not_sent = f"'build-not-sent:'||replace((SELECT dispatch_id::text FROM {jobs} {on(reviewed)}),'-','')"
    zero = f"UPDATE {settlements} SET observations='[]'::jsonb {on(reviewed)}"

    def unsent(reference=not_sent, start=None):
        """The settled run's last review becomes an attested non-send of the stage the run waits at."""
        return [*(start or waiting(stage=REVIEW_REVISION, ordinal=1, resume=REVIEWING)),
                f"DELETE FROM {OUTPUTS} {on(reviewed)}", zero,
                f"UPDATE {reservations} SET held_amount=0, actual_amount=0 {on(reviewed)}",
                f"UPDATE {settlements} SET evidence_reference={reference} {on(reviewed)} AND terminal_confirmed"]

    accepted = {
        "unsent": unsent(),
        "unsent-run-deadline": unsent(start=waiting(stage=REVIEW_REVISION, ordinal=1, resume=REVIEWING, reason=RUN_DEADLINE)),
        "unsent-lapsed": unsent(start=lapsed(stage=REVIEW_REVISION, ordinal=1, state=REVIEWING)),
        "output-limited": limited(),
        "output-limited-retired": retired(),
        "waiting-after-a-failed-check": [*waiting(), *returned(settled)],
        "lapsed-after-a-failed-check": [*lapsed(), *returned(settled)],
        "finished-after-a-failed-check": returned(finished),
        "settled-after-a-failed-check": returned(settled),
        "current-history": [],
        "waiting-round-2": waiting(),
        "waiting-run-deadline": waiting(reason=RUN_DEADLINE),
        "waiting-input-limit": waiting(reason=INPUT_LIMIT),
        "waiting-review-of-round-2": [*waiting(stage=REVIEW_REVISION, resume=REVIEWING), role(reviewed, "author-revision-2")],
        "waiting-after-an-unresolved-request": waiting(finished),
        "lapsed-round-2": lapsed(),
        # Every stage is finished and only the contained local verification is left.
        "waiting-verification": waiting(stage=VERIFY, ordinal=1, resume=VERIFYING),
        "waiting-verification-run-deadline": waiting(stage=VERIFY, ordinal=1, resume=VERIFYING, reason=RUN_DEADLINE),
        "lapsed-verification": lapsed(stage=VERIFY, ordinal=1, state=VERIFYING),
        "lapsed-review-of-round-2": [*lapsed(stage=REVIEW_REVISION, state=REVIEWING), role(reviewed, "author-revision-2")],
        "lapsed-after-an-unresolved-request": lapsed(finished),
    }
    refused = {
        # The finished run and its unresolved request.
        "finished-lifecycle-open": [f"UPDATE {runs} SET state={REVISING} WHERE run_id='{finished}'"],
        "finished-job-claimed": [f"UPDATE {jobs} SET claims=1 {on(finished)}"],
        "finished-job-ungoverned": [f"UPDATE {jobs} SET governed=false {on(finished)}"],
        "request-live": [f"UPDATE {jobs} SET state={LEASED} {on(request)}"],
        "request-unexpired-lease": [f"UPDATE {jobs} SET lease_expires_at=clock_timestamp()+interval '1 hour' {on(request)}"],
        "request-terminal-settlement": [f"UPDATE {settlements} SET terminal_confirmed=true {on(request)}"],
        "request-foreign-provider": [f"UPDATE {jobs} SET provider_id='independent-foreign-provider' {on(request)}"],
        "successor-unconfirmed": [f"UPDATE {jobs} SET terminal_confirmed=false {on(successor)}"],
        "successor-holding": [f"UPDATE {reservations} SET settlement_basis=3, held_amount=reserved_amount, actual_amount=NULL "
                              f"{on(successor)} AND reservation_class=2 AND reserved_amount>0"],
        "finished-claim-used": returned(finished, actual="1"),
        "finished-claim-without-its-reservation": returned(finished, claims=2),
        # The attested non-send of the waiting stage.
        "unsent-input-block": unsent(start=waiting(stage=REVIEW_REVISION, ordinal=1, resume=REVIEWING, reason=INPUT_LIMIT)),
        "unsent-other-settlement": unsent("'execution:'||replace(gen_random_uuid()::text,'-','')"),
        "unsent-other-dispatch": unsent("'build-not-sent:'||replace(gen_random_uuid()::text,'-','')"),
        "unsent-reporting-usage": [*unsent(), f"UPDATE {settlements} SET observations="
                                   f"'[{{\"Amount\": 1, \"Resource\": {{\"Kind\": 5}}}}]'::jsonb {on(reviewed)}"],
        "unsent-used": [*unsent(), f"UPDATE {reservations} SET actual_amount=1 {on(reviewed)} AND reserved_amount>1"],
        "unsent-holding": [*unsent(), f"UPDATE {reservations} SET settlement_basis=3, held_amount=reserved_amount, "
                           f"actual_amount=NULL {on(reviewed)} AND reservation_class=2 AND reserved_amount>0"],
        "unsent-unconfirmed": [*unsent(), f"UPDATE {jobs} SET terminal_confirmed=false {on(reviewed)}"],
        "unsent-unresolved": [*unsent(), f"UPDATE {jobs} SET state={RECONCILIATION}, reason={UNCERTAIN}, "
                              f"terminal_confirmed=false {on(reviewed)}"],
        "unsent-foreign-provider": [*unsent(), f"UPDATE {jobs} SET provider_id='independent-foreign-provider' {on(reviewed)}"],
        "unsent-later-attempt": [*unsent(), f"UPDATE {runs} SET stage={AUTHOR_REVISION}, resume_to={REVISING} "
                                 f"WHERE run_id='{settled}'"],
        "unsent-with-output": [step for step in unsent() if not step.startswith("DELETE")],
        # The confirmed output-limited attempt of the waiting stage.
        "output-limited-other-block": limited(reason=EXECUTION_DEADLINE),
        "output-limited-input-block": limited(reason=INPUT_LIMIT),
        "output-limited-other-settlement": limited(reference="'execution:'||replace(gen_random_uuid()::text,'-','')"),
        "output-limited-other-dispatch": limited(reference="'build-output-limit:'||replace(gen_random_uuid()::text,'-','')"),
        "output-limited-with-output": [*waiting(stage=REVIEW_REVISION, ordinal=1, resume=REVIEWING, reason=OUTPUT_LIMIT),
                                       f"UPDATE {settlements} SET evidence_reference={limit} {on(reviewed)} AND terminal_confirmed",
                                       f"UPDATE {OUTPUTS} SET attempt=attempt {on(reviewed)}"],
        "output-limited-unconfirmed": [*limited(), f"UPDATE {jobs} SET terminal_confirmed=false {on(reviewed)}"],
        "output-limited-unresolved": [*limited(), f"UPDATE {jobs} SET state={RECONCILIATION}, reason={UNCERTAIN}, "
                                      f"terminal_confirmed=false {on(reviewed)}"],
        "output-limited-holding": [*limited(), f"UPDATE {reservations} SET settlement_basis=3, held_amount=reserved_amount, "
                                   f"actual_amount=NULL {on(reviewed)} AND reservation_class=2 AND reserved_amount>0"],
        "output-limited-foreign-provider": [*limited(), f"UPDATE {jobs} SET provider_id='independent-foreign-provider' {on(reviewed)}"],
        "output-limited-without-attempt": waiting(reason=OUTPUT_LIMIT),
        "output-limited-later-attempt": [*limited(), f"UPDATE {runs} SET stage={AUTHOR_REVISION}, resume_to={REVISING} "
                                         f"WHERE run_id='{settled}'"],
        "output-limited-not-retired": [*limited(), f"UPDATE {runs} SET state={REVIEWING}, resume_to=NULL, blocked_reason=NULL "
                                       f"WHERE run_id='{settled}'"],
        "output-limited-other-retired": retired(successor),
        # The run waiting between rounds.
        "lapsed-claim-used": [*lapsed(), *returned(settled, actual="1")],
        "lapsed-claim-unsettled": [*lapsed(), *returned(settled, held="reserved_amount", actual="NULL")],
        "lapsed-claim-without-its-reservation": [*lapsed(), *returned(settled, claims=2)],
        "waiting-verification-other-reason": waiting(stage=VERIFY, ordinal=1, resume=VERIFYING, reason=REVIEW_REJECTED),
        "waiting-verification-other-resume-target": waiting(stage=VERIFY, ordinal=1, resume=REVIEWING),
        "waiting-verification-claimed": [*waiting(stage=VERIFY, ordinal=1, resume=VERIFYING), f"UPDATE {jobs} SET claims=1 {on(settled)}"],
        "waiting-verification-later-attempt": waiting(stage=VERIFY, ordinal=0, resume=VERIFYING),
        "waiting-verification-stage-live": [*waiting(stage=VERIFY, ordinal=1, resume=VERIFYING),
                                            f"UPDATE {jobs} SET state={LEASED}, terminal_confirmed=false {on(reviewed)}"],
        "waiting-claimed": [*waiting(), f"UPDATE {jobs} SET claims=1 {on(settled)}"],
        "waiting-ungoverned": [*waiting(), f"UPDATE {jobs} SET governed=false {on(settled)}"],
        "waiting-other-reason": waiting(reason=REVIEW_REJECTED),
        "waiting-other-resume-target": waiting(resume=REVIEWING),
        "lapsed-other-state": lapsed(state=REVIEWING),
        "lapsed-review-other-state": lapsed(stage=REVIEW_REVISION, state=REVISING),
        "lapsed-claimed": [*lapsed(), f"UPDATE {jobs} SET claims=1 {on(settled)}"],
        "lapsed-stage-already-attempted": lapsed(ordinal=1),
        "lapsed-same-stage-attempt": [*lapsed(), role(reviewed, "author-revision-2")],
        "lapsed-stage-live": [*lapsed(), f"UPDATE {jobs} SET state={LEASED}, terminal_confirmed=false {on(reviewed)}"],
        "lapsed-run-reservation": [*lapsed(), f"INSERT INTO {reservations} SELECT '{settled}', lease_epoch, account_id, "
                                   f"reserved_amount, 0, 0, reservation_class, settlement_basis, released_at "
                                   f"FROM {reservations} {on(reviewed)} LIMIT 1"],
        "waiting-stage-already-attempted": waiting(ordinal=1),
        "waiting-later-attempt": [*waiting(), role(reviewed, "review-revision-2")],
        "waiting-same-stage-attempt": [*waiting(), role(reviewed, "author-revision-2")],
        "waiting-unknown-role": [*waiting(), role(reviewed, "review-revision-9")],
        "waiting-parallel-role": [*waiting(), role(reviewed, "coauthor")],
        "waiting-stage-live": [*waiting(), f"UPDATE {jobs} SET state={LEASED}, terminal_confirmed=false {on(reviewed)}"],
        "waiting-stage-unsettled": [*waiting(), f"UPDATE {settlements} SET terminal_confirmed=false {on(reviewed)}"],
        "waiting-stage-holding": [*waiting(), f"UPDATE {reservations} SET settlement_basis=3, held_amount=reserved_amount, "
                                  f"actual_amount=NULL {on(reviewed)} AND reservation_class=2 AND reserved_amount>0"],
        "waiting-run-reservation": [*waiting(), f"INSERT INTO {reservations} SELECT '{settled}', lease_epoch, account_id, "
                                    f"reserved_amount, 0, 0, reservation_class, settlement_basis, released_at "
                                    f"FROM {reservations} {on(reviewed)} LIMIT 1"],
        "waiting-publication-intent": [*waiting(), f"INSERT INTO orchestration.draft_publication_intents VALUES "
                                       f"(repeat('D', 64), '{settled}', '{{}}'::jsonb)"],
    }
    # Each new clause must carry the decision: without it the same history is refused.
    def without(name):
        text, _ = clauses[name]
        changed = guard.replace(text, text.replace("=", "=-", 1) if "state=" in text else text.replace("run.stage=", "run.stage=-"))
        assert changed != guard, name
        return changed

    tightened = {
        "finished-stage-removed": ([], without("finished-stage")),
        "finished-parent-removed": ([], without("finished-parent")),
        "waiting-position-removed": (waiting(), without("waiting-position")),
        "lapsed-position-removed": (lapsed(), without("lapsed-position")),
    }
    outcomes = {label: case(label, steps) for label, steps in (accepted | refused).items()}
    outcomes |= {label: case(label, steps, statement) for label, (steps, statement) in tightened.items()}
    expected = {**{k: "accepted" for k in accepted}, **{k: "refused" for k in refused}, **{k: "refused" for k in tightened}}
    (evidence / "finished-and-waiting-outcomes.json").write_text(json.dumps(
        {"finished": finished, "settled": settled, "request": request, "outcomes": outcomes}, indent=2) + "\n")
    wrong = {k: (v, expected[k]) for k, v in outcomes.items() if v != expected[k]}
    assert not wrong, wrong
finally:
    shutil.rmtree(copy, ignore_errors=True)
assert not copy.exists() and before == inventory(source), "pilot database changed during the test"
print(f"PASS: finished and between-round Build runs accepted in {len(accepted)} shapes; "
      f"{len(refused) + len(tightened)} negative cases refused; pilot unchanged")
