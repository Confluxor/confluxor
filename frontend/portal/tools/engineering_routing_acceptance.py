"""Check installed routing transitions and actual stock admission without dispatching work."""
from datetime import datetime, timedelta, timezone
import hashlib
import importlib.util
import json
from pathlib import Path
import uuid

from engineering_generation_acceptance import prepare


ROUTE = "/api/v1/configuration/installation/routing/engineering"
LEFT, RIGHT = "fixture-left", "fixture-right"


def operation():
    return str(uuid.uuid4())


def ledger_operation(identifier):
    data = bytearray(hashlib.sha256(f"engineering-routing/v1\n{identifier}".encode()).digest()[:16])
    data[6] = (data[6] & 0x0f) | 0x80
    data[8] = (data[8] & 0x3f) | 0x80
    return uuid.UUID(bytes=bytes(data))


def signed_catalogs(app, revision, ranked, build, fallback, seen, errors):
    source = Path(__file__).resolve().parents[3] / "tests/independent/engineering/qualified_runtime.py"
    spec = importlib.util.spec_from_file_location("installed_routing_gateways", source)
    wire = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(wire)
    key, anchor = app.root / "routing-qualifier.pem", app.root / "routing-qualifier.der"
    app.openssl("genpkey", "-algorithm", "EC", "-pkeyopt", "ec_paramgen_curve:P-256", "-out", str(key))
    anchor.write_bytes(app.openssl("pkey", "-in", str(key), "-pubout", "-outform", "DER"))
    now = datetime.now(timezone.utc)

    def stamp(seconds):
        return (now + timedelta(seconds=seconds)).isoformat()

    model = "fixture-model-v1"
    env = {"ORCHESTRIX_ENGINEERING_GATEWAY_TRUST_KEY": str(anchor)}
    files, seals = [], {}
    for provider in (LEFT, RIGHT):
        endpoint, certificate = wire.start_recipient(app, provider.removeprefix("fixture-"), revision, seen, errors)
        pin = wire.digest(certificate)
        evidence = dict(version=1, contract="orchestrix-inference-v1", provider=provider, model=model,
            modelRevision="synthetic-routing-model-v1", funding="local", endpoint=endpoint, certificateSha256=pin,
            tlsRootDer=wire.encode(certificate), recipient=provider, location="inside", enforcement="contained-offline-v1",
            healthy=True, modelReady=True, assessmentSha256=wire.digest(b"synthetic-routing"), localMemoryMiB=256,
            maximumConcurrent=1, priceVersion="fixture-v1", currency="USD", maximumUsd=0, prepaidBalanceUsd=None,
            inputBytes=65536, inputTokens=32000, outputTokens=4096, outputBytes=16000, verifiedAt=stamp(-1),
            statusExpiresAt=stamp(540), expiresAt=stamp(600), observations=[dict(fixture=f, reviewVersion="fixture-v1",
                reviewedAt=stamp(-2), latencyMs=1, totalTokens=5, passed=True) for f in ("boundary", "review")])
        payload = json.dumps(evidence).encode()
        path = app.root / (provider + "-routing.json")
        path.write_text(json.dumps(dict(version=1, algorithm="ES256", payload=wire.encode(payload),
            signature=wire.encode(wire.p1363(app.openssl("dgst", "-sha256", "-sign", str(key), data=payload))))))
        path.chmod(0o600)
        files.append(str(path))
        seals[provider] = wire.digest(payload)
        binding = "ORCHESTRIX_GATEWAY_TOKEN_" + wire.digest((provider + "\n" + endpoint + "\n" + pin).encode())
        env[binding] = json.dumps(dict(provider=provider, endpoint=endpoint, certificateSha256=pin,
                                      token="token-" + provider))

    def grant(run, provider, mode, **fields):
        return dict(run=run, member=app.owner, task=app.source_task, revision=revision, mode=mode, provider=provider,
            model=model, recipient=provider, qualificationSha256=seals[provider], funding="Local", maximumRunUsd=0,
            expiresAt=stamp(590), **fields)

    defaults = [grant(run, provider, "Analyze") for run in ranked for provider in (LEFT, RIGHT)]
    defaults.extend(grant(run, LEFT, "Build") for run in build)
    baseline = dict(app.base_catalog, profile="qualified-inference", version=2, readPaths=[app.source_path],
        writablePaths=[app.source_path], checks=["python-range-cases"], pythonRangeCheck=dict(
            path=app.source_path, function=app.function,
            cases=[dict(value=n, lower=-2, upper=4, expected=-2 <= n < 4) for n in (-3, -2, 0, 3, 4, 5)]))
    for field in ("jsonCheckPath", "jsonCheckProperty", "jsonCheckExpected"):
        baseline.pop(field, None)

    def catalog(preferred, reviewer, predecessor):
        # Keep the underlying ordered grants identical when interchanging their named roles.
        bindings = sorted(((preferred, "author"), (reviewer, "review")))
        roles = [grant(run, provider, "Build", role=role) for run in build
                 for provider, role in bindings]
        return dict(baseline, gateways=dict(evidenceFiles=files,
            runs=[*defaults, *roles, grant(fallback, RIGHT, "Analyze", fallbackFrom=predecessor)],
            routing=dict(version="routing-" + preferred, priority=6, preferredProvider=preferred)))

    return env, (catalog(LEFT, RIGHT, ranked[0]), catalog(RIGHT, LEFT, ranked[0]),
                 catalog(RIGHT, LEFT, operation()))


