"""Start the published worker with durable prerequisites and a previously unseen synthetic task."""
import base64
import datetime
import http.client
import importlib.util
import json
import os
from pathlib import Path
import re
import secrets
import shlex
import shutil
import signal
import socket
import ssl
import subprocess
import time
import unittest
import uuid

ROOT = Path(__file__).resolve().parents[3]
HELPER = ROOT / "tests/independent/persistence/test_t05_postgresql.py"
spec = importlib.util.spec_from_file_location("v02_installed_db_fixture", HELPER)
helpers = importlib.util.module_from_spec(spec)
spec.loader.exec_module(helpers)
ISSUER = "https://issuer.fixture.invalid/"
RESOURCE = "https://api.fixture.invalid"
SCOPES = "workspace:read workflow:run workflow:review workflow:approve-publication question:read question:answer"


def random_id():
    return str(uuid.uuid4())


def b64(value):
    return base64.urlsafe_b64encode(value).rstrip(b"=").decode()


class InstalledEngineeringWorker(helpers.DisposablePostgreSqlFixture, unittest.TestCase):
    comparison_failure = staticmethod(helpers.diag.FixtureComparisonFailure)
    graph_comparison_failure = staticmethod(helpers.diag.graph_comparison_failure)
    log_directory = "v02/engineering-postgresql"

    @classmethod
    def prepare_databases(cls):
        cls.create_database("orchestrix_test","orchestrix_test_owner","orchestrix_test_migrator","orchestrix_test")
        cls.workspace,cls.owner,cls.admin,cls.source,cls.outsider = [random_id() for _ in range(5)]
        cls.title = "V02 unseen task " + secrets.token_hex(8)
        cls.expected = "stable-" + secrets.token_hex(5)
        cls.description = json.dumps({"path":"src/settings.json","property":"mode","value":cls.expected})
        cls.command("dotnet","build",str(ROOT/"tests/independent/engineering/Seed.csproj"),"--disable-build-servers","-m:1")
        cls.seed = ROOT/"tests/independent/engineering/bin/Debug/net10.0/Seed.dll"
        cls.seed_args = [str(cls.port),cls.workspace,cls.owner,cls.admin,cls.source]
        cls.function = "in_window_" + secrets.token_hex(5)
        cls.source_path = "src/ranges.py"
        cls.before = f"def {cls.function}(value, lower, upper):\n    return lower < value < upper\n"
        cls.after = f"def {cls.function}(value, lower, upper):\n    return lower <= value < upper\n"
        directive = {"operation":"include-lower-bound","path":cls.source_path,"function":cls.function}
        cls.task, cls.source_task = cls.command("dotnet",str(cls.seed),"initial",*cls.seed_args,cls.title,cls.description,
            "Include the lower endpoint in " + cls.function,json.dumps(directive),data=cls.password+"\n").stdout.strip().splitlines()
        uuid.UUID(cls.task)
        uuid.UUID(cls.source_task)
        cls.command("dotnet","publish",str(ROOT/"src/Confluxor.Worker/Confluxor.Worker.csproj"),"-c","Release",
                    "--no-self-contained","--disable-build-servers","-m:1","-p:NuGetAudit=true","-p:NuGetAuditMode=all",
                    "-o",str(cls.root/"worker"))
        cls.command("dotnet","publish",str(ROOT/"tools/ConfluxorCli/ConfluxorCli.csproj"),"-c","Release",
                    "--no-self-contained","--disable-build-servers","-m:1","-p:NuGetAudit=true","-p:NuGetAuditMode=all",
                    "-o",str(cls.root/"cli"))
        cls.working = cls.root/"work"
        cls.bare = cls.root/"source.git"
        cls.tls_cert = cls.root/"tls.pem"
        cls.tls_key = cls.root/"tls.key"
        cls.signer = cls.root/"issuer.key"
        # New disposable keys only. Never change a host trust store or use ambient Git credentials.
        cls.git_env = {"HOME":str(cls.root),"PATH":os.defpath,"GIT_CONFIG_NOSYSTEM":"1","GIT_CONFIG_GLOBAL":os.devnull}
        cls.git("init","-q","-b","main",str(cls.working))
        (cls.working/"src").mkdir()
        (cls.working/"src/settings.json").write_text('{"mode":"old","unrelated":true}\n')
        (cls.working/cls.source_path).write_text(cls.before)
        cls.context_path = "docs/intervals.md"
        (cls.working/"docs").mkdir()
        (cls.working/cls.context_path).write_text("Include the lower endpoint. The regression suite covers boundary values.")
        cls.git("-C",str(cls.working),"add","src/settings.json",cls.source_path,cls.context_path)
        cls.git("-C",str(cls.working),"-c","user.name=fixture","-c","user.email=fixture@example.invalid","commit","-qm","base")
        cls.git("clone","--bare","--no-local",str(cls.working),str(cls.bare))
        cls.base = cls.git("--git-dir",str(cls.bare),"rev-parse","refs/heads/main")
        cfg = json.loads((ROOT/"deploy/engineering/catalog.example.json").read_text())
        cls.output = cls.root/"outputs"
        cls.output.mkdir(mode=0o700)
        cfg.update(workspace=cls.workspace,connection=cls.source,bareRepository=str(cls.bare),
                   gitExecutable=shutil.which("git"),baseRevision=cls.base,outputDirectory=str(cls.output),
                   jsonCheckExpected=cls.expected, includePriorDraftEvidence=True, draftTarget={"repositoryId":"42","repository":"fixture/release",
                       "targetBranch":"main","reviewers":[cls.owner]})
        cfg["context"] = {"documentPaths":[cls.context_path], "maximumInputBytes":16384,
                          "recipients":["offline-rehearsal"]}
        cls.promotions = cls.root/"promoted-knowledge.json"
        cls.promotions.write_text(json.dumps({"version":1, "entries":[]}))
        cfg["context"]["approvedKnowledgeFile"] = str(cls.promotions)
        cls.base_catalog = dict(cfg)
        (cls.root/"engineering.json").write_text(json.dumps(cfg))
        cls.openssl("req","-x509","-newkey","rsa:2048","-nodes","-days","1","-subj","/CN=127.0.0.1",
                    "-addext","subjectAltName=IP:127.0.0.1","-keyout",str(cls.tls_key),"-out",str(cls.tls_cert))
        cls.tls_key.chmod(0o600)
        cls.openssl("genpkey","-algorithm","RSA","-pkeyopt","rsa_keygen_bits:2048","-out",str(cls.signer))
        public_key = cls.openssl("pkey","-pubout","-in",str(cls.signer)).decode()
        identity = {"Resource":RESOURCE,"MaximumLifetimeSeconds":600,"Transport":"Classical","Signature":"Classical",
                    "Issuers":[{"Issuer":ISSUER,"Keys":[{"Id":"local","PublicKeyPem":public_key}],
                               "Provider":"auth0","Clients":["fixture-cli"]}],
                    "Links":[{"Issuer":ISSUER,"Subject":label,"PrincipalId":guid,"Kind":"User"}
                             for label,guid in [("owner",cls.owner),("admin",cls.admin),("outsider",cls.outsider)]]}
        (cls.root/"identity.json").write_text(json.dumps(identity))
        (cls.root/"state").mkdir(mode=0o700)
        with socket.socket() as s:
            s.bind(("127.0.0.1",0))
            cls.web_port = s.getsockname()[1]
        cls.wrong_ca = cls.root/"other-ca.pem"
        cls.openssl("req","-x509","-newkey","rsa:2048","-nodes","-days","1","-subj","/CN=unrelated-fixture-ca",
                    "-keyout",str(cls.root/"other.key"),"-out",str(cls.wrong_ca))
        cls.tls = ssl.create_default_context(cafile=str(cls.tls_cert))
        cls.worker = None

    def test_qualified_provider_profiles(self):
        module = importlib.util.spec_from_file_location("qualified_runtime", Path(__file__).with_name("qualified_runtime.py"))
        fixture = importlib.util.module_from_spec(module)
        module.loader.exec_module(fixture)
        fixture.exercise(self)

    @classmethod
    def git(cls,*args):
        return subprocess.check_output([shutil.which("git"),*args],cwd=cls.root,env=cls.git_env,
                                       text=True,stderr=subprocess.PIPE).strip()

    @classmethod
    def openssl(cls,*args,data=None):
        return subprocess.run([shutil.which("openssl"),*args],cwd=cls.root,input=data,check=True,
                              stdout=subprocess.PIPE,stderr=subprocess.PIPE).stdout

    def jwt(self,subject):
        now = int(time.time())
        payload = {"iss":ISSUER,"aud":RESOURCE,"sub":subject,"scope":SCOPES + (" workspace:admin" if subject == "admin" else ""),"client_id":"fixture-cli",
                   "iat":now-2,"exp":now+240}
        body = ".".join(b64(json.dumps(o).encode()) for o in ({"alg":"RS256","typ":"at+jwt","kid":"local"},payload))
        return body+"."+b64(self.openssl("dgst","-sha256","-sign",str(self.signer),data=body.encode()))

    def start_worker(self,command_path=os.defpath,engineering_env=None):
        settings = dict(CREDENTIAL_BACKEND="environment",READ_TOKEN=secrets.token_hex(32),SUBMIT_TOKEN=secrets.token_hex(32),
                        ENGINEERING_FILE=str(self.root/"engineering.json"),IDENTITY_FILE=str(self.root/"identity.json"),
                        CLARIFICATION_DB="portable-test-loopback",DB_HOST="127.0.0.1",DB_PORT=str(self.port),
                        DB_PASSWORD=self.password,PORT=str(self.web_port),WORKSPACES="enabled",PORTAL="disabled",
                        CERT_PEM=str(self.tls_cert),KEY_PEM=str(self.tls_key),STATE_DIR=str(self.root/"state"),POLL_MS="250",
                        PUBLICATION="disabled",WORK_SOURCES=json.dumps([{"workspace":self.workspace,"connectionId":self.source,
                            "container":"team/release","kind":"synthetic","readers":[self.owner],"freshnessMinutes":60}]))
        env = {"HOME":str(self.root),"PATH":command_path,"DOTNET_CLI_TELEMETRY_OPTOUT":"1",
               **{"CONFLUXOR_MANAGEMENT_"+k:v for k,v in settings.items()}, **(engineering_env or {})}
        self.worker_log = (self.root/"worker.log").open("ab")
        self.addCleanup(self.worker_log.close)
        launch = {"outcome": "starting", "optionalTelemetry": "CONFLUXOR_MANAGEMENT_OBSERVABILITY_FILE" in env}
        self.worker_launches.append(launch)
        try:
            self.worker = subprocess.Popen([self.tools["dotnet"],str(self.root/"worker/Confluxor.Worker.dll"),"manage"],
                                           cwd=self.root,env=env,stdin=subprocess.DEVNULL,stdout=self.worker_log,
                                           stderr=subprocess.STDOUT)
            self.owned_workers.append(self.worker)
        except OSError:
            launch["outcome"] = "spawn-failed"
            self.startup_failures.append("worker-spawn-failed")
            raise
        self.addCleanup(self.stop)
        readiness_status = None
        for _ in range(160):
            if self.worker.poll() is not None:
                launch.update(outcome="early-exit", exitCode=self.worker.returncode)
                self.startup_failures.append("worker-exited-before-readiness")
                self.fail(f"stock worker exited before readiness: {self.worker.returncode}")
            try:
                readiness_status = self.api("GET","/health/ready",subject=None)[0]
                if readiness_status == 200:
                    launch["outcome"] = "ready"
                    return
            except (OSError,http.client.HTTPException):
                pass
            time.sleep(0.1)
        launch["outcome"] = "readiness-timeout"
        self.startup_failures.append("worker-readiness-timeout")
        raise self.http_failure("worker-readiness", 200, readiness_status)

    def stop(self):
        if self.worker is not None:
            self.worker.send_signal(signal.SIGTERM)
            try: self.worker.wait(timeout=25)
            except subprocess.TimeoutExpired:
                self.worker.kill()
                self.worker.wait(timeout=10)
                self.fail("worker failed graceful shutdown")
            finally:
                self.worker_log.close()
                self.worker = None

    def pause_before_candidate(self,run):
        # Once the author settles, hold the parent row through a separate uncommitted
        # transaction. This delays the parent acceptance, without writing a scheduler
        # row, changing the schema, or replacing any product component.
        key = 317028
        application = "v02-candidate-lock"
        query = ("SELECT j.dispatch_id::text || ':' || s.event_id::text FROM orchestration.scheduled_jobs j "
                 "JOIN accounting.settlement_events s ON j.job_id=s.job_id WHERE s.terminal_confirmed AND "
                 f"j.work_reference LIKE 'v02-stage:{uuid.UUID(run).hex}:%:author:%'")
        sql = f"""
DO $barrier$
DECLARE deadline timestamptz := clock_timestamp() + interval '30 seconds';
BEGIN
 WHILE NOT EXISTS ({query}) LOOP
   IF clock_timestamp()>deadline THEN RAISE EXCEPTION 'no author settlement'; END IF;
   PERFORM pg_sleep(0.002);
 END LOOP;
 PERFORM 1 FROM orchestration.scheduled_jobs WHERE job_id='{uuid.UUID(run)}' AND state=0 FOR UPDATE;
 IF NOT FOUND THEN RAISE EXCEPTION 'acceptance window missed'; END IF;
 PERFORM pg_advisory_xact_lock({key});
 PERFORM pg_sleep(90);
END; $barrier$;
"""
        holder = subprocess.Popen([self.tools["psql"],"-X","-qAt","-c",sql],
            env={**self.env,"PGDATABASE":"orchestrix_test","PGAPPNAME":application},
            stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
        def release():
            if holder.poll() is None:
                try:
                    self.sql("postgres",f"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE application_name='{application}';")
                    holder.wait(timeout=10)
                finally:
                    if holder.poll() is None:
                        holder.kill()
                        holder.wait(timeout=10)
        self.addCleanup(release)
        return key,release,query,holder

    def interrupt_candidate(self,run,key,release,query,holder):
        for _ in range(200):
            if holder.poll() is not None: self.fail("candidate acceptance window not reached")
            if self.sql("postgres",f"SELECT count(*) FROM pg_locks WHERE locktype='advisory' AND objid={key} AND granted").stdout.strip()=="1":
                break
            time.sleep(.05)
        else:
            self.fail("candidate did not reach the database barrier")
        durable = self.sql("orchestrix_test",query).stdout.strip()
        self.assertRegex(durable,r"^[a-f0-9-]{36}:[a-f0-9-]{36}$")
        # Wait for the reviewer as well; killing an unacknowledged provider invocation has
        # different valid semantics (unresolved exposure). Here both effects are known.
        review_query = query.replace(":author:%",":review:%")
        for _ in range(140):
            reviewed = self.sql("orchestrix_test",review_query).stdout.strip()
            if reviewed: break
            time.sleep(.05)
        else: self.fail("review failed to settle before candidate acceptance")
        self.assertRegex(reviewed,r"^[a-f0-9-]{36}:[a-f0-9-]{36}$")
        self.worker.kill()
        self.worker.wait(timeout=10)
        self.worker_log.close()
        self.worker = None
        release()
        self.start_worker()
        return [(query,durable),(review_query,reviewed)]

    def api(self,method,path,body=None,subject="owner",*,wait_for_publication=False):
        # Exact owner publication can require repeated PostgreSQL privilege checks before its draft effect.
        publish = method == "POST" and subject == "owner" and re.fullmatch(
            r"/api/v1/workspaces/[^/]+/backlog/[^/]+/runs/[^/]+/candidate/publication/(?!A{64}/)[A-F0-9]{64}/publish",
            path)
        conn = http.client.HTTPSConnection("127.0.0.1",self.web_port,context=self.tls,timeout=30 if wait_for_publication and publish else 6)
        try:
            headers = {"Authorization":"Bearer "+self.jwt(subject)} if subject else {}
            if body is not None: headers["Content-Type"]="application/json"
            conn.request(method,path,body=json.dumps(body).encode() if body is not None else None,headers=headers)
            response=conn.getresponse()
            raw=response.read(131073)
            self.assertLess(len(raw),131073)
            if method == "GET" and response.status == 409 and re.fullmatch(
                r"/api/v1/workspaces/[0-9a-f-]{36}/backlog/[0-9a-f-]{36}/runs/[0-9a-f-]{36}", path
            ):
                self.assertEqual(b"", raw, "A changed run projection must withhold every byte")
            return response.status,json.loads(raw) if raw else None
        finally:
            conn.close()

    def cli(self,*args,untrusted=False):
        cmd = [self.tools["dotnet"],str(self.root/"cli/confluxor.dll"),"--loopback-ca",str(self.wrong_ca if untrusted else self.tls_cert),"--origin",f"https://127.0.0.1:{self.web_port}",
               "--workspace",self.workspace,"--token-stdin","--json",*args]
        result = subprocess.run(cmd,input=self.jwt("owner")+"\n",text=True,capture_output=True,timeout=15,cwd=self.root,
                                env={"HOME":str(self.root),"PATH":os.defpath})
        if untrusted:
            self.assertNotEqual(0,result.returncode)
            return None
        self.assertEqual(0,result.returncode, "CLI could not read the authenticated workspace over private TLS")
        return json.loads(result.stdout)["data"]

    def state(self,run):
        return self.command("dotnet",str(self.seed),"inspect",*self.seed_args,run,data=self.password+"\n").stdout.strip()

    def test_work_source_pagination_and_revocation(self):
        # Import through the shipped API. The added synthetic connection owns no pre-seeded task.
        connection = random_id()
        container = "v03-work"
        original = {"workspace": self.workspace, "connectionId": self.source, "container": "team/release",
                    "kind": "synthetic", "readers": [self.owner], "freshnessMinutes": 60}
        source = dict(original, connectionId=connection, container=container)
        env = {"CONFLUXOR_MANAGEMENT_WORK_SOURCES": json.dumps([original, source])}
        catalog = dict(self.base_catalog, connection=connection, container=container)
        config = self.root / "engineering.json"
        prior = config.read_bytes()
        self.addCleanup(config.write_bytes, prior)
        config.write_text(json.dumps(catalog))
        self.start_worker(engineering_env=env)
        root = f"/api/v1/workspaces/{self.workspace}"
        route = f"{root}/work-sources/{connection}"
        query = "?container=" + container
        sync = route + "/sync" + query + "&reconcile=true"
        self.assertIn(self.api("POST", sync)[0], (401, 404))
        self.assertEqual((200, {"more": True, "unavailable": False}), self.api("POST", sync, subject="admin"))
        checkpoint = self.api("GET", route + query, subject="admin")[1]
        self.stop()
        self.start_worker(engineering_env=env)
        self.assertEqual(checkpoint, self.api("GET", route + query, subject="admin")[1])
        self.assertEqual((200, {"more": False, "unavailable": False}), self.api("POST", sync, subject="admin"))
        def imported(actor):
            status, tasks = self.api("GET", root + "/backlog", subject=actor)
            self.assertEqual(200, status)
            return [t for t in tasks if t["source"]["connection"] == connection]
        initial = imported("admin")
        self.assertEqual({"1", "2"}, {t["issue"]["id"] for t in initial})
        self.assertEqual([], imported("owner"))
        v = self.api("GET", route + query, subject="admin")[1]["version"]
        mapping = route + "/mapping" + query + "&account=synthetic-assignee"
        self.assertEqual(204, self.api("PUT", mapping + f"&verifiedPrincipal={self.owner}&version={v}", subject="admin")[0])
        owned = imported("owner")
        self.assertEqual(["1"], [t["issue"]["id"] for t in owned])
        task = owned[0]["id"]
        self.assertEqual(owned[0], self.cli("task", "show", task))
        for expected_more in (True, False):
            self.assertEqual(expected_more, self.api("POST", sync, subject="admin")[1]["more"])
        self.assertEqual({t["id"] for t in initial}, {t["id"] for t in imported("admin")})
        run = random_id()
        path = f"{root}/backlog/{task}/runs/{run}"
        self.assertEqual(202, self.api("POST", path + "?mode=Analyze")[0])
        self.assertIn("dispatches=0", self.state(run))
        v = self.api("GET", route + query, subject="admin")[1]["version"]
        self.assertEqual(204, self.api("PUT", mapping + f"&version={v}", subject="admin")[0])
        self.assertEqual([], imported("owner"))
        self.assertEqual(404, self.api("POST", path + "/continue")[0])
        self.assertEqual(404, self.api("GET", path + "/graph")[0])
        self.assertIn("dispatches=0", self.state(run))

    def test_installed_modes_recovery_and_authority(self):
        self.start_worker()
        root=f"/api/v1/workspaces/{self.workspace}"
        approval = None
        for mode,rule,decision in [("Analyze","acceptance","regression"),("Assist","engineer-direction","diagnosis"),
                                   ("Build","acceptance","reproduction"),("Analyze","acceptance","regression")]:
            run=random_id()
            path=f"{root}/backlog/{self.task}/runs/{run}"
            submitted=self.api("POST",path+"?mode="+mode)
            self.assertEqual(202,submitted[0],(mode,submitted))
            self.assertEqual("Deferred",submitted[1]["status"])
            q=next(q for q in self.api("GET",root+"/questions")[1] if q["run"]==run)
            self.assertIn("settlements=0",self.state(run))
            if mode=="Analyze" and approval is None:
                self.stop()
                self.start_worker()
                self.assertEqual(q,next(q for q in self.api("GET",root+"/questions")[1] if q["run"]==run))
            answer={"version":q["version"],"scope":q["scope"],"values":{rule:decision}}
            answer_path=f"/api/v1/runs/{run}/clarification/answer"
            self.assertEqual(404,self.api("POST",answer_path,answer,"outsider")[0])
            self.assertIn(self.api("POST",answer_path,dict(answer,version=q["version"]+3))[0],(404,409))
            boundary = self.pause_before_candidate(run) if mode=="Build" else None
            self.assertEqual(204,self.api("POST",answer_path,answer)[0])
            receipt = self.interrupt_candidate(run,*boundary) if boundary else None
            self.assertIn(self.api("POST",answer_path,answer)[0],(404,409))
            for _ in range(100):
                status,job=self.api("GET",path)
                if status == 409:
                    self.assertIsNone(job)
                    time.sleep(.1)
                    continue
                self.assertEqual(200,status)
                if job["state"]=="Completed": break
                if job["state"] in ("Failed","Interrupted","Cancelled"): self.fail(f"{mode} terminated: {job['state']}, {job['reason']}")
                time.sleep(.1)
            else:
                self.assertIsNotNone(job, "Run did not provide a stable, authorized terminal observation")
                rows=self.sql("orchestrix_test",f"SELECT state,reason,claims FROM orchestration.scheduled_jobs WHERE job_id='{run}' OR work_reference LIKE 'v02-stage:{uuid.UUID(run).hex}:%' ORDER BY enqueued_at").stdout.strip()
                self.fail(f"{mode} worker did not complete: {job['state']}, {job['reason']}, durable rows={rows}")
            durable = self.state(run)
            self.assertIn("terminal=1",durable)
            self.assertIn("dispatches="+("2" if mode=="Build" else "1"),durable)
            if mode=="Build":
                for query,before in receipt:
                    self.assertEqual(before,self.sql("orchestrix_test",query).stdout.strip())
                status,candidate=self.api("GET",path+"/candidate")
                self.assertEqual(200,status)
                self.assertEqual(self.base,candidate["baseRevisions"]["release"])
                self.assertEqual(["src/settings.json"],candidate["changedFiles"])
                self.assertNotEqual(candidate["authorDispatch"],candidate["reviewDispatch"])
                self.assertTrue(candidate["authorDispatch"] and candidate["reviewDispatch"])
                self.assertEqual(404,self.api("GET",path+"/candidate",subject="outsider")[0])
                status,review=self.api("GET",path+"/candidate/review")
                self.assertEqual(200,status)
                self.assertIn(self.expected,json.dumps(review))
                self.assertEqual(review,self.cli("candidate","show",self.task,run))
                publication=path+"/candidate/publication"
                code,manifest=self.api("GET",publication)
                self.assertEqual(200,code)
                digest=manifest["digest"]
                approval=digest
                self.assertEqual(64,len(digest))
                self.assertNotEqual(self.base,manifest["manifest"]["git"]["candidateCommit"])
                self.assertIn(self.api("POST",publication+"/"+digest+"/publish")[0],(409,503))
                self.assertIn(self.api("POST",publication+"/"+("A"*64)+"/approve")[0],(404,409,422))
                self.assertIn(self.api("POST",publication+"/"+digest+"/approve",subject="outsider")[0],(404,409,422))
                self.assertEqual(202,self.api("POST",publication+"/"+digest+"/approve")[0])
                self.promotions.write_text(json.dumps({"version":1, "entries":[{
                    "workspace":self.workspace, "repository":"release", "baseRevision":self.base,
                    "sourceTask":self.task, "targetTask":self.task, "targetRevision":manifest["manifest"]["taskRevision"],
                    "reader":self.owner, "recipient":"offline-rehearsal", "approvalDigest":digest,
                    "summary":"Regression evidence for the approved settings change.",
                    "expiresAt":(datetime.datetime.now(datetime.timezone.utc)+datetime.timedelta(hours=1)).isoformat()
                }]}))
                self.assertEqual(503,self.api("POST",publication+"/"+digest+"/publish",wait_for_publication=True)[0])
            else:
                status,output=self.api("GET",path+"/output")
                self.assertEqual(200,status)
                self.assertIn(self.title,json.dumps(output))
                self.assertIn(decision,json.dumps(output))
                self.assertEqual(output,self.cli("run","output",self.task,run))
                if approval is not None:
                    self.assertIn(approval,output["findings"][0])
                    status, graph = self.api("GET",path+"/graph")
                    self.assertEqual(200,status)
                    sources = graph["stages"][0]["context"]["sources"]
                    self.assertTrue(any(s["origin"]=="ReviewedExecution" and s["reviewReference"]==approval for s in sources))
                    self.promotions.write_text(json.dumps({"version":1, "entries":[]}))
                self.assertEqual(404,self.api("GET",path+"/output",subject="outsider")[0])
                self.assertEqual(404,self.api("GET",path+"/candidate")[0])
        cancelled=random_id()
        path=f"{root}/backlog/{self.task}/runs/{cancelled}"
        self.assertEqual(202,self.api("POST",path+"?mode=Analyze")[0])
        self.assertEqual(202,self.api("POST",path+"/cancel")[0])
        self.stop()
        self.start_worker()
        self.assertEqual("Cancelled",self.api("GET",path)[1]["state"])
        self.assertEqual(404,self.api("GET",path+"/output")[0])
        self.assertIn("dispatches=0",self.state(cancelled))
        self.cli("run","show",self.task,cancelled,untrusted=True)
        self.assertEqual(self.base,self.git("--git-dir",str(self.bare),"rev-parse","refs/heads/main"))

        self.stop()
        catalog = self.root/"engineering.json"
        settings = json.loads(catalog.read_text())
        settings["jsonCheckExpected"] = "unmet-independent-expectation"
        catalog.write_text(json.dumps(settings))
        self.start_worker()
        failed_run=random_id()
        path=f"{root}/backlog/{self.task}/runs/{failed_run}"
        self.assertEqual(202,self.api("POST",path+"?mode=Build")[0])
        question=next(q for q in self.api("GET",root+"/questions")[1] if q["run"]==failed_run)
        answer={"version":question["version"],"scope":question["scope"],"values":{"acceptance":"regression"}}
        self.assertEqual(204,self.api("POST",f"/api/v1/runs/{failed_run}/clarification/answer",answer)[0])
        for _ in range(150):
            status,job=self.api("GET",path)
            if status == 409:
                self.assertIsNone(job)
                time.sleep(.1)
                continue
            self.assertEqual(200,status)
            if job["state"]=="Failed": break
            time.sleep(.1)
        else:
            self.fail("Build verification did not expose a stable failed terminal state")
        self.assertEqual(("Failed","VerificationFailed"),(job["state"],job["reason"]))
        durable=self.state(failed_run)
        self.assertIn("failedVerification=1",durable)
        self.assertIn("dispatches=2",durable)
        for suffix in ("/candidate","/candidate/review","/candidate/publication"):
            self.assertEqual(404,self.api("GET",path+suffix)[0])

        self.stop()
        settings["profile"]="subscription-first"
        catalog.write_text(json.dumps(settings))
        sentinel=self.root/"unexpected-provider-acquisition"
        commands=self.root/"synthetic-commands"
        commands.mkdir(mode=0o700)
        shim=commands/"codex"
        shim.write_text("#!/bin/sh\n: > "+shlex.quote(str(sentinel))+"\nexit 1\n")
        shim.chmod(0o700)
        self.start_worker(str(commands)+os.pathsep+os.defpath)
        denied_run=random_id()
        path=f"{root}/backlog/{self.task}/runs/{denied_run}"
        status,denial=self.api("POST",path+"?mode=Analyze")
        self.assertEqual((422,"Denied","WorkUnavailable"),(status,denial["status"],denial["reason"]))
        self.assertEqual(404,self.api("GET",path)[0])
        self.assertEqual("0",self.sql("orchestrix_test",f"SELECT count(*) FROM orchestration.scheduled_jobs WHERE job_id='{denied_run}'").stdout.strip())
        self.assertFalse(sentinel.exists())

    def test_source_proposal_through_installed_worker(self):
        source_settings = dict(self.base_catalog, version=2, readPaths=[self.source_path],
            writablePaths=[self.source_path], checks=["python-range-cases"],
            pythonRangeCheck={"path":self.source_path, "function":self.function, "cases":[
                {"value":v, "lower":-2, "upper":4, "expected":-2 <= v < 4} for v in (-3,-2,0,3,4,5)]})
        for key in ("jsonCheckPath", "jsonCheckProperty", "jsonCheckExpected"):
            source_settings.pop(key)
        catalog = self.root / "engineering.json"
        saved = catalog.read_bytes()
        self.addCleanup(catalog.write_bytes, saved)
        catalog.write_text(json.dumps(source_settings))
        self.start_worker()
        run = random_id()
        root = f"/api/v1/workspaces/{self.workspace}"
        path = f"{root}/backlog/{self.source_task}/runs/{run}"
        self.assertEqual(202, self.api("POST", path+"?mode=Build")[0])
        question = next(q for q in self.api("GET", root+"/questions")[1] if q["run"] == run)
        self.assertIn("dispatches=0", self.state(run))
        answer = {"version":question["version"], "scope":question["scope"], "values":{"acceptance":"regression"}}
        self.assertEqual(204, self.api("POST", f"/api/v1/runs/{run}/clarification/answer", answer)[0])
        for _ in range(150):
            status, job = self.api("GET", path)
            if status == 409:
                self.assertIsNone(job, "A changed run projection must withhold its response body.")
                time.sleep(.1)
                continue
            if status != 200:
                raise self.http_failure("source-proposal-run-poll", 200, status)
            if job["state"] in ("Completed", "Failed", "Interrupted", "Cancelled"):
                break
            time.sleep(.1)
        else:
            self.fail("The source-proposal run did not reach a stable terminal observation.")
        self.assertEqual("Completed", job["state"], job["reason"])
        self.assertIn("dispatches=2", self.state(run))
        status, graph = self.api("GET", path+"/graph")
        self.assertEqual(200, status)
        stage_receipts = [s for s in graph["stages"] if s["role"] in ("author", "review")]
        self.assertEqual(2, len(stage_receipts))
        doc_blob = self.git("--git-dir", str(self.bare), "rev-parse", self.base+":"+self.context_path)
        for stage in stage_receipts:
            context = stage["context"]
            self.assertEqual(stage["inputDigest"], context["promptSha256"])
            self.assertEqual(self.base, context["repositoryRevision"])
            self.assertIn((self.context_path, doc_blob), [(s["sourceId"], s["version"]) for s in context["sources"]])
            self.assertTrue(all("text" not in s for s in context["sources"]))
        self.assertEqual(404, self.api("GET", path+"/graph", subject="outsider")[0])
        status, review = self.api("GET", path+"/candidate/review")
        self.assertEqual(200, status)
        evidence = review["evidence"]
        self.assertEqual([self.source_path], evidence["changedFiles"])
        self.assertEqual(self.base, evidence["baseRevisions"]["release"])
        self.assertTrue(evidence["authorDispatch"] and evidence["reviewDispatch"])
        self.assertNotEqual(evidence["authorDispatch"], evidence["reviewDispatch"])
        self.assertEqual([("python-range-cases", 0)], [(c["name"], c["exitCode"]) for c in evidence["checks"]])
        self.assertEqual([{"path":self.source_path, "before":{"encoding":"utf-8","content":self.before},
            "after":{"encoding":"utf-8","content":self.after}}], review["changes"])
        status, prepared = self.api("GET", path+"/candidate/publication")
        self.assertEqual(200, status)
        manifest = prepared["manifest"]
        self.assertEqual(review["reportDigest"], manifest["reportDigest"])
        self.assertEqual(evidence["diffDigest"], manifest["diffDigest"])
        self.assertNotEqual(self.base, manifest["git"]["candidateCommit"])
        self.assertEqual(self.base, self.git("--git-dir", str(self.bare), "rev-parse", "refs/heads/main"))
        self.assertEqual(404, self.api("GET", path+"/candidate/review", subject="outsider")[0])
        self.assertIn(self.api("POST", path+"/candidate/publication/"+prepared["digest"]+"/publish")[0], (409, 503))
