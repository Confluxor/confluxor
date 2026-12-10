"""Exercise real TLS and the published worker using disposable synthetic inference services."""
import base64
from datetime import datetime, timedelta, timezone
import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import ssl
import threading
import time
import uuid


def encode(value):
    return base64.b64encode(value).decode("ascii")


def digest(value):
    return hashlib.sha256(value).hexdigest().upper()


def p1363(signature):
    # OpenSSL emits DER SEQUENCE(INTEGER r, INTEGER s) for P-256.
    if signature[0] != 48 or signature[1] != len(signature) - 2:
        raise ValueError("Malformed ECDSA signature")
    cursor = 2
    values = []
    for _ in range(2):
        if signature[cursor] != 2:
            raise ValueError("Malformed signature integer")
        count = signature[cursor + 1]
        values.append(int.from_bytes(signature[cursor + 2:cursor + 2 + count], "big").to_bytes(32, "big"))
        cursor += count + 2
    if cursor != len(signature):
        raise ValueError("Trailing signature bytes")
    return b"".join(values)


def exercise(case):
    revision = case.command("dotnet", str(case.seed), "routes", *case.seed_args, case.source_task,
                            data=case.password+"\n").stdout.strip()
    exercise_profiles(case, revision, installed_run, verify_feedback=installed_author_feedback, verify_uncertain=True)


def start_recipient(case, kind, revision, seen, errors):
    cert = case.root / (kind + "-peer.pem")
    key = case.root / (kind + "-peer.key")
    case.openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1", "-subj", "/CN=127.0.0.1",
                 "-addext", "subjectAltName=IP:127.0.0.1", "-keyout", str(key), "-out", str(cert))
    der = case.openssl("x509", "-in", str(cert), "-outform", "DER")
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *_):
            pass

        def do_POST(self):
            try:
                case.assertEqual("/v1/dispatch", self.path)
                length = int(self.headers["Content-Length"])
                case.assertTrue(0 < length <= 512 * 1024)
                body = self.rfile.read(length)
                call = json.loads(body)
                case.assertEqual("fixture-" + kind, call["provider"])
                case.assertEqual(kind, call["funding"])
                case.assertEqual("Bearer token-fixture-" + kind, self.headers["Authorization"])
                case.assertEqual(case.workspace, call["scope"]["workspace"])
                case.assertEqual(case.source_task, call["scope"]["task"])
                case.assertEqual(revision, call["scope"]["revision"])
                case.assertEqual(case.owner, call["scope"]["member"])
                case.assertEqual(call["provider"], call["recipient"])
                case.assertEqual("fixture-model-v1", call["model"])
                case.assertEqual(1 if call["funding"] == "metered" else 0, call["maximumUsd"])
                case.assertEqual(2 if call["funding"] == "subscription" else 1, call["version"])
                prompt = json.loads(call["input"])
                stage = prompt["stage"]
                if stage == "author-v2":
                    grant, = prompt["writable"]
                    case.assertEqual(case.source_path, grant["path"])
                    output = dict(version=2, baseRevision=case.base, policy=prompt["policy"],
                                  edits=[dict(grant, utf8=case.after)])
                else:
                    case.assertEqual("review-v2", stage)
                    case.assertEqual(case.after, prompt["edits"][0]["utf8"])
                    case.assertTrue(all(check["outcome"] == "Passed" for check in prompt["checks"]))
                    output = {k: prompt[k] for k in ("policy", "report", "diff")}
                    output.update(version=2, disposition="accept", findings=[])
                dispatch = call["scope"]["dispatch"]
                case.assertNotIn(dispatch, [row[2] for row in seen])
                seen.append((call["provider"], stage, dispatch))
                receipt = dict(dispatch=dispatch, version=call["version"], model=call["model"],
                               requestSha256=digest(body), funding=call["funding"], priceVersion=call["priceVersion"],
                               currency="USD", actualUsd=0.25 if call["funding"] == "metered" else 0,
                               text=json.dumps(output), inputTokens=23, outputTokens=11, cachedInputTokens=0,
                               cacheWriteInputTokens=None, reasoningOutputTokens=None)
                if call["funding"] == "subscription":
                    receipt["additionalUsageCredits"] = 0
                if getattr(case, "omit_charge_receipt", False):
                    receipt.pop("actualUsd")
                wire = json.dumps(receipt).encode()
                self.send_response(200)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(wire)))
                self.end_headers()
                self.wfile.write(wire)
            except Exception as error:
                errors.append(type(error).__name__)
                self.send_error(400)

    server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    tls.load_cert_chain(cert, key)
    server.socket = tls.wrap_socket(server.socket, server_side=True)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    case.addCleanup(server.server_close)
    case.addCleanup(server.shutdown)
    endpoint = f"https://127.0.0.1:{server.server_port}/v1/dispatch"
    return endpoint, der


