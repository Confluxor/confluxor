"""Verify installed Admin, CLI and the durable reservation writer on the same disposable database."""
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
import os
import select
import subprocess
import time
import uuid


DATABASE = "orchestrix_test"
PATH = "/api/v1/configuration/installation/funding/metered"
OPERATIONS = ("installation.finance.allocations.read", "installation.finance.allocations.manage")


def identifier():
    return str(uuid.uuid4())


def prepare(app, first, second, pool):
    deployment = identifier()
    directory = app.root / "allocation-authority"
    directory.mkdir(mode=0o700)

    def write(name, value):
        path = directory / name
        with path.open("xb") as stream:
            os.fchmod(stream.fileno(), 0o600)
            stream.write(json.dumps(value).encode())
        return str(path), hashlib.sha256(path.read_bytes()).hexdigest()

    grants, grant_hash = write("grants.json", dict(version=1, deployment=deployment,
        grants=[dict(principal=app.owner, operation=operation) for operation in OPERATIONS]))
    enrollment, enrollment_hash = write("funding.json", dict(version=1, deployment=deployment,
        pools=[dict(account=pool, resource=0, workspaces=[first, second])]))
    result = subprocess.run([app.tools["dotnet"], str(app.root / "worker/Orchestrix.Worker.dll"),
        "installation-grants", "activate", grants, deployment, "uninitialized", grant_hash],
        cwd=app.root, env={"HOME": str(app.root), "PATH": os.defpath, "DOTNET_CLI_TELEMETRY_OPTOUT": "1"},
        capture_output=True, timeout=20)
    app.assertEqual(0, result.returncode, "Dedicated allocation grant activation failed")
    app.funding_environment = {
        "ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID": deployment,
        "ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE": grants,
        "ORCHESTRIX_MANAGEMENT_FUNDING_ALLOCATIONS_FILE": enrollment,
        "ORCHESTRIX_MANAGEMENT_FUNDING_ALLOCATIONS_SHA256": enrollment_hash,
        "ORCHESTRIX_MANAGEMENT_ADMISSION": "disabled", "ORCHESTRIX_MANAGEMENT_DISPATCH": "disabled",
        "ORCHESTRIX_MANAGEMENT_PUBLICATION": "disabled",
    }
    app.funding_material = dict(first=first, second=second)
    app.portal_scopes += " platform:finance:allocations:read platform:finance:allocations:manage"
    return deployment


def contend_with_reservation(app, job, command):
    """Hold the real scheduler transaction and observe the HTTP writer blocked behind it."""
    arguments = [app.tools["dotnet"], str(app.seed), "allocation-reserve", *app.seed_args, job, "contend"]
    with subprocess.Popen(arguments, cwd=app.root, env=app.env, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          stderr=subprocess.DEVNULL, text=True) as child:
        try:
            child.stdin.write(app.password + "\n")
            child.stdin.flush()
            app.assertTrue(select.select([child.stdout], [], [], 10)[0], "Scheduler writer did not reach the barrier")
            app.assertEqual("reservation-ready", child.stdout.readline().strip())
            with ThreadPoolExecutor(max_workers=1) as executor:
                contender = executor.submit(app.api, "POST", PATH, command)
                try:
                    deadline = time.monotonic() + 4
                    blocked = False
                    while not contender.done() and time.monotonic() < deadline:
                        result = app.sql(DATABASE, """
                            SELECT EXISTS (
                              SELECT FROM pg_stat_activity waiter CROSS JOIN pg_stat_activity writer
                              WHERE writer.application_name='V061FixtureAllocationReserve'
                                AND waiter.datname=current_database()
                                AND writer.pid=ANY(pg_blocking_pids(waiter.pid))
                                AND waiter.query LIKE '%orchestration.scheduler_state%FOR UPDATE%'
                            )
                        """)
                        blocked = result.stdout.strip() == "t"
                        if blocked:
                            break
                        time.sleep(0.025)
                finally:
                    output, _ = child.communicate("commit\n", timeout=15)
                app.assertTrue(blocked, "Installed allocation did not contend on the real scheduler transaction")
                app.assertEqual((0, "reservation-committed"), (child.returncode, output.strip()))
                app.assertEqual((422, None), contender.result(timeout=10))
        finally:
            if child.poll() is None:
                child.kill()
                child.wait(timeout=10)


