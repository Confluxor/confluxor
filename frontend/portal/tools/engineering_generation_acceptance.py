"""Cross-client selection through the stock Worker and isolated synthetic catalog."""
import hashlib
import json
import os
import subprocess
import uuid


def prepare(app, *, execution=False):
    deployment, primary, alternate = [str(uuid.uuid4()) for _ in range(3)]
    root = app.root / "engineering-authority"
    root.mkdir(mode=0o700)

    def private(name, obj):
        value = root / name
        with value.open("xb") as stream:
            os.fchmod(stream.fileno(), 0o600)
            stream.write(json.dumps(obj).encode("utf-8"))
        return value, hashlib.sha256(value.read_bytes()).hexdigest()

    catalog = json.loads((app.root / "engineering.json").read_bytes())
    catalog["version"] = 2
    if execution:
        catalog["readPaths"] = [*catalog["readPaths"], app.source_path]
        catalog["writablePaths"] = [*catalog["writablePaths"], app.source_path]
    variant = {**catalog, **({"parallelAuthorPaths": [app.source_path]} if execution else {"profile": "subscription-first"})}
    default, first = private(uuid.UUID(primary).hex+".json", catalog)
    _, second = private(uuid.UUID(alternate).hex+".json", variant)
    inventory, revision = private("inventory.json", dict(version=1,deployment=deployment,default=primary,
        generations=[dict(id=primary,revision=first),dict(id=alternate,revision=second)]))
    operations = (["installation.execution.read", "installation.execution.manage"] if execution else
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
    return env, dict(deployment=deployment,primary=primary,alternate=alternate,primaryRevision=first,alternateRevision=second,inventory=revision)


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