def exercise_profiles(case, revision, run_profile, check_peer=None, verify_feedback=None, verify_uncertain=False):
    key = case.root / "qualifier.pem"
    anchor = case.root / "qualifier.der"
    case.openssl("genpkey", "-algorithm", "EC", "-pkeyopt", "ec_paramgen_curve:P-256", "-out", str(key))
    anchor.write_bytes(case.openssl("pkey", "-in", str(key), "-pubout", "-outform", "DER"))
    seen = []
    errors = []
    recipients = {kind: start_recipient(case, kind, revision, seen, errors)
                  for kind in ("subscription", "metered", "local")}
    catalog = case.root / "engineering.json"
    case.addCleanup(catalog.write_bytes, catalog.read_bytes())
    profiles = [("subscription","subscription"), ("metered","metered"), ("subscription","metered"), ("local","local")]
    if verify_uncertain:
        profiles.append(("metered", "metered"))
    for index, (author, reviewer) in enumerate(profiles):
        with case.subTest(author=author, reviewer=reviewer):
            seen.clear()
            errors.clear()
            run = str(uuid.uuid4())
            cfg = dict(case.base_catalog, profile="qualified-inference", version=2, readPaths=[case.source_path],
                       writablePaths=[case.source_path], checks=["python-range-cases"],
                       pythonRangeCheck=dict(path=case.source_path, function=case.function,
                         cases=[dict(value=n, lower=-2, upper=4, expected=-2 <= n < 4) for n in (-3,-2,0,3,4,5)]))
            for field in ("jsonCheckPath", "jsonCheckProperty", "jsonCheckExpected"):
                cfg.pop(field)
            cfg["gateways"] = dict(evidenceFiles=[], runs=[])
            env = {"ORCHESTRIX_ENGINEERING_GATEWAY_TRUST_KEY": str(anchor)}
            now = datetime.now(timezone.utc)
            stamp = lambda seconds: (now + timedelta(seconds=seconds)).isoformat()
            for kind in sorted({author, reviewer}):
                endpoint, der = recipients[kind]
                cert_pin = digest(der)
                sub = kind == "subscription"
                local = kind == "local"
                paid = kind == "metered"
                provider = "fixture-" + kind
                observations = [dict(fixture=f, reviewVersion="fixture-v1", reviewedAt=stamp(-2), latencyMs=15,
                                     totalTokens=34, passed=True) for f in ("boundary","review")]
                payload = dict(version=2 if sub else 1, contract="orchestrix-entitlement-v2" if sub else "orchestrix-inference-v1",
                    provider=provider, model="fixture-model-v1", modelRevision="synthetic-immutable-revision-v1", funding=kind, endpoint=endpoint, certificateSha256=cert_pin,
                    tlsRootDer=encode(der), recipient=provider, location="inside" if local else "outside",
                    enforcement="entitlement-only-v2" if sub else "contained-offline-v1" if local else "bounded-charge-v1",
                    healthy=True, modelReady=True, assessmentSha256=digest(b"synthetic"), localMemoryMiB=2048 if local else None,
                    maximumConcurrent=1, priceVersion="fixture-v1", currency="USD", maximumUsd=int(paid),
                    prepaidBalanceUsd=None, inputBytes=65536, inputTokens=32000, outputTokens=4096, outputBytes=16000,
                    verifiedAt=stamp(-1), statusExpiresAt=stamp(58 if sub else 240), expiresAt=stamp(600), observations=observations)
                if sub:
                    payload["entitlement"] = dict(id="included", usedPercent=5, durationMinutes=60, resetsAt=stamp(1200),
                                                  ordinaryUsageAllowed=True, spendControlReached=False)
                wire = json.dumps(payload).encode()
                sig = p1363(case.openssl("dgst", "-sha256", "-sign", str(key), data=wire))
                evidence = case.root / (provider+".json")
                evidence.write_text(json.dumps(dict(version=1, algorithm="ES256", payload=encode(wire), signature=encode(sig))))
                cfg["gateways"]["evidenceFiles"].append(str(evidence))
                env["ORCHESTRIX_GATEWAY_TOKEN_"+digest((provider+"\n"+endpoint+"\n"+cert_pin).encode())] = json.dumps(
                    dict(provider=provider, endpoint=endpoint, certificateSha256=cert_pin, token="token-"+provider))
                roles = ([None, "author", "author-revision"] if kind == author else []) + (
                    ["review", "review-revision"] if kind == reviewer else [])
                for role in roles:
                    cfg["gateways"]["runs"].append(dict(run=run, member=case.owner, task=case.source_task, revision=revision,
                        mode="Build", provider=provider, model=payload["model"], recipient=provider, qualificationSha256=digest(wire),
                        funding={"local":"Local","subscription":"Subscription","metered":"MeteredMonetary"}[kind], role=role,
                        maximumRunUsd=2*int(author == "metered")+2*int(reviewer == "metered"), expiresAt=stamp(590)))
            catalog.write_text(json.dumps(cfg))
            if verify_uncertain and index == 4:
                case.omit_charge_receipt = True
                try:
                    uncertain_charge(case, env, run)
                    case.assertFalse(errors)
                    case.assertEqual([("fixture-metered", "author-v2")], [row[:2] for row in seen])
                finally:
                    case.omit_charge_receipt = False
                continue
            stages = run_profile(case, catalog, env, run)
            case.assertFalse(errors)
            case.assertEqual([("fixture-"+author,"author-v2",stages["author"]["dispatch"]),
                              ("fixture-"+reviewer,"review-v2",stages["review"]["dispatch"])], seen)
            if check_peer and author == reviewer == "local":
                check_peer(key, anchor, evidence, endpoint)
            if verify_feedback and author == reviewer == "local":
                seen.clear()
                later = verify_feedback(case, catalog, env, run)
                case.assertFalse(errors)
                case.assertEqual([("fixture-local", "author-v2", later["author"]["dispatch"]),
                                  ("fixture-local", "review-v2", later["review"]["dispatch"])], seen)


