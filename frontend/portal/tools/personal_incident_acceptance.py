"""Corroborate installed personal Build incidents and separately confirmed recovery receipts."""

import hashlib
import json
import os
import re
import subprocess
import time
import uuid
from urllib.parse import urlencode


DB = "orchestrix_test"
RECOVERY = "/api/v1/platform/recovery/receipts"


def exercise(app, grants, deployment, activation, completed, completed_state):
    workspace, task, owner = (str(uuid.UUID(value)) for value in (app.workspace, app.task, app.owner))
    recovery_job, dispatch = (str(uuid.UUID(completed[key])) for key in ("job", "dispatch"))
    version = completed["version"]
    app.assertIs(type(version), int)
    app.assertGreater(version, 0)
    recovery_query = RECOVERY + "?" + urlencode(dict(workspace=workspace, job=recovery_job, receipt=dispatch, version=version))
    base = f"/api/v1/workspaces/{workspace}"

    # This receipt comes from the existing explicit reconciliation of a terminal Analyze dispatch.
    # Manual recovery preserves accounting, but cannot stand in for a Build verification settlement.
    def read_recovery():
        status, body = app.api("GET", recovery_query)
        app.assertEqual(200, status)
        app.assertEqual((1, workspace, recovery_job, dispatch, version, completed_state),
                        tuple(body[key] for key in ("version", "workspace", "job", "receipt", "expectedVersion", "state")))
        app.assertEqual(body, app.cli("platform", "recovery-receipt", workspace, recovery_job, dispatch, str(version)))
        return body

    first_receipt = read_recovery()
    app.assertEqual((404, None), app.api("GET", recovery_query, subject="outsider"))
    wrong_version = recovery_query.removesuffix(f"version={version}") + f"version={version+1}"
    app.assertEqual((404, None), app.api("GET", wrong_version))
    stored_receipt = app.sql(DB, f"""
        SELECT event_id::text || ':' || evidence_reference
        FROM accounting.settlement_events WHERE job_id='{recovery_job}' AND terminal_confirmed
        """).stdout.splitlines()
    app.assertEqual([f"{dispatch}:resolution:{uuid.UUID(dispatch).hex}:{version}:{uuid.UUID(owner).hex}"], stored_receipt)

    app.stop()
    catalogue = app.root / "engineering.json"
    original = catalogue.read_bytes()
    app.addCleanup(catalogue.write_bytes, original)
    settings = json.loads(original)
    settings["jsonCheckExpected"] = "unmet-independent-expectation"
    catalogue.write_text(json.dumps(settings))
    app.start_worker(engineering_env=app.billing_environment)
    run = str(uuid.uuid4())
    run_path = f"{base}/backlog/{task}/runs/{run}"
    personal = f"{base}/self/incidents?" + urlencode(dict(task=task, run=run))
    app.assertEqual(202, app.api("POST", run_path + "?mode=Build")[0])
    question, = [row for row in app.api("GET", base + "/questions")[1] if row["run"] == run]
    app.assertEqual(204, app.api("POST", f"/api/v1/runs/{run}/clarification/answer",
                                 dict(version=question["version"], scope=question["scope"], values={"acceptance":"regression"}))[0])
    deadline = time.monotonic() + 40
    while True:
        status, state = app.api("GET", run_path)
        app.assertEqual(200, status)
        if state["state"] in {"Failed", "Interrupted", "Cancelled", "Completed"}:
            break
        app.assertLess(time.monotonic(), deadline, "Build did not settle its verification in the fixture window")
        time.sleep(.15)
    app.assertEqual(("Failed", "VerificationFailed"), (state["state"], state["reason"]))
    app.assertIn("failedVerification=1", app.state(run))
    app.assertIn("dispatches=2", app.state(run))

    def scoped_incident(body):
        app.assertEqual((workspace, task, run, False, "retained-attributed-build-verification",
                         "other-events-and-unattributed-incidents-excluded"),
                        tuple(body[key] for key in ("workspace", "task", "run", "truncated", "coverage", "suppression")))
        incident, = body["rows"]
        app.assertEqual({"job", "evidence", "observedAtUtc"}, set(incident))
        app.assertEqual(run, incident["job"])
        return incident

    status, before = app.api("GET", personal)
    app.assertEqual(200, status)
    first_incident = scoped_incident(before)
    app.assertEqual(first_incident, scoped_incident(app.cli("observe", "run-incidents", task, run)))
    evidence = str(uuid.UUID(first_incident["evidence"]))
    app.assertEqual(f"{run}|{evidence}|{owner}", app.sql(DB, f"""
        SELECT e.job_id,e.source_id,e.governance->>'recipient'
        FROM observability.operational_events e JOIN accounting.settlement_events s
          ON e.job_id=s.job_id AND e.source_id=s.event_id AND s.recorded_at=e.observed_at
        WHERE e.workspace_id='{workspace}' AND e.task_id='{task}' AND e.run_id='{run}'
          AND e.kind='verification' AND e.state=0 AND s.terminal_confirmed
          AND s.evidence_reference='v02-verification-failed:'||(e.governance->>'artifactDigest')
        """).stdout.strip())
    app.assertEqual((404,None), app.api("GET", personal, subject="outsider"))

    # Reuse the fixture's loopback issuer and Worker startup, changing no canonical database state.
    previous_worker = app.worker
    app.stop()
    app.assertIsNotNone(previous_worker.poll())
    observed = app.browser_journey("personal-evidence", "auth0",
                                  recovery=dict(run=run, job=recovery_job, dispatch=dispatch, version=version))
    app.assertIsNot(previous_worker, app.worker)
    app.assertEqual(first_incident, scoped_incident(observed["incident"]))
    app.assertEqual(first_receipt, observed["receipt"])
    status, after = app.api("GET", personal)
    app.assertEqual(200, status)
    app.assertEqual(first_incident, scoped_incident(after))
    app.assertEqual(first_incident, scoped_incident(app.cli("observe", "run-incidents", task, run)))
    app.assertEqual(first_receipt, read_recovery())

    for name, rule in (("incident",18), ("receipt",13)):
        digest = observed["digests"][name]
        app.assertIsNotNone(re.fullmatch(r"[0-9a-f]{64}", digest))
        deadline = time.monotonic() + 5
        while True:
            audit = app.sql(DB, f"""
                SELECT string_agg(governance->>'outcome',',' ORDER BY sequence)
                FROM observability.governance_archive
                WHERE governance->>'artifactDigest'='{digest}' AND governance->>'actor'='{owner}'
                  AND governance->>'recipient'='{owner}' AND governance->>'rule'='{rule}'
                GROUP BY governance->>'request'
                HAVING bool_and(CASE WHEN {rule}=13 AND governance->>'outcome'='4'
                    THEN NOT (governance ? 'workspace')
                    ELSE COALESCE(governance->>'workspace'='{workspace}', false) END)
                """).stdout.splitlines()
            if "4,1,5" in audit:
                break
            app.assertLess(time.monotonic(), deadline, f"Missing independent {name} intent, handoff and recorded response outcome")
            time.sleep(.1)

    status, current = app.api("GET", f"{base}/backlog/{task}")
    app.assertEqual(200,status)
    item_source = current["source"]
    scope = urlencode({"container":item_source["container"]})
    source_path = f"{base}/work-sources/{uuid.UUID(item_source['connection'])}"
    assignee, = current["issue"]["assignees"]
    # The seed attributes this issue through a verified source mapping. Withdraw that mapping.
    app.assertEqual(owner, current["owner"])
    status, source = app.api("GET", source_path + "?" + scope)
    app.assertEqual(200,status)
    mapping = source_path + "/mapping?" + urlencode(dict(container=item_source["container"], account=assignee,
                                                            version=source["version"]))
    app.assertEqual(204, app.api("PUT", mapping)[0])
    app.assertEqual((404,None), app.api("GET",personal))
    app.assertEqual(first_receipt, read_recovery())

    # Change only the fixture-owned installation grant; deny receipt disclosure even with the old bearer scope.
    payload = json.loads(grants.read_bytes())
    payload["grants"] = [entry for entry in payload["grants"] if entry["operation"] != "installation.recovery.read"]
    replacement = grants.with_suffix(".withdrawn")
    with replacement.open("xb") as stream:
        os.fchmod(stream.fileno(),0o600)
        stream.write(json.dumps(payload).encode())
    os.replace(replacement,grants)
    change = subprocess.run([app.tools["dotnet"],str(app.root/"worker/Orchestrix.Worker.dll"),"installation-grants",
        "activate",str(grants),deployment,activation,hashlib.sha256(grants.read_bytes()).hexdigest()],
        capture_output=True,timeout=20,cwd=app.root,env={"HOME":str(app.root),"PATH":os.defpath})
    app.assertEqual(0,change.returncode,"Could not withdraw the fixture's installed recovery grant")
    app.assertEqual((404,None), app.api("GET",recovery_query))
    app.assertEqual("1", app.sql(DB, f"SELECT count(*) FROM accounting.settlement_events WHERE job_id='{recovery_job}'").stdout.strip())
