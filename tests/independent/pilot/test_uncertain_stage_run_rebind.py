"""Explicit native regression: sender rebind while a Build run waits to retry a sent stage whose outcome is unresolved.

A sealed Build run whose stage attempt was sent and then lost (cancelled in flight, connection dropped) keeps that
attempt ReconciliationRequired with an uncertain dispatch, counted at its full assumed output ceiling. With one attempt
per stage, the scheduler can never retry it. The operator's admitted stage renewal (`renew-admitted-stage`) names that
dispatch under a new qualification, and only then may one explicitly authorized successor (`continue/recovery` with
`uncertain=true`) retry it. Until that renewal proves continuity, the run's sealed policy names the former
qualification and it can send nothing under a new one. A credential refresh therefore has to rebind the sender while
the run stays Queued, uncancelled, at its interrupted stage. The rebind history guard must accept that shape, and only
that shape: any claim of the run, live or unexpired attempt, settled or holding unresolved attempt, unsettled or
holding completed attempt, foreign provider, run reservation or settlement, publication intent, or other lifecycle or
reason still blocks.

Run only with an authorized stopped pilot (or a verified cold copy of one) whose history holds such a run, and an
owner-private evidence directory. Like test_resumable_run_rebind.py:
- the pilot database is only read, to make a private copy inside the evidence directory;
- the exact Host guard is evaluated on that copy in single-user mode (no listener);
- each case mutates the copy inside a transaction that is rolled back;
- the copy is removed at the end.
Nothing authenticates, dispatches or writes the pilot.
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
QUEUED, LEASED, RECONCILIATION, COMPLETED = 0, 2, 4, 5          # ScheduledState
UNCERTAIN = 10                                                   # SchedulingReason.UncertainDispatch
REVISION_STAGE = 4                                               # BuildStage.AuthorRevision
REVISING, VERIFYING, BLOCKED = 5, 6, 11                          # BuildRunState
RUN_DEADLINE, UNCERTAIN_DISPATCH, EXECUTION_DEADLINE, INTEGRITY, REJECTED = 6, 11, 12, 14, 17   # BuildReasonCode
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
sql = evidence / "uncertain-stage-mixed-review-guard.sql"
subprocess.run([str(args.dotnet), str(assembly), str(policy_path), str(sql)],
               check=True, capture_output=True, text=True, timeout=60)
guard = re.sub(r"\s+", " ", sql.read_text())
assert not any(word in guard.upper() for word in (" UPDATE ", " INSERT ", " DELETE ", " DROP ", " ALTER "))
# Clause anchors and their exact counts: the run exemption, its use for the unresolved request's parent, and the
# unresolved-attempt requirement inside both.
clauses = {
    "run-exemption": (f"AND NOT ((j.state={QUEUED} AND j.governed AND j.claims=(SELECT count(DISTINCT own.lease_epoch)", 1),
    "request-exemption": (f"OR (parent.state={QUEUED} AND parent.governed AND parent.claims=(SELECT count(DISTINCT own.lease_epoch)", 1),
    "unresolved-required": ("AND EXISTS (SELECT FROM orchestration.scheduled_jobs unresolved", 2),
}
for name, (text, count) in clauses.items():
    assert guard.count(text) == count, f"uncertain-stage exemption clause missing from the generated guard: {name}"
# The completed-attempt condition of the run exemption is the first one after its start.
completed = f"stage.provider_id=j.provider_id AND stage.governed AND stage.state={COMPLETED}"
run_start = guard.index(clauses["run-exemption"][0])
completed_at = guard.index(completed, run_start)
assert completed_at < guard.index("AND NOT EXISTS (SELECT FROM orchestration.draft_publication_intents own", run_start)
pg_bin = Path(json.loads((profile / "local-settings").read_text())[0]).resolve(strict=True)


def inventory(root):
    return hashlib.sha256("\n".join(f"{p.relative_to(root)}:{p.stat().st_size}:{p.stat().st_mtime_ns}"
                                    for p in sorted(root.rglob("*")) if p.is_file()).encode()).hexdigest()


copy = evidence / "uncertain-stage-copy"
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
        (evidence / f"uncertain-stage-{label}.stderr").write_text(result.stderr)
        assert result.returncode == 0, label
        return result

    def ids(query, label):
        result = session(" ".join(query.split()), label, True)
        assert "ERROR:" not in result.stderr, label
        return re.findall(r'id = "([0-9a-f-]{36})"', result.stdout)

    prefix = "'v02-stage:'||replace(j.job_id::text,'-','')||':'"
    waiting = ids(f"""SELECT j.job_id AS id FROM orchestration.scheduled_jobs j JOIN orchestration.engineering_runs run
        ON run.run_id=j.job_id WHERE j.provider_id='{provider}' AND j.state={QUEUED} AND j.claims=0
        AND j.dispatch_id IS NULL AND run.state={REVISING} AND run.stage={REVISION_STAGE}
        AND EXISTS (SELECT FROM orchestration.scheduled_jobs s WHERE starts_with(s.work_reference,{prefix})
            AND s.state={RECONCILIATION} AND s.reason={UNCERTAIN} AND NOT s.terminal_confirmed)
        ORDER BY 1;""", "preflight-waiting")
    assert len(waiting) == 1, "no single Build run waiting at its revision with an unresolved attempt in this history"
    run = waiting[0]
    hex_run = run.replace("-", "")
    revision, = ids(f"""SELECT s.job_id AS id FROM orchestration.scheduled_jobs s
        WHERE starts_with(s.work_reference,'v02-stage:{hex_run}:') AND s.state={RECONCILIATION};""", "preflight-revision")
    review, = ids(f"""SELECT s.job_id AS id FROM orchestration.scheduled_jobs s
        WHERE starts_with(s.work_reference,'v02-stage:{hex_run}:') AND split_part(s.work_reference,':',4)='review';""",
                  "preflight-review")
    other, = ids(f"""SELECT s.job_id AS id FROM orchestration.scheduled_jobs s WHERE s.provider_id='{provider}'
        AND s.state={COMPLETED} AND s.terminal_confirmed AND s.work_reference LIKE 'v02-stage:%'
        AND NOT starts_with(s.work_reference,'v02-stage:{hex_run}:') ORDER BY 1 LIMIT 1;""", "preflight-other")

    def case(label, mutations=(), statement=None):
        statement = statement or guard
        steps = [f"DO $case$ BEGIN {m}; IF NOT FOUND THEN RAISE EXCEPTION 'case matched nothing'; END IF; END $case$;"
                 for m in mutations]
        text = "\n".join(["BEGIN;", *steps, statement, "ROLLBACK;"]) if steps else statement
        errors = [line for line in session(text, label, not steps).stderr.splitlines() if "ERROR:" in line]
        return "refused" if errors and all(REFUSAL in e for e in errors) else "accepted" if not errors else "error"

    jobs, runs = "orchestration.scheduled_jobs", "orchestration.engineering_runs"
    reservations, settlements = "accounting.resource_reservations", "accounting.settlement_events"
    on_job, on_run = f"WHERE job_id='{run}'", f"WHERE run_id='{run}'"
    on_revision, on_review = f"WHERE job_id='{revision}'", f"WHERE job_id='{review}'"
    stage_of = lambda role: f"v02-stage:{hex_run}:{'0' * 32}:{role}:{'0' * 64}"
    accepted = {
        "current-history": [],
        "blocked-uncertain": [f"UPDATE {runs} SET state={BLOCKED}, resume_to={REVISING}, "
                              f"blocked_reason={UNCERTAIN_DISPATCH} {on_run}"],
        "blocked-execution-deadline": [f"UPDATE {runs} SET state={BLOCKED}, resume_to={REVISING}, "
                                       f"blocked_reason={EXECUTION_DEADLINE} {on_run}"],
        "blocked-run-deadline": [f"UPDATE {runs} SET state={BLOCKED}, resume_to={REVISING}, "
                                 f"blocked_reason={RUN_DEADLINE} {on_run}"],
    }
    refused = {
        "run-claimed": [f"UPDATE {jobs} SET claims=1 {on_job}"],
        "run-ungoverned": [f"UPDATE {jobs} SET governed=false {on_job}"],
        "lifecycle-verifying": [f"UPDATE {runs} SET state={VERIFYING} {on_run}"],
        "integrity-block": [f"UPDATE {runs} SET state={BLOCKED}, resume_to={REVISING}, blocked_reason={INTEGRITY} {on_run}"],
        "rejected-block": [f"UPDATE {runs} SET state={BLOCKED}, resume_to={REVISING}, blocked_reason={REJECTED} {on_run}"],
        "revision-live": [f"UPDATE {jobs} SET state={LEASED} {on_revision}"],
        "revision-unexpired-lease": [f"UPDATE {jobs} SET lease_expires_at=clock_timestamp()+interval '1 hour' {on_revision}"],
        "revision-terminal-settlement": [f"UPDATE {settlements} SET terminal_confirmed=true {on_revision}"],
        "revision-confirmed": [f"UPDATE {jobs} SET terminal_confirmed=true {on_revision}"],
        "revision-foreign-provider": [f"UPDATE {jobs} SET provider_id='independent-foreign-provider' {on_revision}"],
        "review-unconfirmed": [f"UPDATE {jobs} SET terminal_confirmed=false {on_review}"],
        "review-settlement-unconfirmed": [f"UPDATE {settlements} SET terminal_confirmed=false {on_review}"],
        "review-holding": [f"UPDATE {reservations} SET settlement_basis=3, held_amount=reserved_amount, actual_amount=NULL "
                           f"{on_review} AND reservation_class=2 AND reserved_amount>0"],
        "review-foreign-provider": [f"UPDATE {jobs} SET provider_id='independent-foreign-provider' {on_review}"],
        "later-stage-live": [f"UPDATE {jobs} SET work_reference='{stage_of('review-revision')}', state={LEASED}, "
                             f"terminal_confirmed=false WHERE job_id='{other}'"],
        "run-reservation": [f"INSERT INTO {reservations} SELECT '{run}', lease_epoch, account_id, reserved_amount, 0, 0, "
                            f"reservation_class, settlement_basis, released_at FROM {reservations} {on_review} LIMIT 1"],
        "run-publication-intent": [f"INSERT INTO orchestration.draft_publication_intents VALUES "
                                   f"(repeat('C', 64), '{run}', '{{}}'::jsonb)"],
    }
    # Each clause of the new branch must carry the decision on the real history: weakening one refuses.
    run_anchor, request_anchor = clauses["run-exemption"][0], clauses["request-exemption"][0]
    tightened = {
        "run-exemption-removed": guard.replace(run_anchor, run_anchor.replace(f"j.state={QUEUED}", f"j.state=-{QUEUED + 1}")),
        "request-exemption-removed": guard.replace(request_anchor, request_anchor.replace(
            f"parent.state={QUEUED}", f"parent.state=-{QUEUED + 1}")),
        "unresolved-required-inverted": guard.replace(clauses["unresolved-required"][0],
                                                      "AND NOT EXISTS (SELECT FROM orchestration.scheduled_jobs unresolved"),
        "completed-attempts-excluded": guard[:completed_at] + completed.replace(
            f"stage.state={COMPLETED}", f"stage.state=-{COMPLETED}") + guard[completed_at + len(completed):],
    }
    assert all(statement != guard for statement in tightened.values())
    outcomes = {label: case(label, steps) for label, steps in accepted.items()}
    outcomes |= {label: case(label, steps) for label, steps in refused.items()}
    for label, statement in tightened.items():
        outcomes[label] = case(label, (), statement)
    expected = {**{k: "accepted" for k in accepted}, **{k: "refused" for k in refused}, **{k: "refused" for k in tightened}}
    (evidence / "uncertain-stage-outcomes.json").write_text(json.dumps(
        {"run": run, "revision": revision, "review": review, "outcomes": outcomes}, indent=2) + "\n")
    wrong = {k: (v, expected[k]) for k, v in outcomes.items() if v != expected[k]}
    assert not wrong, wrong
finally:
    shutil.rmtree(copy, ignore_errors=True)
assert not copy.exists() and before == inventory(source), "pilot database changed during the test"
print(f"PASS: Build run waiting to retry an unresolved stage accepted in {len(accepted)} shapes; "
      f"{len(refused) + len(tightened)} negative cases refused; pilot unchanged")