def installed_run(case, catalog, env, run, *, phase="provider-profile"):
    env = {**env, "ORCHESTRIX_MANAGEMENT_OBSERVABILITY_FILE":str(
        fixture_profile(case))}
    case.start_worker(engineering_env=env)
    try:
        root = f"/api/v1/workspaces/{case.workspace}"
        path = f"{root}/backlog/{case.source_task}/runs/{run}"
        if any(grant["funding"] == "MeteredMonetary" for grant in json.loads(catalog.read_text())["gateways"]["runs"]):
            operation = uuid.uuid5(uuid.UUID(case.workspace), "synthetic-metered-allowance")
            provision = f"{root}/funding-allowances/{operation}?funding=MeteredMonetary&limitUsd=10&openingConsumedUsd=0"
            case.assertIn(case.api("PUT", provision)[0], (401, 404))
            case.assertEqual(204, case.api("PUT", provision, subject="admin")[0])
            case.assertEqual(204, case.api("PUT", provision, subject="admin")[0])
        opening = installed_balances(case)
        day = datetime.now(timezone.utc).date()
        financial = f"{root}/observability/financial?from={day-timedelta(days=1)}&until={day+timedelta(days=1)}"
        status, prior = case.api("GET", financial, subject="admin")
        if status != 200:
            raise case.http_failure("workspace-financial", 200, status)
        prior_usd = prior["data"]["knownSettledUsd"]
        case.assertEqual(202, case.api("POST", path+"?mode=Build")[0])
        q = next(q for q in case.api("GET", root+"/questions")[1] if q["run"] == run)
        case.assertEqual(204, case.api("POST", f"/api/v1/runs/{run}/clarification/answer",
            dict(version=q["version"], scope=q["scope"], values=dict(acceptance="regression")))[0])
        last_state = "unknown"
        for poll in range(1, 101):
            status, job = case.api("GET", path)
            if status == 409:
                case.assertIsNone(job)
                time.sleep(.1)
                continue
            if status != 200:
                print(f"installed-seed-poll phase={phase} poll={poll} status={status} last-state={last_state}")
            case.assertEqual(200, status)
            state = job["state"]
            last_state = state if state in ("Queued", "Deferred", "Leased", "Dispatching", "ReconciliationRequired",
                "Completed", "Cancelled", "Rejected", "AwaitingClarification", "Failed", "Interrupted") else "unknown"
            if state in ("Completed","Failed","Interrupted","Cancelled"): break
            time.sleep(.1)
        if job is None:
            print(f"installed-seed-poll phase={phase} poll={poll} status={status} last-state={last_state}")
        case.assertIsNotNone(job, "Run did not provide a stable, authorized terminal observation")
        if job["state"] != "Completed":
            print(f"installed-seed-poll phase={phase} poll={poll} status={status} last-state={last_state}")
        case.assertEqual("Completed", job["state"], job["reason"])
        graph = case.cli("run","graph",case.source_task,run)
        case.assertEqual(graph, case.api("GET", path+"/graph")[1])
        case.assertEqual(404, case.api("GET", path+"/graph", subject="outsider")[0])
        stages = {s["role"]: s for s in graph["stages"]}
        grants = {g["role"]: g for g in json.loads(catalog.read_text())["gateways"]["runs"] if g["run"] == run}
        charged = verify_installed_ledger(case, run, grants, stages)
        import importlib.util
        from pathlib import Path
        spec = importlib.util.spec_from_file_location("v04_incident_journey", Path(__file__).with_name("incident_journey.py"))
        incidents = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(incidents)
        incidents.check_review(case, run, stages)
        verify_operational_views(case, root, run, financial, prior_usd, charged, stages)
        closing = [opening[0] + charged, opening[1] + charged, 0, 0]
        case.assertEqual(closing, installed_balances(case))
        for stage in stages.values():
            if stage["funding"] == "MeteredMonetary":
                ceiling, = (r for r in stage["resources"] if r["scope"] == "Workspace" and r["kind"] == "MonetarySpend")
                case.assertEqual((1, 0, 0.25), (ceiling["reserved"], ceiling["held"], ceiling["actual"]))
        case.assertEqual(["author"], stages["review"]["prerequisites"])
        case.assertIn("dispatches=2", case.state(run))
        if grants["author"]["funding"] == "Subscription" and grants["review"]["funding"] == "MeteredMonetary":
            policy = incidents.open_incident(case, root, run)
            case.stop()
            bounded = case.command("dotnet", str(case.seed), "query-budget", *case.seed_args, data=case.password+"\n")
            case.assertIn("Row and decoded-byte budgets rejected oversized queries; workspace grants matched.", bounded.stdout)
            probe = case.command("dotnet", str(case.seed), "incident-delivery", *case.seed_args, data=case.password+"\n")
            case.assertIn("2 delivery attempts, 1 stable notification identity, retry acknowledged", probe.stdout)
            case.start_worker(engineering_env=env)
            incidents.after_restart(case, root, policy)
            restarted_graph = case.cli("run", "graph", case.source_task, run)
            if graph != restarted_graph:
                raise case.graph_comparison_failure(graph, restarted_graph)
            case.assertEqual(graph, case.api("GET", path + "/graph")[1])
            case.assertEqual(charged, verify_installed_ledger(case, run, grants, stages))
            verify_operational_views(case, root, run, financial, prior_usd, charged, stages)
            case.assertEqual(closing, installed_balances(case))
        return stages
    finally:
        case.stop()


