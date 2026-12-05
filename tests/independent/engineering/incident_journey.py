"""Authenticated incident acceptance using the published worker and actual mixed-funding receipts."""
import json
import time
import uuid


def check_review(case, run, stages):
    result = case.sql("orchestrix_test", f"""
        SELECT json_build_array(task_id, dispatch_id, disposition, info, warnings, errors)
        FROM observability.review_observations WHERE run_id='{uuid.UUID(run)}'
          AND workspace_id='{uuid.UUID(case.workspace)}'""")
    rows = [json.loads(line) for line in result.stdout.splitlines() if line.strip()]
    case.assertEqual([[case.source_task, stages["review"]["dispatch"], "accept", 0, 0, 0]], rows)


def open_incident(case, root, run):
    rule = str(uuid.uuid5(uuid.UUID(run), "actual-metered-spend"))
    base = root + "/observability"
    policy = dict(rule=rule, version=1, enabled=True, metric="SettledUsd", windowSeconds=86400,
                  minimumSamples=1, threshold=0.25, atOrAbove=True, severity=2, escalateSeconds=300)
    url = base + "/policies/" + rule
    case.assertIn(case.api("POST", url, policy, subject="outsider")[0], (401, 404))
    case.assertEqual(400, case.api("POST", url, {**policy, "unapproved": "private-test-marker"}, subject="admin")[0])
    case.assertEqual(204, case.api("POST", url, policy, subject="admin")[0])
    case.assertEqual(409, case.api("POST", url, policy, subject="admin")[0])
    case.assertIn(case.api("GET", base + "/incidents", subject="outsider")[0], (401, 404))
    row = wait_incident(case, base, rule, lambda item: item["state"] == "Open")
    case.assertGreaterEqual(row["observedValue"], policy["threshold"])
    history = base + "/incidents/" + rule + "/history"
    await_history(case, history, ["Opened"])
    case.assertEqual(204, case.api("POST", base + "/incidents/" + rule + "/ack?revision=" +
                                  str(row["revision"]), subject="admin")[0])
    case.assertEqual(409, case.api("POST", base + "/incidents/" + rule + "/ack?revision=" +
                                  str(row["revision"]), subject="admin")[0])
    return policy


def after_restart(case, root, policy):
    base = root + "/observability"
    rule = policy["rule"]
    row = wait_incident(case, base, rule, lambda item: item["state"] == "Acknowledged")
    case.assertGreaterEqual(row["observedValue"], 0.25)
    # A new attributable threshold version explicitly changes this test rule. Underlying spend remains settled.
    case.assertEqual(204, case.api("POST", base + "/policies/" + rule,
                                  {**policy, "version": 2, "threshold": 9000}, subject="admin")[0])
    wait_incident(case, base, rule, lambda item: item["state"] == "Recovered" and item["policyVersion"] == 2)
    await_history(case, base + "/incidents/" + rule + "/history", ["Recovered", "Acknowledged", "Opened"])
    code, inbox = case.api("GET", base + "/notifications", subject="admin")
    case.assertEqual(200, code)
    case.assertEqual({"Opened", "Acknowledged", "Recovered"}, {n["transition"] for n in inbox if n["rule"] == rule})
    code, versions = case.api("GET", base + "/policies/" + rule + "/versions", subject="admin")
    case.assertEqual(200, code)
    case.assertEqual([1, 2], [v["policy"]["version"] for v in versions])
    case.assertTrue(all(v["actor"] == case.admin for v in versions))


def wait_incident(case, base, rule, predicate):
    for _ in range(90):
        status, rows = case.api("GET", base + "/incidents", subject="admin")
        case.assertEqual(200, status)
        for row in rows:
            if row["rule"] == rule and predicate(row):
                return row
        time.sleep(0.15)
    case.fail("expected durable incident state was not observed")


def await_history(case, url, expected):
    for _ in range(90):
        status, rows = case.api("GET", url, subject="admin")
        case.assertEqual(200, status)
        if [r["transition"] for r in rows] == expected and all(r["deliveryStatus"] == "Delivered" for r in rows):
            case.assertTrue(all(r["deliveryAttempts"] >= 1 and r["deliveredAt"] for r in rows))
            return
        time.sleep(0.15)
    case.fail("durable local notification inbox did not acknowledge expected transitions")
