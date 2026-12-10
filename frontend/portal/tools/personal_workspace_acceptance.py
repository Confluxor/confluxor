"""Fresh, empty disposable installation. The real Worker serves assets, identity, API and membership."""
import base64
import hashlib
import json
import os
from http.cookies import SimpleCookie
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from contextlib import closing
from pathlib import Path
import secrets
import shutil
import socket
import ssl
import subprocess
import threading
import time
import uuid
from urllib.parse import parse_qs, urlencode, urlsplit

PORTAL = Path(__file__).resolve().parents[1]
ROOT = PORTAL.parents[1]
OWNER_CLIENT = "personal-fixture-owner"
OWNER_RESOURCE = "urn:orchestrix:personal-fixture-owner"
CONTEXT = "urn:orchestrix:fixture:recent-owner"
OWNER_SCOPE = "installation:bootstrap"


def private_json(path, value):
    with path.open("xb") as stream:
        os.fchmod(stream.fileno(), 0o600)
        stream.write(json.dumps(value).encode())
    return str(path)


def prepare(cls):
    cls.create_database("orchestrix_test", "orchestrix_test_owner", "orchestrix_test_migrator", "orchestrix_test")
    for name, project in (("worker", "src/Orchestrix.Worker/Orchestrix.Worker.csproj"),
                          ("cli", "tools/OrchestrixCli/OrchestrixCli.csproj"),
                          ("db", "tools/OrchestrixHost/DatabaseOperations.cs")):
        # The .NET file-based publisher rejects the MSBuild-only worker-count switch.
        workers = [] if project.endswith(".cs") else ["-m:1"]
        cls.command("dotnet", "publish", str(ROOT / project), "-c", "Release", "--no-self-contained", "--disable-build-servers",
                    *workers, "-p:NuGetAudit=true", "-p:NuGetAuditMode=all", "-o", str(cls.root / name))
    config = json.loads((ROOT / "docs/deployment/examples/portable-postgresql-test.json").read_bytes())
    for connection in config["database"]["connections"]:
        connection["port"] = cls.port
    path = private_json(cls.root / "db-config.json", config)
    cls.command("dotnet", str(cls.root / "db/DatabaseOperations.dll"), "migrate", path, "apply",
                "--environment", "test", "--allow-migration", env={**cls.env, "ORCHESTRIX_SECRET_TEST_MIGRATION": cls.password})
    cls.owner, cls.outsider = (str(uuid.uuid4()) for _ in range(2))
    # Stock test storage requires an explicit rehearsal catalog. Keep its source local
    # and leave the database without a workspace, enrolled source, or runnable job.
    git_executable = shutil.which("git")
    if git_executable is None:
        raise RuntimeError("The offline rehearsal catalog requires Git.")
    cls.git_env = {"HOME":str(cls.root),"PATH":os.defpath,"GIT_CONFIG_NOSYSTEM":"1","GIT_CONFIG_GLOBAL":os.devnull}
    working, bare, output = (cls.root / name for name in ("fresh-source", "fresh-source.git", "fresh-output"))
    cls.git("init", "-q", "-b", "main", str(working))
    cls.git("-C", str(working), "-c", "user.name=fixture", "-c", "user.email=fixture@example.invalid",
            "commit", "--allow-empty", "-qm", "empty rehearsal")
    cls.git("clone", "--bare", "--no-local", str(working), str(bare))
    output.mkdir(mode=0o700)
    catalog = json.loads((ROOT / "deploy/engineering/catalog.example.json").read_text())
    for field in ("jsonCheckPath", "jsonCheckProperty", "jsonCheckExpected"):
        catalog.pop(field)
    catalog.update(workspace=str(uuid.uuid4()), connection=str(uuid.uuid4()), bareRepository=str(bare),
                   gitExecutable=git_executable, baseRevision=cls.git("--git-dir", str(bare), "rev-parse", "HEAD"),
                   outputDirectory=str(output), checks=[], writablePaths=[])
    cls.engineering_catalog = private_json(cls.root / "engineering.json", catalog)
    cls.tls_cert, cls.tls_key, cls.signer = (cls.root / name for name in ("tls.pem", "tls.key", "issuer.key"))
    cls.openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1", "-subj", "/CN=127.0.0.1",
                "-addext", "subjectAltName=IP:127.0.0.1", "-keyout", str(cls.tls_key), "-out", str(cls.tls_cert))
    cls.tls_key.chmod(0o600)
    cls.openssl("genpkey", "-algorithm", "RSA", "-pkeyopt", "rsa_keygen_bits:2048", "-out", str(cls.signer))
    cls.tls = ssl.create_default_context(cafile=str(cls.tls_cert))
    (cls.root / "state").mkdir(mode=0o700)
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        cls.web_port = listener.getsockname()[1]