def uncertain_charge(case, env, run):
    """A dispatched paid author returns a receipt with no authoritative USD amount."""
    env = {**env, "ORCHESTRIX_MANAGEMENT_OBSERVABILITY_FILE": str(fixture_profile(case))}
    root = f"/api/v1/workspaces/{case.workspace}"
    path = f"{root}/backlog/{case.source_task}/runs/{run}"
    day = datetime.now(timezone.utc).date()
    financial = f"{root}/observability/financial?from={day-timedelta(days=1)}&until={day+timedelta(days=1)}"
    case.start_worker(engineering_env=env)
    try:
        status, opening = case.api("GET", financial, subject="admin")
        if status != 200:
            raise case.http_failure("workspace-financial", 200, status)
        case.assertEqual(202, case.api("POST", path+"?mode=Build")[0])
        q = next(q for q in case.api("GET", root+"/questions")[1] if q["run"] == run)
        case.assertEqual(204, case.api("POST", f"/api/v1/runs/{run}/clarification/answer",
            dict(version=q["version"], scope=q["scope"], values=dict(acceptance="regression")))[0])
        sql = f"""SELECT r.held_amount FROM orchestration.scheduled_jobs j
            JOIN accounting.resource_reservations r USING(job_id)
            JOIN accounting.capacity_accounts a USING(account_id)
            WHERE j.state=4 AND j.work_reference LIKE 'v02-stage:{uuid.UUID(run).hex}:%'
            AND a.scope=2 AND a.resource_kind=0 AND a.currency='USD'"""
        for _ in range(100):
            result = case.sql("orchestrix_test", sql).stdout.strip()
            if result:
                break
            time.sleep(.1)
        case.assertEqual(1, float(result), "paid effect must retain the workspace hold")
        for restart in (False, True):
            if restart:
                case.stop()
                case.start_worker(engineering_env=env)
            status, response = case.api("GET", financial, subject="admin")
            case.assertEqual(200, status)
            data = response["data"]
            case.assertEqual(opening["data"]["knownSettledUsd"], data["knownSettledUsd"])
            case.assertEqual(opening["data"]["unknownCharges"] + 1, data["unknownCharges"])
            case.assertEqual(opening["data"]["unknownExposureUsd"] + 1, data["unknownExposureUsd"])
    finally:
        case.stop()