def exercise(app):
    ranked = tuple(operation() for _ in range(3))
    build = tuple(operation() for _ in range(3))
    fallback = operation()
    revision = app.command("dotnet", str(app.seed), "routes", *app.seed_args, app.source_task,
                           data=app.password + "\n").stdout.strip()
    db = "orchestrix_test"
    # Supply empty capacity accounts for the two fixture aliases so both can compete during ranking.
    accounts = [(1, provider, kind, limit) for provider in (LEFT, RIGHT)
                for kind, limit in ((5, 1_000_000), (9, 4), (10, 4))]
    values = ",\n".join(f"('{operation()}',{scope},'{provider}',{kind},{limit},0,0,0)"
                        for scope, provider, kind, limit in accounts)
    app.sql(db, f"""
        INSERT INTO accounting.capacity_accounts
            (account_id,scope,scope_id,resource_kind,capacity,initial_consumed,consumed,reserved)
        VALUES {values}
    """)
    seen, errors = [], []
    gateway_env, catalogs = signed_catalogs(app, revision, ranked, build, fallback, seen, errors)
    app.generation_environment, material = prepare(app, routing=catalogs)
    # Stock selection checks the dispatch policy at admission. Every admitted run stops at
    # its unanswered clarification, and both enrolled recipients are zero-cost loopback fixtures.
    app.generation_environment.update(gateway_env, ORCHESTRIX_MANAGEMENT_ADMISSION="enabled",
                                      ORCHESTRIX_MANAGEMENT_DISPATCH="enabled")
    app.generation_material = material
    app.portal_scopes += " platform:routing:read platform:routing:manage"
    identity = app.root / "identity.json"
    original_identity, original_jwt = identity.read_bytes(), app.jwt
    attempts = app.sql(db, "SELECT COUNT(*) FROM orchestration.execution_attempts").stdout.strip()
    tasks = f"/api/v1/workspaces/{app.workspace}/backlog/{app.source_task}/runs/"

    def browser(phase):
        identity.write_bytes(original_identity)
        app.jwt = original_jwt
        return app.browser_journey("engineering-routing-" + phase, "auth0")

    def cli(*args):
        return app.cli("platform", "routing", *args)

    def verify_stock_choice(index, preferred, reviewer):
        for mode, run in (("Analyze", ranked[index]), ("Build", build[index])):
            code, response = app.api("POST", tasks + run + "?mode=" + mode)
            app.assertEqual(202, code)
            app.assertEqual("AwaitingClarification", response["state"])
        chosen = app.sql(db, f"""
            SELECT j.provider_id, c.payload #>> '{{Inputs,RoutingEvidence,ProposedRoute,ProviderId}}',
                   c.payload #>> '{{Inputs,RoutingEvidence,PreferencesVersion}}'
            FROM orchestration.scheduled_jobs j JOIN orchestration.clarification_events c USING (job_id)
            WHERE j.job_id='{ranked[index]}' AND c.event_kind=5 AND j.dispatch_id IS NULL
        """).stdout.strip()
        app.assertEqual(f"{preferred}|{preferred}|routing-{preferred}", chosen)
        roles = app.sql(db, f"""
            SELECT stage->>'Role', stage->>'Provider', stage->>'Model'
            FROM orchestration.clarification_events c
            CROSS JOIN LATERAL jsonb_array_elements(c.payload #> '{{Inputs,StageGraph,Grants}}') stage
            WHERE c.job_id='{build[index]}' AND c.event_kind=5 AND stage->>'Role' IN ('author','review')
            ORDER BY 1
        """).stdout.splitlines()
        app.assertEqual([f"author|{preferred}|fixture-model-v1", f"review|{reviewer}|fixture-model-v1"], roles)

    declaration = browser("declare")
    first, alternate, inventory = material["primary"], material["alternate"], material["inventory"]
    app.assertEqual((app.owner, first, alternate, "declare", 1),
        tuple(declaration[key] for key in ("actor", "expectedBase", "generation", "effect", "generationVersion")))
    initial = cli()
    app.assertEqual((first, first, 0), tuple(initial[key] for key in
        ("runningGeneration", "selectedGeneration", "loadedVersion")))
    verify_stock_choice(0, LEFT, RIGHT)
    app.assertEqual((409, None), app.api("POST", ROUTE + "/declare", dict(version=1, operation=operation(),
        expectedVersion=1, expectedInventory=inventory, expectedBase=first, target=material["substituted"])))
    app.assertIn(app.api("GET", ROUTE, subject="outsider")[0], (401, 403, 404))

    def activate(base, target, consent):
        arguments = ("activate", operation(), str(consent["generationVersion"]), inventory, base, target,
                     consent["operation"], str(consent["generationVersion"]))
        accepted = cli(*arguments)
        app.assertEqual(accepted, cli(*arguments))
        app.assertEqual((app.owner, target, consent["operation"], True, consent["generationVersion"] + 1),
            tuple(accepted[key] for key in ("actor", "generation", "declaration", "restartRequired", "generationVersion")))
        return accepted

    activated = activate(first, alternate, declaration)
    pending = cli()
    app.assertEqual((first, alternate, 0), tuple(pending[key] for key in
        ("runningGeneration", "selectedGeneration", "loadedVersion")))
    app.stop()
    restarted = browser("reverse")
    app.assertEqual((alternate, 2, RIGHT), (restarted["running"]["runningGeneration"],
        restarted["running"]["loadedVersion"], restarted["running"]["routeOrder"]["preferredProvider"]))
    verify_stock_choice(1, RIGHT, LEFT)
    app.assertEqual((404, None), app.api("POST", tasks + fallback + "?mode=Analyze"))
    app.assertEqual("0", app.sql(db, f"""
        SELECT COUNT(*) FROM orchestration.scheduled_jobs WHERE job_id='{fallback}'
    """).stdout.strip())

    reversal = restarted["declaration"]
    app.assertEqual((app.owner, alternate, first, 3),
        tuple(reversal[key] for key in ("actor", "expectedBase", "generation", "generationVersion")))
    restored = activate(alternate, first, reversal)
    app.stop()
    final = browser("restored")
    app.assertEqual(final, cli())
    app.assertEqual((first, 4, LEFT), (final["runningGeneration"], final["loadedVersion"],
                                     final["routeOrder"]["preferredProvider"]))
    verify_stock_choice(2, LEFT, RIGHT)
    rows = app.sql(db, f"""
        SELECT version, operation_id, actor_id, source_version, generation_id
        FROM orchestration.engineering_generation WHERE deployment_id='{material["deployment"]}' ORDER BY version
    """).stdout.splitlines()
    app.assertEqual([f"{entry['generationVersion']}|{ledger_operation(entry['operation'])}|{app.owner}|"
                     f"{entry['sourceVersion'] if entry['sourceVersion'] is not None else 0}|{entry['generation']}"
                     for entry in (declaration, activated, reversal, restored)], rows)
    audit = app.sql(db, f"""
        SELECT governance->>'request', COUNT(*) FROM observability.governance_archive
        WHERE governance->>'deployment'='{material["deployment"]}'
          AND governance->>'actor'='{app.owner}' AND governance->>'rule'='24'
          AND governance->>'outcome'='6'
        GROUP BY 1
    """).stdout.splitlines()
    app.assertCountEqual([f"{ledger_operation(entry['operation'])}|1"
                          for entry in (declaration, activated, reversal, restored)], audit)
    app.assertEqual(attempts, app.sql(db, "SELECT COUNT(*) FROM orchestration.execution_attempts").stdout.strip())
    app.assertEqual(([], []), (seen, errors))
