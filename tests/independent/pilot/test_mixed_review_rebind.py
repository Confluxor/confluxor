"""Explicit read-only native regression for a stopped mixed-history pilot.

Run only with an authorized isolated pilot, a real retained-review manifest and
an owner-private evidence directory. It never authenticates or dispatches.
"""
import argparse
from pathlib import Path
import json
import os
import re
import subprocess

os.umask(0o077)
parser = argparse.ArgumentParser()
parser.add_argument("--profile", type=Path, required=True)
parser.add_argument("--review-inclusive-policy", type=Path, required=True)
parser.add_argument("--prior-policy", type=Path)
parser.add_argument("--require-expired-deferred", action="store_true")
parser.add_argument("--require-adopted-successor", action="store_true")
parser.add_argument("--evidence", type=Path, required=True)
parser.add_argument("--dotnet", type=Path, required=True)
args = parser.parse_args()
profile = args.profile.resolve(strict=True)
evidence = args.evidence.resolve(strict=True)
assert evidence.is_dir() and not (profile / "postgres/postmaster.pid").exists()
original = args.prior_policy.resolve(strict=True) if args.prior_policy else profile / "engineering/personal-output.json"
project = Path(__file__).with_name("mixed_review_guard") / "mixed_review_guard.csproj"
subprocess.run([str(args.dotnet), "build", str(project), "-c", "Release", "-m:1"],
               check=True, capture_output=True, text=True, timeout=300)
assembly = project.parent / "bin/Release/net10.0/mixed_review_guard.dll"
pg_bin = Path(json.loads((profile / "local-settings").read_text())[0]).resolve(strict=True)
if args.require_expired_deferred:
    probe = """SELECT count(*) AS inert_deferred FROM orchestration.scheduled_jobs j
        WHERE j.work_reference='personal-provider-qualification:v1' AND j.state=1 AND j.reason=4
          AND j.claims=0 AND j.dispatch_id IS NULL AND j.lease_token IS NULL AND NOT j.terminal_confirmed
          AND EXISTS (SELECT FROM orchestration.clarification_events c WHERE c.job_id=j.job_id
              AND c.event_kind=5 AND (c.payload#>>'{Inputs,UsageQuote,ExpiresAt}')::timestamptz < clock_timestamp())
          AND NOT EXISTS (SELECT FROM accounting.resource_reservations r WHERE r.job_id=j.job_id)
          AND NOT EXISTS (SELECT FROM accounting.settlement_events s WHERE s.job_id=j.job_id);"""
    result = subprocess.run([str(pg_bin / "postgres"), "--single", "-D", str(profile / "postgres"),
                             "-c", "default_transaction_read_only=on", "orchestrix"],
                            input=probe, capture_output=True, text=True, timeout=90)
    assert result.returncode == 0 and re.search(r'inert_deferred = "[1-9][0-9]*"', result.stdout)
if args.require_adopted_successor:
    adopted = """SELECT count(*) AS inert_adopted_successors
        FROM orchestration.legacy_build_author_adoptions a
        JOIN orchestration.engineering_runs run ON run.run_id=a.successor_run
        JOIN orchestration.scheduled_jobs parent ON parent.job_id=a.successor_run
        JOIN orchestration.engineering_source_baselines source ON source.run_id=a.successor_run
        WHERE run.state=4 AND run.stage=3 AND source.artifact_digest=a.source_digest
          AND parent.state=0 AND parent.claims=0 AND parent.dispatch_id IS NULL
          AND parent.lease_token IS NULL AND NOT parent.terminal_confirmed
          AND NOT EXISTS (SELECT FROM orchestration.scheduled_jobs child WHERE starts_with(
              child.work_reference,'v02-stage:'||replace(parent.job_id::text,'-','')||':')
              AND NOT (child.provider_id=parent.provider_id AND child.governed AND child.state=5
                  AND child.terminal_confirmed AND child.dispatch_id IS NOT NULL
                  AND EXISTS (SELECT FROM accounting.settlement_events s WHERE s.job_id=child.job_id
                      AND s.terminal_confirmed
                      AND s.evidence_reference='build-not-sent:'||replace(child.dispatch_id::text,'-',''))
                  AND NOT EXISTS (SELECT FROM accounting.settlement_events s WHERE s.job_id=child.job_id
                      AND (s.terminal_confirmed AND s.evidence_reference IS DISTINCT FROM
                              'build-not-sent:'||replace(child.dispatch_id::text,'-','')
                          OR NOT s.terminal_confirmed AND EXISTS (SELECT FROM jsonb_array_elements(s.observations) o
                              WHERE o->>'Amount' IS NOT NULL
                                AND (o#>>'{Resource,Kind}' IS DISTINCT FROM '11' OR o->>'Amount'<>'0'))))
                  AND NOT EXISTS (SELECT FROM accounting.resource_reservations r WHERE r.job_id=child.job_id
                      AND (r.held_amount<>0 OR r.actual_amount IS DISTINCT FROM 0))))
          AND NOT EXISTS (SELECT FROM accounting.resource_reservations hold WHERE hold.job_id=parent.job_id)
          AND NOT EXISTS (SELECT FROM orchestration.draft_publication_intents draft WHERE draft.job_id=parent.job_id);"""
    result = subprocess.run([str(pg_bin / "postgres"), "--single", "-D", str(profile / "postgres"),
                             "-c", "default_transaction_read_only=on", "orchestrix"],
                            input=" ".join(adopted.splitlines()) + "\n", capture_output=True, text=True, timeout=90)
    (evidence / "adopted-successor-guard-preflight.stdout").write_text(result.stdout)
    (evidence / "adopted-successor-guard-preflight.stderr").write_text(result.stderr)
    assert result.returncode == 0 and re.search(r'inert_adopted_successors = "[1-9][0-9]*"', result.stdout)