def fixture_profile(case):
    from pathlib import Path
    profile = json.loads((Path(__file__).resolve().parents[3] / "deploy/observability/lightweight.json").read_text())
    profile["sampleSeconds"] = 1
    path = case.root / "observability.json"
    path.write_text(json.dumps(profile))
    return path


def verify_operational_views(case, root, run, financial, opening, independent_charge, stages):
    status, result = case.api("GET", financial, subject="admin")
    case.assertEqual(200, status)
    case.assertEqual("USD", result["data"]["currency"])
    case.assertEqual(independent_charge, result["data"]["knownSettledUsd"] - opening)
    estimate = result["data"]["spendingEstimate"]
    case.assertEqual(1, estimate["version"])
    if independent_charge:
        case.assertGreater(estimate["eligiblePaidDispatches"], 0)
    # No role in this fixture has three prior comparable metered settlements.
    case.assertEqual(0, estimate["estimatedDispatches"])
    case.assertIsNone(estimate["estimatedUsd"])
    case.assertIsNone(estimate["actualMinusEstimatedUsd"])
    if independent_charge:
        for dimension in ("repository", "repository-base"):
            status, selection = case.api("GET", financial + "&dimension=" + dimension, subject="admin")
            case.assertEqual(200, status)
            rows = selection["data"]["attribution"]
            case.assertEqual({dimension}, {row["dimension"] for row in rows})
            case.assertEqual(selection["data"]["knownSettledUsd"], sum(row["knownUsd"] for row in rows))
    case.assertIn(case.api("GET", financial, subject="outsider")[0], (401, 404))
    detail = f"{root}/observability/tasks/{case.source_task}/runs/{run}"
    case.assertEqual(404, case.api("GET", detail, subject="outsider")[0])
    after, events = 0, []
    while after is not None:
        status, page = case.api("GET", detail + "?after=" + str(after))
        case.assertEqual(200, status)
        events.extend(page["events"])
        after = page["nextAfter"]
    case.assertTrue(events)
    sequences = [e["sequence"] for e in events]
    case.assertEqual(sorted(set(sequences)), sequences)
    case.assertTrue(all(e["workspace"] == case.workspace and e["run"] == run for e in events))
    case.assertTrue(any(e["kind"] == "job" and e["traceId"] for e in events))
    # Derive parent residence independently from the received ordered PostgreSQL event timestamps.
    # Optional stages with no job cannot accrue a duration, tokens or a charge.
    from datetime import datetime
    parse_time = lambda instant: datetime.fromisoformat(instant.replace("Z", "+00:00"))
    admitted = [e for e in events if e["job"] == run and e["kind"] == "clarification" and e["state"] == 5]
    terminal = [e for e in events if e["job"] == run and e["kind"] == "job" and e["state"] == 5]
    case.assertEqual(1, len(admitted))
    case.assertTrue(terminal)
    elapsed = (parse_time(terminal[0]["persistedAt"]) - parse_time(admitted[0]["persistedAt"])).total_seconds() * 1000
    case.assertAlmostEqual(elapsed, page["elapsedMs"], places=3)
    materialized = {s["job"] for s in stages.values() if s["job"]}
    case.assertEqual(materialized, {t["job"] for t in page["timings"]})
    case.assertTrue(all(t["elapsedMs"] is not None and t["elapsedMs"] >= 0 for t in page["timings"]))
    case.assertTrue(all(effect["job"] in materialized and effect["run"] == run for effect in page["effects"]))
    case.assertEqual(independent_charge, sum(effect["actualUsd"] for effect in page["effects"]
                                             if effect["metered"] and effect["actualUsd"] is not None))
    cli = case.cli("observe", "run", case.source_task, run)
    case.assertEqual(page["elapsedMs"], cli["elapsedMs"])
    case.assertEqual(page["timings"], cli["timings"])
    expected = {s["settlement"] for s in stages.values() if s["settlement"]}
    case.assertEqual(expected, {e["sourceId"] for e in events if e["kind"] == "settlement"})
    case.assertFalse(any(e["job"] not in {s["job"] for s in stages.values()} for e in events if e["job"]))