def exercise(app, installed, startup_unavailable, managed=False):
    if managed:
        app.portal_scopes += " platform:configuration:read platform:configuration:stage platform:configuration:activate platform:configuration:rollback"
    database = "orchestrix_test"
    tables = "SELECT (SELECT count(*) FROM orchestration.personal_workspace), (SELECT count(*) FROM orchestration.workspace_membership_events)"
    app.assertEqual("0|0", app.sql(database, tables).stdout.strip())
    app_origin = f"https://127.0.0.1:{app.web_port}"
    callback = app_origin + "/console/callback"
    codes = {}
    lock = threading.Lock()

    def owner_token(subject, **changes):
        now = int(time.time())
        claims = dict(aud=OWNER_RESOURCE, client_id=OWNER_CLIENT, scope=OWNER_SCOPE, acr=CONTEXT, auth_time=now-2, iat=now-1)
        return app.signed(subject, issuer=issuer, overrides={**claims, **changes})

    class Issuer(BaseHTTPRequestHandler):
        def log_message(self, *_parts):
            pass

        def reply(self, status, value=None, location=None):
            body = json.dumps(value).encode() if value is not None else b""
            self.send_response(status)
            if self.headers.get("Origin") == app_origin:
                self.send_header("Access-Control-Allow-Origin", app_origin)
                self.send_header("Vary", "Origin")
            if location:
                self.send_header("Location", location)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            self.wfile.write(body)

        def do_GET(self):
            route = urlsplit(self.path)
            if route.path == "/issuer/metadata":
                return self.reply(200, dict(issuer=issuer, authorization_endpoint=issuer+"/authorize", token_endpoint=issuer+"/token",
                                            code_challenge_methods_supported=["S256"]))
            if route.path != "/issuer/authorize":
                return self.reply(404)
            cookies = SimpleCookie(self.headers.get("Cookie", ""))
            cookie = cookies.get("v061-fixture-user")
            if not cookie or cookie.value not in ("owner", "outsider"):
                return self.reply(403)
            qs = parse_qs(route.query)
            elevated = qs.get("client_id") == [OWNER_CLIENT]
            fields = dict(client_id=OWNER_CLIENT if elevated else "fixture-cli", response_type="code", redirect_uri=callback,
                          code_challenge_method="S256", scope=OWNER_SCOPE if elevated else app.portal_scopes,
                          resource=OWNER_RESOURCE if elevated else installed.RESOURCE)
            if elevated:
                fields.update(prompt="login", max_age="0", acr_values=CONTEXT)
            if any(qs.get(name) != [value] for name, value in fields.items()) or any(
                    len(qs.get(key, [])) != 1 or len(qs[key][0]) != 43 for key in ("state", "code_challenge")):
                return self.reply(400)
            code = secrets.token_urlsafe(24)
            with lock:
                codes[code] = (fields["client_id"], cookie.value, qs["code_challenge"][0])
            return self.reply(302, location=callback+"?"+urlencode(dict(code=code, state=qs["state"][0])))

        def do_POST(self):
            if self.path != "/issuer/token":
                return self.reply(404)
            size = int(self.headers.get("Content-Length", 0))
            if not 0 < size <= 8192:
                return self.reply(400)
            fields = parse_qs(self.rfile.read(size).decode())
            with lock:
                grant = codes.pop(fields.get("code", [""])[0], None)
            if grant is None:
                return self.reply(400)
            client, subject, challenge = grant
            verifier = fields.get("code_verifier", [""])[0]
            if fields.get("grant_type") != ["authorization_code"] or fields.get("client_id") != [client] or fields.get("redirect_uri") != [callback] or installed.b64(hashlib.sha256(verifier.encode()).digest()) != challenge:
                return self.reply(400)
            token = owner_token(subject) if client == OWNER_CLIENT else app.signed(subject, issuer=issuer)
            self.reply(200, dict(token_type="Bearer", access_token=token, expires_in=240,
                                 scope=OWNER_SCOPE if client == OWNER_CLIENT else app.portal_scopes))

    def api(method, path, token=None, payload=None):
        with closing(installed.http.client.HTTPSConnection("127.0.0.1", app.web_port, context=app.tls, timeout=6)) as conn:
            headers = {"Authorization": "Bearer " + token} if token else {}
            headers.update({"Content-Type": "application/json"} if payload is not None else {})
            conn.request(method, path, headers=headers, body=None if payload is None else json.dumps(payload).encode())
            result = conn.getresponse()
            body = result.read(131073)
            app.assertLess(len(body),131073)
            return result.status, json.loads(body) if body else None

    def cli(token, *parts):
        command = [app.tools["dotnet"], str(app.root/"cli/OrchestrixCli.dll"), "--loopback-ca", str(app.tls_cert),
                   "--origin", app_origin, "--token-stdin", "--json", *parts]
        result = subprocess.run(command, input=token+"\n", text=True, capture_output=True, timeout=15, cwd=app.root,
                                env={"HOME":str(app.root), "PATH":os.defpath})
        app.assertEqual(0, result.returncode, "Private headless client refused the authorized operation")
        return json.loads(result.stdout)["data"]

    with ThreadingHTTPServer(("127.0.0.1", 0), Issuer) as bridge:
        tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        tls.load_cert_chain(str(app.tls_cert), str(app.tls_key))
        bridge.socket = tls.wrap_socket(bridge.socket, server_side=True)
        issuer = f"https://127.0.0.1:{bridge.server_port}/issuer"
        registration = dict(issuer=issuer, discovery=issuer + "/metadata", authorizationEndpoint=issuer + "/authorize",
                            tokenEndpoint=issuer + "/token", redirectUri=callback, resourceParameter="resource")
        public_key = app.openssl("pkey", "-pubout", "-in", str(app.signer)).decode()
        manifest = dict(Resource=installed.RESOURCE, MaximumLifetimeSeconds=600, Transport="Classical", Signature="Classical",
                        Issuers=[dict(Issuer=issuer, Keys=[dict(Id="local", PublicKeyPem=public_key)], Provider="auth0",
                                      Clients=["fixture-cli", OWNER_CLIENT])],
                        Links=[dict(Issuer=issuer, Subject=name, PrincipalId=principal, Kind="User")
                               for name, principal in (("owner",app.owner),("outsider",app.outsider))],
                        RevocationFile=private_json(app.root/"revocations.json",dict(Version=1,Issuers=[],Keys=[],Principals=[])),
                        Owner=dict(Principal=app.owner, Issuer=issuer, Client=OWNER_CLIENT, Resource=OWNER_RESOURCE,
                                   AuthenticationContext=CONTEXT, MaximumAgeSeconds=60))
        settings = dict(CREDENTIAL_BACKEND="environment",READ_TOKEN=secrets.token_hex(32),SUBMIT_TOKEN=secrets.token_hex(32),
                        IDENTITY_FILE=private_json(app.root/"identity.json", manifest), ENGINEERING_FILE=app.engineering_catalog,
                        CLARIFICATION_DB="portable-test-loopback",DB_HOST="127.0.0.1",DB_PORT=str(app.port),DB_PASSWORD=app.password,
                        PORT=str(app.web_port),WORKSPACES="enabled",PORTAL="operations",CERT_PEM=str(app.tls_cert),
                        KEY_PEM=str(app.tls_key),STATE_DIR=str(app.root/"state"),PUBLICATION="disabled",
                        CONSOLE_ASSETS=str(PORTAL/"dist"),
                        CONSOLE_REGISTRATION=private_json(app.root/"registration.json", dict(registration, clientId="fixture-cli", resource=installed.RESOURCE, scope=app.portal_scopes)),
                        CONSOLE_OWNER_REGISTRATION=private_json(app.root/"owner.json", dict(registration, clientId=OWNER_CLIENT, resource=OWNER_RESOURCE, scope=OWNER_SCOPE)))
        if managed:
            deployment = str(uuid.uuid4())
            grants = private_json(app.root/"installation-grants.json",dict(version=1,deployment=deployment,grants=[
                dict(principal=app.owner,operation="installation.configuration."+action) for action in ("read","stage","activate","rollback")]))
            settings.update(STOP_POLICY_OWNER="managed",GOVERNANCE_DEPLOYMENT_ID=deployment,INSTALLATION_GRANTS_FILE=grants)
        env = {"HOME":str(app.root), "PATH":os.defpath,"DOTNET_CLI_TELEMETRY_OPTOUT":"1",
               **{"ORCHESTRIX_MANAGEMENT_"+key:value for key,value in settings.items()}}
        activation = subprocess.run([app.tools["dotnet"],str(app.root/"worker/Orchestrix.Worker.dll"),
                                     "owner-revocations","activate",settings["IDENTITY_FILE"],"uninitialized",
                                     hashlib.sha256(Path(manifest["RevocationFile"]).read_bytes()).hexdigest()],
                                    cwd=app.root,env=env,stdin=subprocess.DEVNULL,capture_output=True,timeout=15)
        app.assertEqual(0,activation.returncode,"Fresh owner revocations were not activated")
        if managed:
            pin = subprocess.run([app.tools["dotnet"],str(app.root/"worker/Orchestrix.Worker.dll"),"installation-grants",
                                  "activate",grants,deployment,"uninitialized",hashlib.sha256(Path(grants).read_bytes()).hexdigest()],
                                  cwd=app.root,env=env,stdin=subprocess.DEVNULL,capture_output=True,timeout=15)
            app.assertEqual(0,pin.returncode,"Synthetic installation grant activation failed")
            uuid.UUID(pin.stdout.decode().strip())

        def start_worker():
            app.worker_log = (app.root/"worker.log").open("ab")
            app.addCleanup(app.worker_log.close)
            app.worker = subprocess.Popen([app.tools["dotnet"],str(app.root/"worker/Orchestrix.Worker.dll"),"manage"],
                                          cwd=app.root,env=env,stdin=subprocess.DEVNULL,stdout=app.worker_log,stderr=subprocess.STDOUT)
            app.owned_workers.append(app.worker)
            app.addCleanup(app.stop)
            for _ in range(160):
                app.assertIsNone(app.worker.poll(), "The fresh Worker exited before readiness")
                try:
                    if api("GET","/health/ready")[0] == 200:
                        break
                except (OSError,installed.http.client.HTTPException):
                    pass
                time.sleep(.1)
            else:
                app.fail("Fresh Worker did not become ready")
        start_worker()
        if managed:
            thread = threading.Thread(target=bridge.serve_forever,daemon=True)
            thread.start()
            try:
                managed_lifecycle(app,issuer,app_origin,deployment,api,cli,start_worker,startup_unavailable)
            finally:
                bridge.shutdown()
                thread.join(timeout=10)
            return
        status = "/api/v1/bootstrap/status"
        claim = "/api/v1/bootstrap/personal-workspace"
        ordinary = app.signed("owner",issuer=issuer)
        command = dict(operation=str(uuid.uuid4()), expectedRevision=0, displayName="Synthetic personal workspace", expectedOwner=app.owner)
        for token in [None, ordinary, owner_token("outsider"), owner_token("owner",auth_time=int(time.time())-90),
                      owner_token("owner",scope="identity:read"), owner_token("owner",acr="other")]:
            app.assertEqual(404,api("GET",status,token)[0])
            app.assertEqual(404,api("POST",claim,token,command)[0])
        app.assertEqual(404,api("POST",claim,owner_token("owner"),dict(command,expectedOwner=app.outsider))[0])
        app.assertEqual("0|0", app.sql(database,tables).stdout.strip())
        app.assertEqual((200,dict(owner=app.owner,state="unclaimed",revision=0)),api("GET",status,owner_token("owner")))
        thread = threading.Thread(target=bridge.serve_forever,daemon=True)
        thread.start()
        try:
            key = app.openssl("x509","-in",str(app.tls_cert),"-pubkey","-noout")
            spki = app.openssl("pkey","-pubin","-outform","DER",data=key)
            result = subprocess.run(["node",str(PORTAL/"tools/baseline-journey.mjs")],
                                    input=json.dumps(dict(origin=app_origin,journey="bootstrap",spki=base64.b64encode(hashlib.sha256(spki).digest()).decode())),
                                    text=True,capture_output=True,timeout=220)
            if result.returncode == 75 and "V061_BROWSER_STARTUP_BLOCKED" in result.stderr:
                raise startup_unavailable("Chromium startup failed.")
            app.assertEqual(0,result.returncode,"Fresh personal installation browser journey failed")
            report = json.loads(result.stdout)
        finally:
            bridge.shutdown()
            thread.join(timeout=10)
        workspace = str(uuid.UUID(report["workspace"]))
        receipt = str(uuid.UUID(report["receipt"]))
        app.assertEqual("1|1",app.sql(database,tables).stdout.strip())
        row = app.sql(database, "SELECT operation_id,workspace_id,owner_id,owner_membership_revision,receipt_id,display_name FROM orchestration.personal_workspace").stdout.strip().split("|")
        app.assertEqual([workspace,app.owner,"1",receipt,command["displayName"]],row[1:])
        replay = dict(command,operation=str(uuid.UUID(row[0])))
        expected = dict(owner=app.owner,state="claimed",revision=1,workspace=workspace,receipt=receipt)
        app.assertEqual((200,expected),api("POST",claim,owner_token("owner"),replay))
        app.assertEqual(409,api("POST",claim,owner_token("owner"),command)[0])
        app.assertEqual(409,api("POST",claim,owner_token("owner"),dict(replay,displayName="Different"))[0])
        expected_status = dict(owner=app.owner,state="claimed",revision=1,personalWorkspace=workspace,readinessReceipt=receipt)
        app.assertEqual((200,expected_status),api("GET",status,owner_token("owner")))
        app.assertEqual(expected_status, cli(owner_token("owner"),"bootstrap","status"))
        app.assertEqual(expected, cli(owner_token("owner"),"bootstrap","personal-workspace",row[0],app.owner,command["displayName"]))
        directory = cli(ordinary,"workspace","list")
        app.assertEqual(workspace,directory["defaultPersonalWorkspace"])
        entries = directory["entries"]
        app.assertEqual([workspace],[entry["id"] for entry in entries])
        app.assertEqual(command["displayName"],entries[0]["displayName"])
        app.assertEqual((200,dict(workspace=workspace,revision=1,ownership="bootstrap",displayName=command["displayName"])),
                        api("GET","/api/v1/workspaces/"+workspace+"/settings",ordinary))
        app.assertEqual(404,api("GET","/api/v1/workspaces/"+workspace+"/settings",app.signed("outsider",issuer=issuer))[0])
        app.assertEqual(("active",1),(entries[0]["relation"],entries[0]["membershipRevision"]))
        app.assertEqual([],cli(app.signed("outsider",issuer=issuer),"workspace","list")["entries"])
        app.assertEqual("1|1",app.sql(database,tables).stdout.strip())

