"""Explicit native regression: sender rebind after a cancelled Build run that was blocked before any stage existed.

The scheduler blocks a sealed Build run with ExecutionDeadlineExceeded or RunDeadlineExceeded when its first stage can
no longer start inside the pinned stage window. If no stage attempt was ever created, the run sent nothing.
`run cancel` then makes its undispatched job Cancelled and terminally confirmed (SchedulingTransaction.Cancel). The
rebind history guard must accept that shape, and only that shape. It must still refuse a confirmed job for any
other lifecycle. The cases hold before and after the real cancellation: each one sets the job's state explicitly.

Run only with an authorized stopped pilot whose history holds such a run, and an owner-private evidence directory.
Like test_terminal_run_rebind.py:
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
CANCELLED, REJECTED, QUEUED = 6, 7, 0                     # ScheduledState
REASON_CANCELLED = 16                                     # SchedulingReason.Cancelled
BLOCKED, REVISING, FAILED = 11, 5, 12                     # BuildRunState
EXECUTION_DEADLINE, RUN_DEADLINE, BUDGET_EXHAUSTED = 12, 6, 7   # BuildReasonCode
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
sql = evidence / "blocked-run-mixed-review-guard.sql"
subprocess.run([str(args.dotnet), str(assembly), str(policy_path), str(sql)],
               check=True, capture_output=True, text=True, timeout=60)
guard = re.sub(r"\s+", " ", sql.read_text())
assert not any(word in guard.upper() for word in (" UPDATE ", " INSERT ", " DELETE ", " DROP ", " ALTER "))
clauses = {
    "lifecycle": f"run.state IN ({FAILED}, 13, {BLOCKED})",
    "unconfirmed-branch": f"AND (run.state<>{BLOCKED} AND NOT j.terminal_confirmed OR",
    "blocked-branch": f"OR run.state={BLOCKED} AND j.state={CANCELLED} AND j.terminal_confirmed AND",
    "deadline-reasons": f"j.terminal_confirmed AND run.blocked_reason IN ( {EXECUTION_DEADLINE}, {RUN_DEADLINE})",
    "stage-free": "AND NOT EXISTS (SELECT FROM orchestration.scheduled_jobs attempted",
}
for name, text in clauses.items():
    assert guard.count(text) == 1, f"blocked-run exemption clause missing from the generated guard: {name}"
pg_bin = Path(json.loads((profile / "local-settings").read_text())[0]).resolve(strict=True)


def inventory(root):
    return hashlib.sha256("\n".join(f"{p.relative_to(root)}:{p.stat().st_size}:{p.stat().st_mtime_ns}"
                                    for p in sorted(root.rglob("*")) if p.is_file()).encode()).hexdigest()


copy = evidence / "blocked-run-copy"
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
        (evidence / f"blocked-run-{label}.stderr").write_text(result.stderr)
        assert result.returncode == 0, label
        return result

    def ids(query, label):
        result = session(" ".join(query.split()), label, True)
        assert "ERROR:" not in result.stderr, label
        return re.findall(r'id = "([0-9a-f-]{36})"', result.stdout)

    blocked = ids(f"""SELECT j.job_id AS id FROM orchestration.scheduled_jobs j JOIN orchestration.engineering_runs run
        ON run.run_id=j.job_id WHERE j.provider_id='{provider}' AND j.state IN ({QUEUED},{CANCELLED}) AND run.state={BLOCKED}
        AND run.blocked_reason IN ({EXECUTION_DEADLINE},{RUN_DEADLINE}) AND j.claims=0 AND j.dispatch_id IS NULL
        AND NOT EXISTS (SELECT FROM orchestration.scheduled_jobs s
            WHERE starts_with(s.work_reference,'v02-stage:'||replace(j.job_id::text,'-','')||':')) ORDER BY 1;""",
                  "preflight-blocked")
    assert len(blocked) == 1, "no single never-staged, deadline-blocked Build run in this history"
    run = blocked[0]
    stage, = ids("""SELECT s.job_id AS id FROM orchestration.scheduled_jobs s WHERE s.state=5
        AND starts_with(s.work_reference,'v02-stage:') ORDER BY s.job_id LIMIT 1;""", "preflight-stage")

    def case(label, mutations=(), statement=None):
        statement = statement or guard
        steps = [f"DO $case$ BEGIN {m}; IF NOT FOUND THEN RAISE EXCEPTION 'case matched nothing'; END IF; END $case$;"
                 for m in mutations]
        text = "\n".join(["BEGIN;", *steps, statement, "ROLLBACK;"]) if steps else statement
        errors = [line for line in session(text, label, not steps).stderr.splitlines() if "ERROR:" in line]
        return "refused" if errors and all(REFUSAL in e for e in errors) else "accepted" if not errors else "error"

    jobs, runs = "orchestration.scheduled_jobs", "orchestration.engineering_runs"
    on_job, on_run = f"WHERE job_id='{run}'", f"WHERE run_id='{run}'"
    # Exactly what `run cancel` persists for a Queued, undispatched job.
    cancel = (f"UPDATE {jobs} SET state={CANCELLED}, terminal_confirmed=true, lease_expires_at=NULL, "
              f"reason={REASON_CANCELLED}, version=version+1 {on_job}")
    accepted = {
        "blocked-run-cancelled": [cancel],
        "blocked-run-cancelled-run-deadline": [cancel, f"UPDATE {runs} SET blocked_reason={RUN_DEADLINE} {on_run}"],
        # Contract change (cancelled interrupted run exemption): a cancelled run whose only stage attempt is
        # Completed, confirmed and terminally settled with nothing held is inert history, like a terminal run.
        "blocked-run-with-stage": [cancel, f"UPDATE {jobs} SET work_reference='v02-stage:{run.replace('-', '')}:author:0' "
                                           f"WHERE job_id='{stage}'"],
    }
    refused = {
        "blocked-run-queued": [f"UPDATE {jobs} SET state={QUEUED}, terminal_confirmed=false {on_job}"],
        "blocked-run-cancel-unconfirmed": [cancel, f"UPDATE {jobs} SET terminal_confirmed=false {on_job}"],
        "blocked-run-rejected-job": [cancel, f"UPDATE {jobs} SET state={REJECTED} {on_job}"],
        "blocked-run-rejected-unconfirmed": [f"UPDATE {jobs} SET state={REJECTED}, terminal_confirmed=false {on_job}"],
        "blocked-run-other-reason": [cancel, f"UPDATE {runs} SET blocked_reason={BUDGET_EXHAUSTED} {on_run}"],
        # engineering_runs_check and _check1: a reason and a resume target exist only while the lifecycle is Blocked.
        "blocked-run-lifecycle-revising": [cancel, f"UPDATE {runs} SET state={REVISING}, blocked_reason=NULL, resume_to=NULL "
                                                   f"{on_run}"],
        "blocked-run-claimed": [cancel, f"UPDATE {jobs} SET claims=1 {on_job}"],
        # A Cancelled job cannot hold a lease or dispatch (scheduled_jobs_check1, _check5), so those shapes need no case.
        # A confirmed job stays refused for a finished lifecycle: only the Blocked branch accepts confirmation.
        "confirmed-job-failed-lifecycle": [cancel, f"UPDATE {runs} SET state={FAILED}, blocked_reason=NULL, resume_to=NULL "
                                                   f"{on_run}"],
        # A stage attempt that is still live keeps the cancelled blocked run refused under every branch.
        "blocked-run-with-unsettled-stage": [cancel, f"UPDATE {jobs} SET work_reference='v02-stage:{run.replace('-', '')}"
                                                     f":author:0', state=2, terminal_confirmed=false WHERE job_id='{stage}'"],
        "blocked-run-reservation": [cancel, f"INSERT INTO accounting.resource_reservations SELECT '{run}', lease_epoch, "
                                            f"account_id, reserved_amount, 0, 0, reservation_class, settlement_basis, "
                                            f"released_at FROM accounting.resource_reservations WHERE job_id='{stage}' LIMIT 1"],
        "blocked-run-publication-intent": [cancel, f"INSERT INTO orchestration.draft_publication_intents VALUES "
                                                   f"(repeat('B', 64), '{run}', '{{}}'::jsonb)"],
    }
    # Each clause of the new branch must carry the decision for the cancelled blocked run: weakening one refuses.
    tightened = {
        "blocked-lifecycle-excluded": (clauses["lifecycle"], f"run.state IN ({FAILED}, 13, -{BLOCKED})"),
        "blocked-branch-absent": (clauses["blocked-branch"],
                                  f"OR false AND run.state={BLOCKED} AND j.state={CANCELLED} AND j.terminal_confirmed AND"),
        "cancelled-job-required": (clauses["blocked-branch"],
                                   f"OR run.state={BLOCKED} AND j.state=-{CANCELLED} AND j.terminal_confirmed AND"),
        "confirmation-required": (clauses["blocked-branch"],
                                  f"OR run.state={BLOCKED} AND j.state={CANCELLED} AND NOT j.terminal_confirmed AND"),
        "deadline-reasons-excluded": (clauses["deadline-reasons"],
                                      f"j.terminal_confirmed AND run.blocked_reason IN ( -{EXECUTION_DEADLINE}, -{RUN_DEADLINE})"),
        "stage-check-inverted": (clauses["stage-free"], "AND EXISTS (SELECT FROM orchestration.scheduled_jobs attempted"),
    }
    outcomes = {label: case(label, steps) for label, steps in accepted.items()}
    outcomes |= {label: case(label, steps) for label, steps in refused.items()}
    for label, (exact, replacement) in tightened.items():
        outcomes[label] = case(label, [cancel], guard.replace(exact, replacement, 1))
    expected = {**{k: "accepted" for k in accepted}, **{k: "refused" for k in refused}, **{k: "refused" for k in tightened}}
    (evidence / "blocked-run-outcomes.json").write_text(json.dumps(
        {"run": run, "stage": stage, "outcomes": outcomes}, indent=2) + "\n")
    wrong = {k: (v, expected[k]) for k, v in outcomes.items() if v != expected[k]}
    assert not wrong, wrong
finally:
    shutil.rmtree(copy, ignore_errors=True)
assert not copy.exists() and before == inventory(source), "pilot database changed during the test"
print(f"PASS: cancelled never-staged blocked Build run accepted; {len(refused) + len(tightened)} negative cases refused; "
      "pilot unchanged")