def installed_balances(case):
    workspace = uuid.UUID(case.workspace).hex
    member = uuid.UUID(case.owner).hex
    # Distinct limits on one cost. Compare the workspace and requester independently.
    result = case.sql("orchestrix_test", f"""
        SELECT json_build_array(
            coalesce(sum(consumed) FILTER (WHERE resource_kind = 0), 0),
            coalesce(sum(consumed) FILTER (WHERE resource_kind = 11), 0),
            coalesce(sum(reserved) FILTER (WHERE resource_kind = 0), 0),
            coalesce(sum(reserved) FILTER (WHERE resource_kind = 11), 0))
        FROM accounting.capacity_accounts WHERE scope = 2 AND
            ((resource_kind = 0 AND currency = 'USD' AND scope_id = '@workspace:{workspace}')
             OR (resource_kind = 11 AND scope_id = '{workspace}:{member}'))
        """)
    return json.loads(result.stdout)


def verify_installed_ledger(case, run, grants, stages):
    # Read scheduling and financial records directly. Only the canonical run UUID enters SQL.
    identifier = uuid.UUID(run)
    result = case.sql("orchestrix_test", f"""
        SELECT json_build_object(
            'role', CASE WHEN j.job_id = '{identifier}' THEN 'verify' ELSE split_part(j.work_reference, ':', 4) END,
            'job', j.job_id, 'dispatch', j.dispatch_id, 'provider', j.provider_id, 'funding', j.funding,
            'authority', c.payload #> '{{Inputs,Authority}}',
            'receipt', s.event_id, 'terminal', s.terminal_confirmed, 'reference', s.evidence_reference,
            'charges', (SELECT json_agg(json_build_array(o #>> '{{Resource,Kind}}', o #>> '{{Resource,Currency}}', o -> 'Amount'))
                FROM jsonb_array_elements(s.observations) AS observation(o) WHERE o #>> '{{Resource,Kind}}' IN ('0', '1')),
            'holds', (SELECT json_agg(json_build_array(a.resource_kind, a.scope_id, a.currency,
                    r.reserved_amount, r.held_amount, r.actual_amount))
                FROM accounting.resource_reservations r JOIN accounting.capacity_accounts a USING (account_id)
                WHERE r.job_id = j.job_id AND a.scope = 2 AND a.resource_kind IN (0, 1, 11)))
        FROM orchestration.scheduled_jobs j
        LEFT JOIN orchestration.clarification_events c ON c.job_id = j.job_id AND c.event_kind = 7
        LEFT JOIN accounting.settlement_events s ON s.job_id = j.job_id
        WHERE j.job_id = '{identifier}' OR j.work_reference LIKE 'v02-stage:{identifier.hex}:%'
        """)
    records = [json.loads(line) for line in result.stdout.splitlines() if line.strip()]
    # A duplicate dispatch or settlement also duplicates its row in this join.
    case.assertCountEqual(["author", "review", "verify"], [row["role"] for row in records])
    case.assertEqual(3, len({row["dispatch"] for row in records}))
    expected_funding = {"MeteredMonetary": 3, "Local": 4, "Subscription": 1}
    workspace = uuid.UUID(case.workspace).hex
    member_account = workspace + ":" + uuid.UUID(case.owner).hex
    total = 0
    for row in records:
        role = row["role"]
        stage = stages[role]
        case.assertEqual((stage["job"], stage["dispatch"], stage["settlement"], True),
                         (row["job"], row["dispatch"], row["receipt"], row["terminal"]))
        authority = row["authority"]
        case.assertEqual((case.owner, case.owner, case.workspace, case.source_task, grants["author"]["revision"]),
                         (authority["Owner"], authority["Requester"], authority["Scope"]["Workspace"],
                          authority["Scope"]["Task"], authority["Scope"]["Revision"]))
        if role == "verify":
            case.assertEqual((run, 4), (row["job"], row["funding"]))
            case.assertTrue(row["reference"].startswith("t04-candidate:"))
            paid = False
        else:
            grant = grants[role]
            case.assertEqual((grant["provider"], expected_funding[grant["funding"]]),
                             (row["provider"], row["funding"]))
            case.assertEqual("execution:" + uuid.UUID(row["dispatch"]).hex, row["reference"])
            paid = grant["funding"] == "MeteredMonetary"
        if paid:
            case.assertEqual([["0", "USD", 0.25]], row["charges"])
            case.assertCountEqual([[0, "@workspace:" + workspace, "USD", 1, 0, 0.25],
                                   [11, member_account, None, 1, 0, 0.25]], row["holds"])
            total += row["charges"][0][2]
        else:
            case.assertIsNone(row["charges"])
            case.assertEqual([[11, member_account, None, 0, 0, 0]], row["holds"])
    # The query includes all children irrespective of provider and funding. Conditional roles
    # have neither a job in the ledger nor a receipt or a reservation in the client graph.
    for role in ("author-revision", "review-revision"):
        stage = stages[role]
        case.assertEqual(("NotRun", None, None, None, []),
                         (stage["state"], stage["job"], stage["dispatch"], stage["settlement"], stage["resources"]))
    return total


