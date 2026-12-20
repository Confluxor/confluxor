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
for label, policy in (("prior", original), ("review-inclusive", args.review_inclusive_policy)):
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
print("PASS: prior manifest refused; review-inclusive guard accepted; pilot unchanged")
