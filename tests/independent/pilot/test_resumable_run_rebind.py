"""Explicit native regression: sender rebind while a Build run waits, blocked at Review, for a carried-author renewal.

The scheduler blocks a sealed Build run with ExecutionDeadlineExceeded or RunDeadlineExceeded when its review can no
longer start inside the pinned stage window. If its author attempts finished (Completed, confirmed, terminally settled,
nothing held) and no review attempt exists, the run is waiting for an explicit carried-author review renewal
(`renew-admitted-review`). That renewal proves continuity from the former qualification; until it does, the run's
sealed policy names that former qualification and it can send nothing under a new one. A credential refresh therefore
has to rebind the sender while the run stays Queued and Blocked. The rebind history guard must accept that shape, and
only that shape: any claim, live or unsettled attempt, review attempt, holding, publication intent, or other
lifecycle, stage, reason or resume target still blocks.

Run only with an authorized stopped pilot whose history holds such a run, and an owner-private evidence directory.
Like test_blocked_run_rebind.py:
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
QUEUED, LEASED, RECONCILIATION, COMPLETED = 0, 2, 4, 5   # ScheduledState
AUTHOR_STAGE, REVIEW_STAGE = 2, 3                         # BuildStage
REVIEWING, REVISING, BLOCKED = 4, 5, 11                   # BuildRunState
RUN_DEADLINE, BUDGET_EXHAUSTED, EXECUTION_DEADLINE = 6, 7, 12   # BuildReasonCode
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
sql = evidence / "resumable-run-mixed-review-guard.sql"
subprocess.run([str(args.dotnet), str(assembly), str(policy_path), str(sql)],
               check=True, capture_output=True, text=True, timeout=60)
guard = re.sub(r"\s+", " ", sql.read_text())
assert not any(word in guard.upper() for word in (" UPDATE ", " INSERT ", " DELETE ", " DROP ", " ALTER "))
clauses = {
    "blocked-at-review": f"AND run.state={BLOCKED} AND run.stage={REVIEW_STAGE} AND run.resume_to={REVIEWING}",
    "attempt-exists": "AND EXISTS (SELECT FROM orchestration.scheduled_jobs authored",
    "author-only": "AND NOT (split_part(stage.work_reference, ':', 4)='author'",
}
for name, text in clauses.items():
    assert guard.count(text) == 1, f"resumable-run exemption clause missing from the generated guard: {name}"
pg_bin = Path(json.loads((profile / "local-settings").read_text())[0]).resolve(strict=True)


def inventory(root):
    return hashlib.sha256("\n".join(f"{p.relative_to(root)}:{p.stat().st_size}:{p.stat().st_mtime_ns}"
                                    for p in sorted(root.rglob("*")) if p.is_file()).encode()).hexdigest()


copy = evidence / "resumable-run-copy"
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
        (evidence / f"resumable-run-{label}.stderr").write_text(result.stderr)
        assert result.returncode == 0, label
        return result

    def ids(query, label):
        result = session(" ".join(query.split()), label, True)
        assert "ERROR:" not in result.stderr, label
        return re.findall(r'id = "([0-9a-f-]{36})"', result.stdout)

    prefix = "'v02-stage:'||replace(j.job_id::text,'-','')||':'"
    waiting = ids(f"""SELECT j.job_id AS id FROM orchestration.scheduled_jobs j JOIN orchestration.engineering_runs run
        ON run.run_id=j.job_id WHERE j.provider_id='{provider}' AND j.state={QUEUED} AND j.claims=0
        AND j.dispatch_id IS NULL AND run.state={BLOCKED} AND run.stage={REVIEW_STAGE} AND run.resume_to={REVIEWING}
        AND run.blocked_reason IN ({EXECUTION_DEADLINE},{RUN_DEADLINE})
        AND EXISTS (SELECT FROM orchestration.scheduled_jobs s WHERE starts_with(s.work_reference,{prefix}))
        AND NOT EXISTS (SELECT FROM orchestration.scheduled_jobs s WHERE starts_with(s.work_reference,{prefix})
            AND NOT (split_part(s.work_reference,':',4)='author' AND s.state={COMPLETED} AND s.terminal_confirmed))
        ORDER BY 1;""", "preflight-waiting")
    assert len(waiting) == 1, "no single Build run blocked at Review after a settled author in this history"
    run = waiting[0]
    author, = ids(f"""SELECT s.job_id AS id FROM orchestration.scheduled_jobs s
        WHERE starts_with(s.work_reference,'v02-stage:{run.replace('-', '')}:') ORDER BY 1 LIMIT 1;""", "preflight-author")
    other, = ids(f"""SELECT s.job_id AS id FROM orchestration.scheduled_jobs s WHERE s.provider_id='{provider}'
        AND s.state={COMPLETED} AND s.terminal_confirmed AND s.work_reference LIKE 'v02-stage:%'
        AND NOT starts_with(s.work_reference,'v02-stage:{run.replace('-', '')}:') ORDER BY 1 LIMIT 1;""",
                 "preflight-other")

    def case(label, mutations=(), statement=None):
        statement = statement or guard
        steps = [f"DO $case$ BEGIN {m}; IF NOT FOUND THEN RAISE EXCEPTION 'case matched nothing'; END IF; END $case$;"
                 for m in mutations]
        text = "\n".join(["BEGIN;", *steps, statement, "ROLLBACK;"]) if steps else statement
        errors = [line for line in session(text, label, not steps).stderr.splitlines() if "ERROR:" in line]
        return "refused" if errors and all(REFUSAL in e for e in errors) else "accepted" if not errors else "error"

    jobs, runs = "orchestration.scheduled_jobs", "orchestration.engineering_runs"
    reservations, settlements = "accounting.resource_reservations", "accounting.settlement_events"
    on_job, on_run, on_author = f"WHERE job_id='{run}'", f"WHERE run_id='{run}'", f"WHERE job_id='{author}'"
    stage_of = lambda role: f"v02-stage:{run.replace('-', '')}:{'0' * 32}:{role}:{'0' * 64}"
    accepted = {
        "current-history": [],
        "resumable-run-deadline": [f"UPDATE {runs} SET blocked_reason={RUN_DEADLINE} {on_run}"],
        # A second settled author attempt (for example a retried author) keeps the run inert.
        "second-settled-author": [f"UPDATE {jobs} SET work_reference='{stage_of('author')}' WHERE job_id='{other}'"],
    }
    refused = {
        "run-claimed": [f"UPDATE {jobs} SET claims=1 {on_job}"],
        "run-ungoverned": [f"UPDATE {jobs} SET governed=false {on_job}"],
        "lifecycle-reviewing": [f"UPDATE {runs} SET state={REVIEWING}, blocked_reason=NULL, resume_to=NULL {on_run}"],
        "other-reason": [f"UPDATE {runs} SET blocked_reason={BUDGET_EXHAUSTED} {on_run}"],
        "other-stage": [f"UPDATE {runs} SET stage={AUTHOR_STAGE} {on_run}"],
        "other-resume-target": [f"UPDATE {runs} SET resume_to={REVISING} {on_run}"],
        "author-unconfirmed": [f"UPDATE {jobs} SET terminal_confirmed=false {on_author}"],
        "author-settlement-unconfirmed": [f"UPDATE {settlements} SET terminal_confirmed=false {on_author}"],
        # resource_reservations_build_settlement: a holding reservation is provisional (basis 3) with no actual use.
        "author-holding": [f"UPDATE {reservations} SET settlement_basis=3, held_amount=reserved_amount, actual_amount=NULL "
                           f"{on_author} AND reservation_class=2 AND reserved_amount>0"],
        "author-foreign-provider": [f"UPDATE {jobs} SET provider_id='independent-foreign-provider' {on_author}"],
        "author-reconciliation": [f"UPDATE {jobs} SET state={RECONCILIATION}, terminal_confirmed=false {on_author}"],
        "author-ungoverned": [f"UPDATE {jobs} SET governed=false {on_author}"],
        "review-attempt-settled": [f"UPDATE {jobs} SET work_reference='{stage_of('review')}' WHERE job_id='{other}'"],
        "review-attempt-live": [f"UPDATE {jobs} SET work_reference='{stage_of('review')}', state={LEASED}, "
                                f"terminal_confirmed=false WHERE job_id='{other}'"],
        "no-attempt": [f"UPDATE {jobs} SET work_reference='v02-stage:{'0' * 32}:{'0' * 32}:author:{'0' * 64}' {on_author}"],
        "run-reservation": [f"INSERT INTO {reservations} SELECT '{run}', lease_epoch, account_id, reserved_amount, 0, 0, "
                            f"reservation_class, settlement_basis, released_at FROM {reservations} {on_author} LIMIT 1"],
        "run-publication-intent": [f"INSERT INTO orchestration.draft_publication_intents VALUES "
                                   f"(repeat('B', 64), '{run}', '{{}}'::jsonb)"],
    }
    # Each clause of the new branch must carry the decision on the real history: weakening one refuses.
    tightened = {
        "blocked-at-review-excluded": (clauses["blocked-at-review"],
                                       f"AND run.state=-{BLOCKED} AND run.stage={REVIEW_STAGE} AND run.resume_to={REVIEWING}"),
        "attempt-required-inverted": (clauses["attempt-exists"],
                                      "AND NOT EXISTS (SELECT FROM orchestration.scheduled_jobs authored"),
        "author-role-excluded": (clauses["author-only"], "AND NOT (split_part(stage.work_reference, ':', 4)='-author'"),
    }
    outcomes = {label: case(label, steps) for label, steps in accepted.items()}
    outcomes |= {label: case(label, steps) for label, steps in refused.items()}
    for label, (exact, replacement) in tightened.items():
        outcomes[label] = case(label, (), guard.replace(exact, replacement, 1))
    expected = {**{k: "accepted" for k in accepted}, **{k: "refused" for k in refused}, **{k: "refused" for k in tightened}}
    (evidence / "resumable-run-outcomes.json").write_text(json.dumps(
        {"run": run, "author": author, "outcomes": outcomes}, indent=2) + "\n")
    wrong = {k: (v, expected[k]) for k, v in outcomes.items() if v != expected[k]}
    assert not wrong, wrong
finally:
    shutil.rmtree(copy, ignore_errors=True)
assert not copy.exists() and before == inventory(source), "pilot database changed during the test"
print(f"PASS: Build run blocked at Review after a settled author accepted; {len(refused) + len(tightened)} negative cases "
      "refused; pilot unchanged")