def installed_author_feedback(case, catalog, env, source_run):
    # Use the actual approved candidate and persisted measurements from the completed local profile.
    publication = f"/api/v1/workspaces/{case.workspace}/backlog/{case.source_task}/runs/{source_run}/candidate/publication"
    case.start_worker(engineering_env=env)
    try:
        code, prepared = case.api("GET", publication)
        case.assertEqual(200, code)
        seal = prepared["digest"]
        case.assertEqual(202, case.api("POST", publication + "/" + seal + "/approve")[0])
    finally:
        case.stop()
    cfg = json.loads(catalog.read_text())
    gateway = cfg["gateways"]
    target_run = str(uuid.uuid4())
    for grant in gateway["runs"]:
        grant["run"] = target_run
    gateway["routing"] = dict(version="reviewed-author-v1", priority="Latency", minimumReviewedFixtures=1)
    gateway["reviewedAuthorFixtures"] = [dict(sourceTask=case.source_task, sourceRevision=prepared["manifest"]["taskRevision"],
                                             approvals={"fixture-local": seal})]
    catalog.write_text(json.dumps(cfg))
    stages = installed_run(case, catalog, env, target_run, phase="reviewed-author-feedback")
    assessment, = stages["author"]["routingEvidence"]["assessments"]
    case.assertEqual([seal], assessment["reviewVersions"])
    case.assertEqual(1, assessment["reviewedFixtures"])
    case.assertGreater(assessment["averageLatencyTicks"], 0)
    case.assertEqual(34, assessment["averageTotalTokens"])
    return stages