def exercise(app):
    first, second, pool = (identifier() for _ in range(3))
    deployment = prepare(app, first, second, pool)
    setup = app.command("dotnet", str(app.seed), "allocation-prepare", *app.seed_args, first, second, pool,
                        data=app.password + "\n")
    first_job, second_job = (str(uuid.UUID(line)) for line in setup.stdout.splitlines())
    identity = app.root / "identity.json"
    original_identity = identity.read_bytes()
    original_jwt = app.jwt
    original_attempts = app.sql(DATABASE, "SELECT COUNT(*) FROM orchestration.execution_attempts").stdout.strip()

    def browser(phase):
        identity.write_bytes(original_identity)
        app.jwt = original_jwt
        return app.browser_journey("funding-" + phase, "auth0")

    def cli(*args):
        return app.cli("platform", "allocation", "metered", *args)

    def check_receipt(observation, action, expected, effects):
        command, receipt = observation["command"], observation["receipt"]
        operation = str(uuid.UUID(command["operation"]))
        app.assertEqual(dict(version=1, operation=operation, expectedVersion=expected, action=action,
            **effects), command)
        app.assertEqual((operation, app.owner, action, expected + 1),
            (receipt["operation"], receipt["actor"], receipt["action"], receipt["version"]))
        app.assertEqual(effects.get("sourceVersion"), receipt["sourceVersion"])
        return operation

    created = browser("create")
    create_first = check_receipt(created[0], "create", 0, dict(to=first, amount="60"))
    create_second = check_receipt(created[1], "create", 1, dict(to=second, amount="30"))
    app.assertEqual([dict(workspace=first, before="0", after="60")], created[0]["receipt"]["effects"])
    app.assertEqual([dict(workspace=second, before="0", after="30")], created[1]["receipt"]["effects"])
    app.assertEqual(created[0]["receipt"], cli("create", create_first, "0", first, "60"))
    app.assertEqual(created[1]["receipt"], cli("create", create_second, "1", second, "30"))
    app.assertEqual(2, cli()["version"])
    app.assertIn(app.api("GET", PATH, subject="outsider")[0], (401, 404))
    app.assertEqual((404, None), app.api("GET", PATH.replace("metered", "prepaid")))

    reserve = app.command("dotnet", str(app.seed), "allocation-reserve", *app.seed_args, first_job,
                          data=app.password + "\n")
    app.assertEqual("reservation-committed", reserve.stdout.strip())
    cut = dict(version=1, operation=identifier(), expectedVersion=2, action="transfer", **{
        "from": first, "to": second, "amount": "10"})
    contend_with_reservation(app, second_job, cut)
    contested = cli()
    app.assertEqual(2, contested["version"])
    app.assertEqual({first: "55", second: "0"}, {row["workspace"]: row["held"] for row in contested["allocations"]})

    app.stop()
    moved, undone = browser("transfer")
    transfer = check_receipt(moved, "transfer", 2, {"from": first, "to": second, "amount": "1.125001"})
    reverse = check_receipt(undone, "reverse", 3, dict(sourceVersion=3))
    app.assertEqual([
        dict(workspace=first, before="60", after="58.874999"),
        dict(workspace=second, before="30", after="31.125001")], moved["receipt"]["effects"])
    app.assertEqual([dict(workspace=effect["workspace"], before=effect["after"], after=effect["before"])
                     for effect in moved["receipt"]["effects"]], undone["receipt"]["effects"])
    app.assertEqual(moved["receipt"], cli("transfer", transfer, "2", first, second, "1.125001"))

    app.stop()
    observed = browser("restarted")
    state = cli()
    app.assertEqual((4, "100", undone["receipt"]), (state["version"], state["ceiling"], state["latest"]))
    app.assertEqual(undone["receipt"], cli("reverse", reverse, "3", "3"))
    app.assertEqual((409, None), app.api("POST", PATH, {**moved["command"], "amount": "1.125002"}))
    app.assertEqual((409, None), app.api("POST", PATH, dict(version=1, operation=identifier(),
        expectedVersion=4, action="reverse", sourceVersion=3)))
    app.assertEqual([[first, "60", "0", "55"], [second, "30", "0", "0"]], observed)

    operations = (create_first, create_second, transfer, reverse)
    rows = app.sql(DATABASE, f"""
        SELECT version, operation_id, receipt->>'actor', receipt->'command'->>'action'
        FROM accounting.funding_allocation_events
        WHERE pool_id='{pool}' AND deployment_id='{deployment}' ORDER BY version
    """).stdout.splitlines()
    app.assertEqual([f"{version}|{operation}|{app.owner}|{action}"
        for version, (operation, action) in enumerate(zip(operations, (1, 1, 2, 3)), 1)], rows)
    accounts = app.sql(DATABASE, f"""
        SELECT p.workspace_id, p.account_id, trim_scale(p.ceiling), trim_scale(a.consumed), trim_scale(a.reserved)
        FROM (SELECT DISTINCT ON (account_id) * FROM accounting.funding_allocation_positions
              WHERE pool_id='{pool}' ORDER BY account_id, version DESC) p
        JOIN accounting.capacity_accounts a USING (account_id)
    """).stdout.splitlines()
    app.assertCountEqual([f"{first}|{create_first}|60|0|55", f"{second}|{create_second}|30|0|0"], accounts)
    held = app.sql(DATABASE, f"""
        SELECT job_id, held_amount FROM accounting.resource_reservations
        WHERE account_id='{create_first}' ORDER BY held_amount
    """).stdout.splitlines()
    app.assertEqual([f"{first_job}|20", f"{second_job}|35"], held)
    app.assertEqual(original_attempts,
        app.sql(DATABASE, "SELECT COUNT(*) FROM orchestration.execution_attempts").stdout.strip())
    governed = app.sql(DATABASE, f"""
        SELECT governance->>'request', governance->>'outcome', COUNT(*)
        FROM observability.governance_archive
        WHERE governance->>'deployment'='{deployment}' AND governance->>'actor'='{app.owner}'
          AND governance->>'rule'='27'
          AND (governance->>'outcome' IN ('6', '7')
            OR (governance->>'request'='{cut["operation"]}' AND governance->>'outcome'='2'))
        GROUP BY 1, 2
    """).stdout.splitlines()
    app.assertCountEqual([f"{operation}|{outcome}|1" for operation in operations for outcome in (6, 7)]
        + [f"{cut['operation']}|2|1"], governed)