def managed_lifecycle(app, issuer, origin, deployment, api, cli, start_worker, startup_unavailable):
    endpoint = "/api/v1/platform/configuration/"
    database = "orchestrix_test"
    token = lambda: app.signed("owner",issuer=issuer)
    key = app.openssl("x509","-in",str(app.tls_cert),"-pubkey","-noout")
    der = app.openssl("pkey","-pubin","-outform","DER",data=key)
    spki = base64.b64encode(hashlib.sha256(der).digest()).decode()

    def browser(journey):
        result = subprocess.run(["node",str(PORTAL/"tools/baseline-journey.mjs")],input=json.dumps(
            dict(origin=origin,spki=spki,journey=journey)),text=True,capture_output=True,timeout=150)
        if result.returncode == 75 and "V061_BROWSER_STARTUP_BLOCKED" in result.stderr:
            raise startup_unavailable("Chromium startup unavailable")
        app.assertEqual(0,result.returncode,"Managed lifecycle browser journey failed")
        return json.loads(result.stdout)

    initial = cli(token(),"platform","lifecycle")
    base = initial["baseRevision"]
    app.assertEqual(("managed",0,0,base,None,None),tuple(initial[k] for k in ("owner","version","loadedVersion","runningRevision","selected","latest")))
    outsider = app.signed("outsider",issuer=issuer)
    app.assertIn(api("GET",endpoint+"lifecycle",outsider)[0],(403,404))
    staged = browser("managed-stage")
    app.assertEqual((app.owner,1,0,"stage",False),(staged["actor"],staged["version"],staged["sourceVersion"],staged["action"],staged["value"]["admissionEnabled"]))
    app.assertEqual(staged,cli(token(),"platform","lifecycle")["latest"])
    operation = str(uuid.uuid4())
    args = ["platform","activate",operation,"1",base,"1"]
    activated = cli(token(),*args)
    app.assertEqual((2,app.owner,1,staged["value"]),(activated["version"],activated["actor"],activated["sourceVersion"],activated["value"]))
    app.assertEqual(activated,cli(token(),*args))
    stale = dict(version=1,operation=str(uuid.uuid4()),expectedVersion=1,expectedBase=base,sourceVersion=1,proposed=None)
    app.assertIn(api("POST",endpoint+"activate",outsider,stale)[0],(403,404))
    app.assertEqual(409,api("POST",endpoint+"activate",token(),stale)[0])
    prior = cli(token(),"platform","lifecycle")
    app.assertEqual((0,base,activated),(prior["loadedVersion"],prior["runningRevision"],prior["selected"]))
    app.stop()
    start_worker()
    loaded = browser("managed-loaded")
    app.assertEqual((2,staged["value"]["revision"],activated),(loaded["loadedVersion"],loaded["runningRevision"],loaded["selected"]))
    pending = cli(token(),"platform","rollback",str(uuid.uuid4()),"2",base,"0")
    app.assertEqual(("rollback",0,3,base),(pending["action"],pending["sourceVersion"],pending["version"],pending["value"]["revision"]))
    app.assertEqual(2,cli(token(),"platform","lifecycle")["loadedVersion"])
    app.stop()
    start_worker()
    restored = cli(token(),"platform","lifecycle")
    app.assertEqual((3,base,pending),(restored["loadedVersion"],restored["runningRevision"],restored["selected"]))
    rows = app.sql(database,f"SELECT version,operation_id,actor_id,source_version,admission_enabled FROM orchestration.installation_stop_policy WHERE deployment_id='{deployment}' ORDER BY version").stdout.strip().splitlines()
    app.assertEqual([f"{v['version']}|{v['operation']}|{app.owner}|{v['sourceVersion']}|{flag}"
                     for v,flag in ((staged,'f'),(activated,'f'),(pending,'t'))],rows)
