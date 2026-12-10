"""Cross-client selection through the stock Worker and isolated synthetic catalog."""
import hashlib
import json
import os
import subprocess
import uuid


def prepare(app, *, execution=False, routing=None):
    deployment, primary, alternate = [str(uuid.uuid4()) for _ in range(3)]
    root = app.root / "engineering-authority"
    root.mkdir(mode=0o700)

    def private(name, obj):
        value = root / name
        with value.open("xb") as stream:
            os.fchmod(stream.fileno(), 0o600)
            stream.write(json.dumps(obj).encode("utf-8"))
        return value, hashlib.sha256(value.read_bytes()).hexdigest()

    catalog = json.loads((app.root / "engineering.json").read_bytes()) if routing is None else routing[0]
    if execution:
        # Use an exact v2 source verifier over two actual source paths in this fixture.
        # Only the alternate generation selects the smaller parallel-author partition.
        second_source = "src/bounds.py"
        (app.working / second_source).write_text("LOWER_BOUND = 0\n")
        app.git("-C", str(app.working), "add", second_source)
        app.git("-C", str(app.working), "-c", "user.name=fixture", "-c", "user.email=fixture@example.invalid",
                "commit", "-qm", "execution profile source")
        bare = root / "execution-source.git"
        app.git("clone", "--bare", "--no-local", str(app.working), str(bare))
        paths = [app.source_path, second_source]
        for field in ("jsonCheckPath", "jsonCheckProperty", "jsonCheckExpected"):
            catalog.pop(field, None)
        catalog.update(version=2, bareRepository=str(bare),
            baseRevision=app.git("--git-dir", str(bare), "rev-parse", "HEAD"),
            readPaths=paths, writablePaths=paths, checks=["source-sha256"],
            expectedSourceSha256={path:hashlib.sha256((app.working / path).read_bytes()).hexdigest()
                                  for path in paths})
    variant = routing[1] if routing is not None else {
        **catalog, **({"parallelAuthorPaths": [app.source_path]} if execution else {"profile": "subscription-first"})}
    default, first = private(uuid.UUID(primary).hex+".json", catalog)
    _, second = private(uuid.UUID(alternate).hex+".json", variant)
    generations = [dict(id=primary, revision=first), dict(id=alternate, revision=second)]
    substituted = None
    if routing is not None:
        substituted = str(uuid.uuid4())
        _, inadmissible = private(uuid.UUID(substituted).hex+".json", routing[2])
        generations.append(dict(id=substituted, revision=inadmissible))
    inventory, revision = private("inventory.json", dict(version=1, deployment=deployment, default=primary,
        generations=generations))
    operations = (["installation.routing.read", "installation.routing.manage"] if routing is not None else
                  ["installation.execution.read", "installation.execution.manage"] if execution else
                  ["installation.engineering." + action for action in ("read", "stage", "activate", "rollback")])
    grants, grant_revision = private("grants.json", dict(version=1,deployment=deployment,grants=[
        dict(principal=app.owner,operation=operation) for operation in operations]))
    operator = [app.tools["dotnet"], str(app.root/"worker/Orchestrix.Worker.dll"), "installation-grants",
                "activate",str(grants),deployment,"uninitialized",grant_revision]
    activation = subprocess.run(operator, stdin=subprocess.DEVNULL,capture_output=True,timeout=20)
    app.assertEqual(0,activation.returncode,"Unable to activate synthetic engineering administration")
    uuid.UUID(activation.stdout.decode("ascii").strip())
    env = {"ORCHESTRIX_MANAGEMENT_"+k:v for k,v in dict(GOVERNANCE_DEPLOYMENT_ID=deployment,INSTALLATION_GRANTS_FILE=str(grants),
        ADMISSION="disabled",DISPATCH="disabled",PUBLICATION="disabled",ENGINEERING_FILE=str(default),ENGINEERING_GENERATIONS_FILE=str(inventory),ENGINEERING_GENERATIONS_SHA256=revision).items()}
    material = dict(deployment=deployment,primary=primary,alternate=alternate,primaryRevision=first,
                    alternateRevision=second,inventory=revision)
    if substituted is not None:
        material["substituted"] = substituted
    return env, material


def exercise(app):
    app.portal_scopes += " platform:engineering:read platform:engineering:stage platform:engineering:activate platform:engineering:rollback"
    app.generation_environment, data = prepare(app)
    app.generation_material = data
    identity_path = app.root/"identity.json"
    ordinary_enrollment = identity_path.read_bytes()
    def browser(name):
        identity_path.write_bytes(ordinary_enrollment)
        return app.browser_journey(name,"auth0")
    stage = browser("engineering-stage")
    app.assertEqual((app.owner,data["alternate"],data["alternateRevision"],1),(stage["actor"],stage["generation"],stage["revision"],stage["version"]))
    def cli(*args): return app.cli("platform","engineering",*args)
    def inspect(): return cli("generations")
    initial = inspect()
    app.assertEqual((stage,data["primary"],0),(initial["latest"],initial["runningGeneration"],initial["loadedVersion"]))
    action = str(uuid.uuid4())
    accepted = cli("activate",action,"1",data["inventory"],"1")
    app.assertEqual(accepted,cli("activate",action,"1",data["inventory"],"1"))
    app.assertEqual((2,app.owner,action,stage["generation"]),(accepted["version"],accepted["actor"],accepted["operation"],accepted["generation"]))
    app.assertEqual(data["primary"],inspect()["runningGeneration"])
    command = dict(version=1,operation=str(uuid.uuid4()),expectedInventory=data["inventory"],expectedVersion=1,sourceVersion=1,generation=None)
    app.assertIn(app.api("POST","/api/v1/platform/engineering/activate",command,subject="outsider")[0],(403,404))
    app.assertEqual(409,app.api("POST","/api/v1/platform/engineering/activate",command)[0])
    app.stop()
    loaded = browser("engineering-loaded")
    app.assertEqual((2,data["alternate"],accepted),(loaded["loadedVersion"],loaded["runningGeneration"],loaded["selected"]))
    rollback = cli("rollback",str(uuid.uuid4()),"2",data["inventory"],"0")
    app.assertEqual((3,0,data["primary"],data["primaryRevision"]),(rollback["version"],rollback["sourceVersion"],rollback["generation"],rollback["revision"]))
    app.assertEqual(data["alternate"],inspect()["runningGeneration"])
    app.stop()
    restored = browser("engineering-restored")
    app.assertEqual((3,data["primary"],rollback),(restored["loadedVersion"],restored["runningGeneration"],restored["selected"]))
    rows = app.sql("orchestrix_test", f"""SELECT version,operation_id,actor_id,source_version,generation_id
        FROM orchestration.engineering_generation WHERE deployment_id='{data['deployment']}' ORDER BY version""").stdout.strip().splitlines()
    app.assertEqual([f"{e['version']}|{e['operation']}|{app.owner}|{e['sourceVersion']}|{e['generation']}"
                     for e in (stage,accepted,rollback)],rows)
