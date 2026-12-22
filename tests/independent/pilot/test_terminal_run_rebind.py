"""Explicit native regression: sender rebind after a terminal, fully settled Build run.

Run only with an authorized stopped pilot whose history holds such a run, and an
owner-private evidence directory. The pilot database is only read, to make a private
copy inside the evidence directory. The exact Host rebind history guard is evaluated on
that copy in single-user mode (no listener). Each negative case mutates the copy inside a
transaction that is rolled back. The copy is removed at the end. Nothing authenticates,
dispatches or writes the pilot.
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
# The guard harness passes the first five retained operations as qualifications, as the Host does.
authors = [{k.lower(): v for k, v in q.items()}["operation"] for q in policy["quarantines"][5:]]
assert authors and all(re.fullmatch(r"[0-9a-f-]{36}", a) for a in authors)

project = Path(__file__).with_name("mixed_review_guard") / "mixed_review_guard.csproj"
subprocess.run([str(args.dotnet), "build", str(project), "-c", "Release", "-m:1"],
               check=True, capture_output=True, text=True, timeout=600)
assembly = project.parent / "bin/Release/net10.0/mixed_review_guard.dll"
sql = evidence / "terminal-run-mixed-review-guard.sql"
subprocess.run([str(args.dotnet), str(assembly), str(policy_path), str(sql)],
               check=True, capture_output=True, text=True, timeout=60)
guard = " ".join(sql.read_text().splitlines())
assert not any(word in guard.upper() for word in (" UPDATE ", " INSERT ", " DELETE ", " DROP ", " ALTER "))
marker = "AND NOT (j.state IN (6, 7)"
assert guard.count(marker) == 1, "terminal-run exemption missing from the generated guard"
exemption = guard.split(marker)[1].split("UNION ALL")[0]
pg_bin = Path(json.loads((profile / "local-settings").read_text())[0]).resolve(strict=True)


def inventory(root):
    return hashlib.sha256("\n".join(f"{p.relative_to(root)}:{p.stat().st_size}:{p.stat().st_mtime_ns}"
                                    for p in sorted(root.rglob("*")) if p.is_file()).encode()).hexdigest()


copy = evidence / "terminal-run-copy"
assert not copy.exists()
before = inventory(source)
subprocess.run(["/usr/bin/ditto", str(source), str(copy)], check=True, timeout=900)
try:
    assert before == inventory(source) and before == inventory(copy), "pilot database changed while copied"
    assert not (source / "postmaster.pid").exists()
    # Even single-user mode reads the copied configuration: keep the copy off the pilot's port and TLS files.
    (copy / "postgresql.auto.conf").write_text("listen_addresses = ''\nssl = off\narchive_mode = off\n")

    def session(text, label, read_only):
        command = [str(pg_bin / "postgres"), "--single", "-D", str(copy)]
        if read_only: command += ["-c", "default_transaction_read_only=on"]
        result = subprocess.run(command + ["orchestrix"], input=text + "\n", capture_output=True, text=True, timeout=120)
        (evidence / f"terminal-run-{label}.stderr").write_text(result.stderr)
        assert result.returncode == 0, label
        return result

    def ids(query, label):
        result = session(" ".join(query.split()), label, True)  # single-user mode ends a statement at a newline
        assert "ERROR:" not in result.stderr, label
        return re.findall(r'id = "([0-9a-f-]{36})"', result.stdout)

    runs = ids(f"""SELECT j.job_id AS id FROM orchestration.scheduled_jobs j JOIN orchestration.engineering_runs run
        ON run.run_id=j.job_id WHERE j.provider_id='{provider}' AND j.state IN (6,7) AND run.state IN (12,13)
        AND EXISTS (SELECT FROM orchestration.scheduled_jobs s WHERE s.state=5
            AND starts_with(s.work_reference,'v02-stage:'||replace(j.job_id::text,'-','')||':')) ORDER BY 1;""", "preflight-runs")
    assert runs, "no terminal Build run with a completed stage in this history"
    run = runs[0]
    stage, = ids(f"""SELECT s.job_id AS id FROM orchestration.scheduled_jobs s
        WHERE s.state=5 AND starts_with(s.work_reference,'v02-stage:{run.replace("-", "")}:')
        ORDER BY EXISTS (SELECT FROM accounting.resource_reservations r WHERE r.job_id=s.job_id AND r.actual_amount>0) DESC,
        s.job_id LIMIT 1;""", "preflight-stage")
    quarantined = ids(f"""SELECT DISTINCT r.job_id AS id FROM accounting.resource_reservations r
        WHERE r.held_amount>0 AND r.job_id IN ({", ".join(f"'{a}'" for a in authors)}) ORDER BY 1 LIMIT 1;""", "preflight-quarantine")
    assert len(quarantined) == 1, "no intact retained quarantine to tamper with"

    def case(label, mutations=(), statement=guard):
        steps = [f"DO $case$ BEGIN {m}; IF NOT FOUND THEN RAISE EXCEPTION 'case matched nothing'; END IF; END $case$;"
                 for m in mutations]
        text = "\n".join(["BEGIN;", *steps, statement, "ROLLBACK;"]) if steps else statement
        errors = [line for line in session(text, label, not steps).stderr.splitlines() if "ERROR:" in line]
        return "refused" if errors and all(REFUSAL in e for e in errors) else "accepted" if not errors else "error"

    jobs, reservations, settlements = ("orchestration.scheduled_jobs", "accounting.resource_reservations",
                                       "accounting.settlement_events")
    on_stage, on_run = f"WHERE job_id='{stage}'", f"WHERE job_id='{run}'"
    accepted = {
        "exact-history": [],
        "cancelled-run": [f"UPDATE {jobs} SET state=6 {on_run}",
                          f"UPDATE orchestration.engineering_runs SET state=13 WHERE run_id='{run}'"],
    }
    refused = {
        **{f"stage-{name}": [f"UPDATE {jobs} SET state={state}, terminal_confirmed=false {on_stage}"]
           for name, state in (("queued", 0), ("deferred", 1), ("leased", 2), ("dispatching", 3),
                               ("reconciliation-required", 4))},
        "stage-unconfirmed": [f"UPDATE {jobs} SET terminal_confirmed=false {on_stage}"],
        "stage-unsettled": [f"UPDATE {settlements} SET terminal_confirmed=false {on_stage}"],
        # A retained uncertain hold (settlement basis 3), the only shape in which a settled stage can still hold.
        "stage-holding": [f"UPDATE {reservations} SET settlement_basis=3, held_amount=reserved_amount, actual_amount=NULL "
                          f"{on_stage} AND reservation_class=2 AND reserved_amount>0"],
        "stage-foreign-provider": [f"UPDATE {jobs} SET provider_id='independent-foreign-provider' {on_stage}"],
        "stage-ungoverned": [f"UPDATE {jobs} SET governed=false {on_stage}"],
        "stage-not-dispatched": [f"UPDATE {jobs} SET dispatch_id=NULL {on_stage}"],
        "run-reservation": [f"INSERT INTO {reservations} SELECT '{run}', lease_epoch, account_id, reserved_amount, 0, 0, "
                            f"reservation_class, settlement_basis, released_at FROM {reservations} {on_stage} LIMIT 1"],
        "run-settlement": [f"INSERT INTO {settlements} SELECT gen_random_uuid(), '{run}', format_version, true, "
                           f"observations, evidence_reference, recorded_at FROM {settlements} {on_stage} "
                           f"AND terminal_confirmed LIMIT 1"],
        "run-publication-intent": [f"INSERT INTO orchestration.draft_publication_intents VALUES "
                                   f"(repeat('A', 64), '{run}', '{{}}'::jsonb)"],
        "run-claimed": [f"UPDATE {jobs} SET claims=1 {on_run}"],
        "run-confirmed": [f"UPDATE {jobs} SET terminal_confirmed=true {on_run}"],
        "run-job-completed": [f"UPDATE {jobs} SET state=5 {on_run}"],
        "run-job-queued": [f"UPDATE {jobs} SET state=0 {on_run}"],
        "run-lifecycle-reviewing": [f"UPDATE orchestration.engineering_runs SET state=4 WHERE run_id='{run}'"],
        "run-lifecycle-awaiting-approval": [f"UPDATE orchestration.engineering_runs SET state=8 WHERE run_id='{run}'"],
        "quarantine-settled": [f"UPDATE {reservations} SET held_amount=0, actual_amount=reserved_amount "
                               f"WHERE job_id='{quarantined[0]}'"],
    }
    # Each clause of the exemption must carry the decision on the real history: tightening one refuses.
    tightened = {
        "exemption-absent": (marker, "AND NOT (false AND j.state IN (6, 7)"),
        "rejected-job-excluded": (marker, "AND NOT (j.state IN (6, -7)"),
        "failed-lifecycle-excluded": ("AND run.state IN (12,", "AND run.state IN (-12,"),
        "completed-stage-excluded": ("stage.state=5 AND", "stage.state=-5 AND"),
        "confirmed-settlement-excluded": ("settled.terminal_confirmed)", "settled.terminal_confirmed AND false)"),
    }
    outcomes = {label: case(label, steps) for label, steps in accepted.items()}
    outcomes |= {label: case(label, steps) for label, steps in refused.items()}
    for label, (exact, replacement) in tightened.items():
        assert exemption.count(exact) == 1 or exact == marker, label
        outcomes[label] = case(label, statement=guard.replace(exact, replacement, 1) if exact == marker else
                               guard.split(marker)[0] + marker + guard.split(marker)[1].replace(exact, replacement, 1))
    expected = {**{k: "accepted" for k in accepted}, **{k: "refused" for k in refused}, **{k: "refused" for k in tightened}}
    (evidence / "terminal-run-outcomes.json").write_text(json.dumps(
        {"run": run, "stage": stage, "quarantine": quarantined[0], "outcomes": outcomes}, indent=2) + "\n")
    wrong = {k: (v, expected[k]) for k, v in outcomes.items() if v != expected[k]}
    assert not wrong, wrong
finally:
    shutil.rmtree(copy, ignore_errors=True)
assert not copy.exists() and before == inventory(source), "pilot database changed during the test"
print(f"PASS: terminal settled Build run accepted; {len(refused) + len(tightened)} negative cases refused; pilot unchanged")