policies = (("review-inclusive", args.review_inclusive_policy),) if args.require_adopted_successor else (
    ("prior", original), ("review-inclusive", args.review_inclusive_policy))
for label, policy in policies:
    sql = evidence / (label + "-mixed-review-guard.sql")
    subprocess.run([str(args.dotnet), str(assembly), str(policy), str(sql)],
                   check=True, capture_output=True, text=True, timeout=30)
    statement = sql.read_text()
    assert not any(word in statement.upper() for word in (" UPDATE ", " INSERT ", " DELETE ", " DROP ", " ALTER "))
    result = subprocess.run([str(pg_bin / "postgres"), "--single", "-D", str(profile / "postgres"),
                             "-c", "default_transaction_read_only=on", "orchestrix"],
                            input=" ".join(statement.splitlines()) + "\n", capture_output=True, text=True, timeout=90)
    (evidence / (label + "-mixed-review-guard.stderr")).write_text(result.stderr)
    assert result.returncode == 0
    refused = "Subscription sender history does not match the preserved mixed quarantines" in result.stderr
    if label == "prior": assert refused
    else: assert "ERROR:" not in result.stderr
    if args.require_adopted_successor:
        assert statement.count("a.successor_run=j.job_id") == 1
        without_adoption = statement.replace("a.successor_run=j.job_id", "a.successor_run=NULL::uuid")
        denied = subprocess.run([str(pg_bin / "postgres"), "--single", "-D", str(profile / "postgres"),
                                 "-c", "default_transaction_read_only=on", "orchestrix"],
                                input=" ".join(without_adoption.splitlines()) + "\n",
                                capture_output=True, text=True, timeout=90)
        (evidence / "adoption-absent-mixed-review-guard.stderr").write_text(denied.stderr)
        assert denied.returncode == 0 and "Subscription sender history does not match the preserved mixed quarantines" in denied.stderr
        # Each clause of the attested non-send exception must carry the decision on the real history: an exact
        # build-not-sent receipt for the child's own dispatch, provisional records without reported usage, and
        # review reservations settled at zero. Tightening any one of them must refuse the same stopped state.
        clauses = (
            ("receipt-for-another-dispatch", "AND s.evidence_reference='build-not-sent:' || replace(child.dispatch_id::text",
             "AND s.evidence_reference='build-not-sent:' || replace(child.job_id::text"),
            ("provisional-occupancy-as-usage", "observation#>>'{Resource,Kind}' IS DISTINCT FROM '11'",
             "observation#>>'{Resource,Kind}' IS DISTINCT FROM '-1'"),
            ("provisional-unknown-as-usage", "WHERE observation->>'Amount' IS NOT NULL", "WHERE true"),
            ("zero-use-as-retained", "r.held_amount<>0 OR r.actual_amount IS DISTINCT FROM 0)",
             "r.held_amount<>0 OR r.actual_amount IS DISTINCT FROM 1)"),
        )
        marker = "/* A successor stays inert"
        assert statement.count(marker) == 1
        before, exception = statement.split(marker)
        for name, exact, tightened in clauses:
            assert exception.count(exact) == 1, name
            variant = before + marker + exception.replace(exact, tightened)
            denied = subprocess.run([str(pg_bin / "postgres"), "--single", "-D", str(profile / "postgres"),
                                     "-c", "default_transaction_read_only=on", "orchestrix"],
                                    input=" ".join(variant.splitlines()) + "\n", capture_output=True, text=True, timeout=90)
            (evidence / (name + "-mixed-review-guard.stderr")).write_text(denied.stderr)
            assert denied.returncode == 0 and \
                "Subscription sender history does not match the preserved mixed quarantines" in denied.stderr, name
print("PASS: review-inclusive guard accepted with inert adopted successor; pilot unchanged" if
      args.require_adopted_successor else
      "PASS: prior manifest refused; review-inclusive guard accepted; pilot unchanged")
