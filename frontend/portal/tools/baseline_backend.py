"""Environment B adapter for the unmodified V06 Worker and disposable fixture."""
import base64
from decimal import Decimal
import hashlib
import importlib.util
import math
from contextlib import ExitStack, closing
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
import shlex
import signal
import sys
import uuid
from pathlib import Path
import ssl
import subprocess
import threading
import time
import unittest
from urllib.parse import parse_qs, urlencode, urlsplit

PORTAL = Path(__file__).resolve().parents[1]
ROOT = PORTAL.parents[1]
BASE = "dcf70bbb828b9ea9cdd0004fffb6576071ab81de"
sys.path.insert(0, str(PORTAL / "tools"))
from candidate_identity import matches_integration
from operations_evaluation_acceptance import OperationsEvaluation, OPERATIONS as EVALUATION_OPERATIONS, SCOPES as EVALUATION_SCOPES

INTEGRATION = os.environ.get("ORCHESTRIX_V061_INTEGRATION_REVISION")
fixture = ROOT / "tests/independent/engineering/test_installed_runtime.py"
spec = importlib.util.spec_from_file_location("v061_installed", fixture)
installed = importlib.util.module_from_spec(spec)
spec.loader.exec_module(installed)
PID_SCOPE = installed.SCOPES + " identity:read workspace:admin workspace:join"
CSP = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'; object-src 'none'"


def require_baseline():
    paths = ["src", "tests", "config", "deploy", "scripts", "governance"]
    for command in (["status", "--porcelain", "--"], ["diff", "--name-only", BASE, "HEAD", "--"]):
        if subprocess.check_output(["git", *command, *paths], cwd=ROOT).strip():
            raise SystemExit("Environment B requires the exact baseline backend tree")



class BrowserStartupUnavailable(RuntimeError):
    """Stop subsequent cases after a native Chromium startup failure."""


class NativeTestResult(unittest.TextTestResult):
    def startTestRun(self):
        super().startTestRun()
        self.handlers = {sig: signal.signal(sig, self.interrupt) for sig in (signal.SIGINT, signal.SIGTERM)}

    def stopTestRun(self):
        for sig, handler in self.handlers.items():
            signal.signal(sig, handler)
        super().stopTestRun()

    def interrupt(self, _signum, _frame):
        # An ordinary test error lets unittest run the registered fixture cleanups.
        for sig in (signal.SIGINT, signal.SIGTERM):
            signal.signal(sig, signal.SIG_IGN)
        self.stop()
        raise InterruptedError("Verification interrupted during disposable fixture work.")

    def addError(self, test, error):
        super().addError(test, error)
        if issubclass(error[0], BrowserStartupUnavailable):
            print("V061_BROWSER_STARTUP_BLOCKED", file=sys.stderr)
            self.stop()


class BaselineFixture(installed.InstalledEngineeringWorker):
    portal_scopes = PID_SCOPE
    log_directory = "v06-1/portal-baseline"

    def signed(self, subject, *, issuer=installed.ISSUER, adapter="auth0", overrides=None):
        original = super().jwt(subject)
        _, payload, _ = original.split(".")
        claims = json.loads(base64.urlsafe_b64decode(payload + "=" * (-len(payload) % 4)))
        claims.update(iss=issuer, scope=self.portal_scopes)
        if adapter == "cognito":
            claims["token_use"] = "access"
        claims.update(overrides or {})
        header = {"alg": "RS256", "typ": "at+jwt" if adapter == "auth0" else "JWT", "kid": "local"}
        body = ".".join(installed.b64(json.dumps(item).encode()) for item in (header, claims))
        signature = self.openssl("dgst", "-sha256", "-sign", str(self.signer), data=body.encode())
        return body + "." + installed.b64(signature)


class BaselineBrowser(BaselineFixture):
    def test_individual_workflow(self):
        if INTEGRATION:
            deployment=str(uuid.uuid4())
            root=self.root/"workflow-runtime-grants"
            root.mkdir(mode=0o700)
            grants=root/"grants.json"
            with grants.open("xb") as stream:
                os.fchmod(stream.fileno(),0o600)
                stream.write(json.dumps({"version":1,"deployment":deployment,"grants":[{"principal":self.owner,"operation":op}
                    for op in ("installation.observability.read","installation.runtime.read")]}).encode())
            selected=subprocess.run([self.tools["dotnet"],str(self.root/"worker/Orchestrix.Worker.dll"),"installation-grants",
                "activate",str(grants),deployment,"uninitialized",hashlib.sha256(grants.read_bytes()).hexdigest()],
                capture_output=True,timeout=20,cwd=self.root,env={"HOME":str(self.root),"PATH":os.defpath})
            self.assertEqual(0,selected.returncode,"Workflow runtime installation activation failed")
            uuid.UUID(selected.stdout.decode("ascii").strip())
            self.workflow_runtime={"ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID":deployment,
                "ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE":str(grants)}
            self.portal_scopes += " platform:observe"
        report = self.browser_journey("workflow", "cognito")
        if INTEGRATION:
            # Independently compute the displayed p95 from retained, locally owned synthetic source spans.
            # The active observer may add new spans while the browser is reading; require one
            # unchanged whole operation group (including its sum, count and extrema).
            durations=report["runtimeDurations"]
            deadline=time.monotonic()+10
            matched=False
            while not matched:
                saved=json.loads((self.root/"state/operations-v1.json").read_bytes())
                self.assertEqual(deployment,saved["deployment"])
                for group in durations:
                    values=sorted(span["milliseconds"] for span in saved["spans"] if span["operation"]==group["operation"])
                    n=len(values)
                    if n!=group["samples"] or not n or not math.isclose(sum(values),group["sumMs"],rel_tol=1e-12):
                        continue
                    self.assertEqual((values[0],values[-1],values[math.ceil(n*.50)-1],values[math.ceil(n*.95)-1],
                        values[math.ceil(n*.99)-1],n<20),(group["minMs"],group["maxMs"],group["p50Ms"],group["p95Ms"],
                        group["p99Ms"],group["smallSample"]))
                    matched=True
                if not matched:
                    self.assertLess(time.monotonic(),deadline,"No matching retained completed operation group")
                    time.sleep(.2)
        self.assertEqual({"Analyze", "Assist", "Build"}, set(report["runs"]))
        base = f"/api/v1/workspaces/{self.workspace}"
        questions = self.api("GET", base + "/questions")[1]
        outcome = self.api("GET", base + "/reports/tasks/" + self.task)[1]
        self.assertTrue(any(row["run"] == report["runs"]["Analyze"] and row["disposition"] == "Accepted"
                            for row in outcome["outcomes"]))
        if INTEGRATION:
            run = report["runs"]["Analyze"]
            history=report["history"]
            self.assertEqual(history,self.cli("run","history",self.task,run,"--after-version","0","--limit","50"))
            durable=self.sql("orchestrix_test",f"SELECT event_id::text||':'||job_version::text FROM orchestration.clarification_events WHERE job_id='{run}' ORDER BY job_version LIMIT 50").stdout.splitlines()
            self.assertEqual(durable,[f"{row['id']}:{row['version']}" for row in history])
            provider=report["providerEvidence"]
            self.assertEqual(provider["rows"],self.cli("observe","run-provider-evidence",self.task,run)["rows"])
            provider_path=f"{base}/self/provider-evidence?task={self.task}&run={run}"
            self.assertEqual(404,self.api("GET",provider_path,subject="outsider")[0])
            self.assertEqual(404,self.api("GET",provider_path.replace(run,str(uuid.uuid4())))[0])
            for item in provider["rows"]:
                job=str(uuid.UUID(item["job"]))
                dispatch=str(uuid.UUID(item["dispatch"]))
                owner=self.sql("orchestrix_test",f"""SELECT governance->>'actor' FROM observability.operational_events
                    WHERE workspace_id='{self.workspace}' AND task_id='{self.task}' AND run_id='{run}' AND job_id='{job}'
                    AND dispatch_id='{dispatch}' AND kind='dispatch-input' ORDER BY sequence DESC LIMIT 1""")
                self.assertEqual(self.owner,owner.stdout.strip())
                if item["provider"] is not None:
                    configured=self.sql("orchestrix_test",f"SELECT provider_id FROM orchestration.executions WHERE execution_id='{dispatch}'")
                    self.assertEqual(configured.stdout.strip(),item["provider"])
            governed = report["governance"]
            cli = self.cli("observe", "run-governance", self.task, run, "--limit", "25")
            self.assertEqual(governed["rows"], cli["rows"])
            self.assertEqual(governed["suppression"], cli["suppression"])
            path = f"{base}/self/governance?task={self.task}&run={run}"
            self.assertEqual(404, self.api("GET", path, subject="outsider")[0])
            self.assertEqual(404, self.api("GET", path.replace(run, str(uuid.uuid4())))[0])
            for row in governed["rows"]:
                self.assertEqual({"request","rule","outcome","observedAtUtc"},set(row))
                request = str(uuid.UUID(row["request"]))
                retained = self.sql("orchestrix_test", f"""SELECT governance->>'actor'
                    FROM observability.operational_events WHERE workspace_id='{self.workspace}' AND task_id='{self.task}'
                     AND run_id='{run}' AND governance->>'request'='{request}' ORDER BY sequence DESC LIMIT 1""")
                self.assertEqual(self.owner,retained.stdout.strip())
        for mode, run in report["runs"].items():
            self.assertEqual(str(uuid.UUID(run)), run)
            run_path = f"{base}/backlog/{self.task}/runs/{run}"
            status, authoritative = self.api("GET", run_path)
            self.assertEqual(200, status)
            self.assertEqual(self.task, authoritative["task"])
            self.assertEqual(mode, authoritative["mode"])
            self.assertIn("terminal=1", self.state(run))
            self.assertIn("dispatches=" + ("2" if mode == "Build" else "1"), self.state(run))
            self.assertEqual(404, self.api("GET", run_path, subject="outsider")[0])
            self.assertEqual([], [row for row in questions if row["run"] == run])
            if mode != "Build":
                self.assertEqual(self.api("GET", run_path + "/output")[1],
                                 self.cli("run", "output", self.task, run))
                continue
            status, review = self.api("GET", run_path + "/candidate/review")
            self.assertEqual(200, status)
            self.assertEqual(self.base, review["evidence"]["baseRevisions"]["release"])
            self.assertEqual(["src/settings.json"], review["evidence"]["changedFiles"])
            self.assertIn(self.expected, json.dumps(review["changes"]))
            self.assertEqual(review, self.cli("candidate", "show", self.task, run))
            digest = report["digest"]
            self.assertRegex(digest, r"^[A-Fa-f0-9]{64}$")
            self.assertEqual(digest, self.api("GET", run_path + "/candidate/publication")[1]["digest"])
            evidence = self.sql("orchestrix_test", f"""SELECT count(*) FILTER (WHERE has_receipt)
                FROM orchestration.draft_publication_events WHERE digest='{digest}'""").stdout.strip()
            self.assertEqual("0", evidence)

    def test_team_expansion(self):
        report = self.browser_journey("team", "auth0")
        base = f"/api/v1/workspaces/{self.workspace}"
        if INTEGRATION:
            operation = str(uuid.UUID(report["nameReceipt"]["operation"]))
            self.assertEqual({"workspace":self.workspace,"operation":operation,"revision":1},report["nameReceipt"])
            settings = self.cli("workspace","settings")
            self.assertEqual((1,"Synthetic engineering team"),(settings["revision"],settings["displayName"]))
            self.assertTrue(any(e["id"]==self.workspace and e["displayName"]==settings["displayName"]
                                for e in self.cli("workspace","list")["entries"]))
            self.assertEqual(f"{self.owner}|{operation}|1|Synthetic engineering team", self.sql("orchestrix_test", f"""
                SELECT actor_id,operation_id,revision,display_name FROM orchestration.workspace_name_events
                WHERE workspace_id='{self.workspace}' ORDER BY revision""").stdout.strip())
        statuses = self.api("GET", base + "/members?limit=50", subject="owner")[1]
        selected = next(row for row in statuses if row["principal"] == self.outsider)
        self.assertEqual((2, 1, 4), (selected["status"], selected["role"], selected["revision"]))
        self.assertEqual(404, self.api("GET", base + "/membership", subject="outsider")[0])
        sql = f"""SELECT governance::text FROM observability.governance_archive
                  WHERE kind='membership' AND source_id='{self.outsider}' ORDER BY source_version"""
        evidence = list(map(json.loads, self.sql("orchestrix_test", sql).stdout.splitlines()))
        self.assertEqual([(self.owner, 0), (self.outsider, 1), (self.owner, 1), (self.owner, 2)],
                         [(row["actor"], row["after"]) for row in evidence])
        operation = str(uuid.UUID(report["fundingOperation"]))
        self.assertEqual(report["fundingOperation"], operation)
        adjustments = self.sql("orchestrix_test", f"""SELECT count(*) FROM observability.governance_archive
            WHERE source_id='{operation}' AND workspace_id='{self.workspace}' AND governance->>'rule'='13'
              AND governance->>'actor'='{self.owner}' AND governance->>'outcome'='1'""").stdout.strip()
        self.assertEqual("1", adjustments)
        if INTEGRATION:
            account = self.sql("orchestrix_test", f"""SELECT scope_id,resource_kind,currency,capacity,initial_consumed
                FROM accounting.capacity_accounts WHERE account_id='{operation}'""").stdout.strip().split("|")
            self.assertEqual(["@workspace:" + uuid.UUID(self.workspace).hex, "0", "USD"], account[:3])
            self.assertEqual([Decimal("10"),Decimal("0")], list(map(Decimal,account[3:])))
        rule = str(uuid.UUID(report["incidentRule"]))
        transitions = self.sql("orchestrix_test", f"""SELECT count(*) FROM observability.incident_transitions
            WHERE workspace_id='{self.workspace}' AND rule_id='{rule}' AND transition='Acknowledged'
              AND actor_id='{self.owner}' AND policy_version=1""").stdout.strip()
        self.assertEqual("1", transitions)
        policies = base + "/observability/policies"
        policy, = [item for item in self.api("GET", policies)[1] if item["rule"] == rule]
        self.assertEqual((1, 0), (policy["version"], policy["threshold"]))
        self.assertEqual(409, self.api("POST", policies + "/" + rule, dict(policy, threshold=2))[0])
        self.assertEqual(204, self.api("POST", policies + "/" + rule, dict(policy, version=2, threshold=2))[0])
        versions = self.api("GET", policies + "/" + rule + "/versions")[1]
        self.assertEqual([(1, 0), (2, 2)],
                         [(item["policy"]["version"], item["policy"]["threshold"]) for item in versions])
        credits = self.sql("orchestrix_test", f"""SELECT count(*) FROM accounting.member_credit_events
            WHERE payload->>'Workspace'='{self.workspace}' AND payload->>'Member'='{self.outsider}'""").stdout.strip()
        self.assertEqual("1", credits)

    def test_integrated_directory_onboarding_and_withdrawal(self):
        self.portal_scopes = PID_SCOPE + " platform:workspaces:create platform:observe platform:configuration:read platform:configuration:plan platform:providers:read platform:providers:discover platform:finance:read platform:finance:manage platform:governance:read platform:infrastructure:read platform:workspace-providers:manage"
        self.portal_scopes += " workspace:delegations:manage workspace:providers:read" + EVALUATION_SCOPES
        deployment = str(uuid.uuid4())
        authority_root = self.root / "installation-authority"
        authority_root.mkdir(mode=0o700)
        self.operations_evaluation = OperationsEvaluation(self, authority_root, deployment)
        active = authority_root / "directory-grants.json"
        withdrawn = authority_root / "withdrawn-directory-grants.json"
        for path, operations in ((active, ["installation.configuration.read", "installation.configuration.plan", "installation.finance.read", "installation.finance.manage", "installation.governance.read", "installation.infrastructure.read", "installation.observability.read", "installation.runtime.read", "installation.providers.read", "installation.providers.discover"]), (withdrawn, [])):
            with path.open("xb") as stream:
                os.fchmod(stream.fileno(), 0o600)
                stream.write(json.dumps({"version": 1, "deployment": deployment, "grants": [
                    {"principal": self.outsider, "operation": operation} for operation in operations
                ]+([{"principal":self.owner,"workspace":self.workspace,"operation":"installation.workspace-providers.manage"},
                    {"principal":self.owner,"operation":"installation.workspaces.create"}] + [
                    {"principal": self.owner, "operation": operation} for operation in EVALUATION_OPERATIONS
                ] if operations else [])}).encode())
        recipient_outer = authority_root / "workspace-provider-delegation-grant.json"
        revoked_after_delegation = authority_root / "withdrawn-after-delegation.json"
        for filename, contents in ((recipient_outer, json.dumps({"version": 1, "deployment": deployment, "grants": [
                {"principal": self.owner, "workspace": self.workspace, "operation": "installation.workspace-providers.manage"}
        ]}).encode()), (revoked_after_delegation, withdrawn.read_bytes())):
            with filename.open("xb") as stream:
                os.fchmod(stream.fileno(), 0o600)
                stream.write(contents)
        revision = hashlib.sha256(active.read_bytes()).hexdigest()
        worker = self.root / "worker/Orchestrix.Worker.dll"
        activation = subprocess.run([self.tools["dotnet"], str(worker), "installation-grants", "activate",
            str(active), deployment, "uninitialized", revision], cwd=self.root, capture_output=True, timeout=20,
            env={"HOME":str(self.root),"PATH":os.defpath,"DOTNET_CLI_TELEMETRY_OPTOUT":"1"})
        self.assertEqual(0, activation.returncode, "Disposable installation grant activation failed")
        receipt_id = str(uuid.UUID(activation.stdout.decode("ascii").strip()))
        readback = subprocess.run([self.tools["dotnet"], str(worker), "installation-grants", "status", str(active), deployment],
                                  cwd=self.root, capture_output=True, timeout=20,
                                  env={"HOME":str(self.root),"PATH":os.defpath,"DOTNET_CLI_TELEMETRY_OPTOUT":"1"})
        self.assertEqual((0, receipt_id), (readback.returncode, readback.stdout.decode("ascii").strip()))
        self.directory_environment = {"ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE": str(active),
                                      "ORCHESTRIX_MANAGEMENT_FUNDING_CEILINGS":"managed",
                                      "ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID": deployment}
        self.directory_material = {"active": str(active), "withdrawn": str(withdrawn), "revision": revision,
                                   "nextRevision": hashlib.sha256(withdrawn.read_bytes()).hexdigest(),
                                   "dotnet":self.tools["dotnet"], "workerAssembly":str(worker), "deployment":deployment, "initialActivation":receipt_id,
                                   "recipientOuter": str(recipient_outer), "recipientOuterRevision": hashlib.sha256(recipient_outer.read_bytes()).hexdigest(),
                                   "revokedAfterDelegation": str(revoked_after_delegation)}
        # Fixture prerequisites are opening balances on isolated empty accounts. No reservations or ledger events are fabricated.
        spend, credits, scoped, usd = (str(uuid.uuid4()) for _ in range(4))
        self.sql("orchestrix_test", f"""INSERT INTO accounting.capacity_accounts
            (account_id,scope,scope_id,resource_kind,currency,quota_window,capacity,initial_consumed,consumed,reserved) VALUES
            ('{spend}',0,NULL,0,'EUR',NULL,987654321098765432.1234,2.001,2.001,0),
            ('{credits}',0,NULL,2,NULL,NULL,90,1.25,1.25,0),
            ('{usd}',0,NULL,1,'USD',NULL,100,10,10,0),
            ('{scoped}',1,'fixture-provider',0,'EUR',NULL,12345,0,0,0)""")
        self.directory_material["fundingIds"] = sorted([spend, credits, usd])
        self.directory_material["managedUsd"] = usd
        # The disposable catalog registers only offline rehearsal. Keep it eligible for
        # the workspace restriction journey while admitting and publishing no work.
        self.directory_environment.update(ORCHESTRIX_MANAGEMENT_MODEL_DISCOVERY="offline-rehearsal",
            ORCHESTRIX_MANAGEMENT_ADMISSION="disabled",ORCHESTRIX_MANAGEMENT_DISPATCH="enabled",ORCHESTRIX_MANAGEMENT_PUBLICATION="disabled")
        self.assertEqual("0", self.sql("orchestrix_test", "SELECT count(*) FROM orchestration.scheduled_jobs").stdout.strip())
        before_attempts=self.sql("orchestrix_test","SELECT count(*) FROM orchestration.execution_attempts").stdout.strip()
        report = self.browser_journey("directory", "cognito")
        self.operations_evaluation.verify_archive(report["operationsEvaluationDigests"])
        self.assertEqual(before_attempts,self.sql("orchestrix_test","SELECT count(*) FROM orchestration.execution_attempts").stdout.strip())
        team = report["createdTeam"]
        team_id = str(uuid.UUID(team["workspace"]))
        team_op = str(uuid.UUID(team["operation"]))
        self.assertEqual(1, team["revision"])
        self.assertEqual("1", self.sql("orchestrix_test", f"""SELECT count(*)
            FROM orchestration.team_workspace_creation c
            JOIN orchestration.workspace_name_events n ON n.workspace_id=c.workspace_id AND n.revision=1
            WHERE c.deployment_id='{deployment}' AND c.actor_id='{self.owner}' AND c.operation_id='{team_op}'
            AND c.workspace_id='{team_id}' AND n.display_name='Portal team qualification'""").stdout.strip())
        directory = self.cli("workspace", "list")["entries"]
        self.assertTrue(any(item["id"]==team_id and item["relation"]=="active" and
                            item["displayName"]=="Portal team qualification" for item in directory))
        # The browser verifies the receipt envelope. The CLI models command returns its catalogue page.
        browser_page = {key: report["modelMetadata"][key] for key in ("provider", "models", "hasMore")}
        self.assertEqual(self.directory_material["cliModels"], browser_page)
        self.assertIn(self.directory_material["cliRuntime"],report["runtimeSamples"])
        restriction=report["workspaceRestriction"]
        operation=str(uuid.UUID(restriction["operation"]))
        persisted=self.sql("orchestrix_test",f"""SELECT actor_id::text||':'||revision::text||':'||cardinality(allowed_providers)::text
            FROM orchestration.workspace_provider_policy_events WHERE workspace_id='{self.workspace}' AND operation_id='{operation}'""")
        self.assertEqual(f"{self.owner}:1:0",persisted.stdout.strip())
        delegation = report["recipientDelegation"]
        grant_operation = str(uuid.UUID(delegation["grant"]["operation"]))
        withdrawal = str(uuid.UUID(delegation["withdrawal"]["operation"]))
        rejected = str(uuid.UUID(delegation["rejected"]))
        witness = self.sql("orchestrix_test", f"""SELECT operation_id::text,actor_id::text,principal_id::text,revision::text,active::text
            FROM orchestration.workspace_provider_read_delegations WHERE workspace_id='{self.workspace}' ORDER BY revision""")
        self.assertEqual([f"{grant_operation}|{self.owner}|{self.outsider}|1|true",
                          f"{withdrawal}|{self.owner}|{self.outsider}|2|false"], witness.stdout.splitlines())
        refusals = self.sql("orchestrix_test", f"""SELECT count(*) FROM observability.operational_events
            WHERE kind='security-decision' AND governance->>'request'='{rejected}' AND governance->>'outcome'='2'
              AND governance->>'actor'='{self.owner}' AND governance->>'workspace'='{self.workspace}'""")
        self.assertEqual("1", refusals.stdout.strip(), "Expired delegation command must leave exact refusal evidence")
        self.assertEqual(404,self.api("GET",f"/api/v1/configuration/workspaces/{self.workspace}/providers/eligibility")[0])
        self.assertEqual(403,self.api("GET","/api/v1/platform/runtime",subject="outsider")[0])
        self.assertEqual(403,self.api("POST","/api/v1/platform/providers/offline-rehearsal/models",subject="outsider")[0])
        # Compare browser-disclosed request IDs to independent durable deployment-scoped evidence,
        # and require a tenant-attributed request outside the disclosed set.
        expected_requests = self.sql("orchestrix_test", f"""SELECT DISTINCT governance->>'request'
            FROM observability.operational_events WHERE kind='security-decision'
              AND governance->>'deployment'='{deployment}' AND workspace_id='00000000-0000-0000-0000-000000000000'
              AND task_id IS NULL AND run_id IS NULL AND job_id IS NULL AND source_id IS NULL AND dispatch_id IS NULL
              AND governance->>'workspace' IS NULL AND governance->>'recipient' IS NULL
              AND governance->>'privilegedEffect' IS NULL""").stdout.splitlines()
        tenant_requests = self.sql("orchestrix_test", f"""SELECT DISTINCT governance->>'request' FROM observability.operational_events
            WHERE workspace_id='{self.workspace}' AND governance->>'request' IS NOT NULL""").stdout.splitlines()
        self.assertTrue(tenant_requests, "Expected tenant-attributed governance evidence from the membership journey")
        self.assertTrue(report["auditRequests"])
        self.assertTrue(set(report["auditRequests"]).issubset(expected_requests))
        self.assertTrue(set(report["auditRequests"]).isdisjoint(tenant_requests))
        durable = self.sql("orchestrix_test", """SELECT account_id,resource_kind,currency,quota_window,capacity::text,consumed::text,reserved::text
            FROM accounting.capacity_accounts WHERE scope=0 AND scope_id IS NULL AND task_project_id IS NULL
            AND resource_kind IN (0,1,2,3) ORDER BY account_id""").stdout.splitlines()
        independent = [line.split("|") for line in durable]
        self.assertEqual(sorted([spend,credits,usd]),[row[0] for row in independent])
        resource_names = ["MonetarySpend","PrepaidDebit","UsageCredits","SubscriptionPercent"]
        self.assertEqual([dict(id=key,resource=resource_names[int(kind)],currency=currency or None,quotaWindow=window or None,
                               ceiling=("80.123456" if key==usd else ceiling),declaredCeiling=ceiling,version=(2 if key==usd else 0),managed=(key==usd),
                               consumed=consumed,reserved=reserved,startsAt=None,endsAt=None)
                          for key,kind,currency,window,ceiling,consumed,reserved in independent], report["globalAccounts"])
        finance_events=self.sql("orchestrix_test",f"""SELECT version,actor_id,operation_id,ceiling::text FROM accounting.global_funding_ceilings
            WHERE account_id='{usd}' AND deployment_id='{deployment}' ORDER BY version""").stdout.splitlines()
        self.assertEqual([f"1|{self.outsider}|{self.directory_material['fundingOperation']}|90",
                          f"2|{self.outsider}|{report['ceilingOperation']}|80.123456"],finance_events)
        self.assertEqual([], self.api("GET", "/api/v1/session/capabilities", subject="outsider")[1]["installationGrants"])
        for path in ("/api/v1/platform/configuration", "/api/v1/platform/observability", "/api/v1/platform/providers", "/api/v1/platform/finance", "/api/v1/platform/governance", "/api/v1/platform/governance/rules", "/api/v1/platform/infrastructure"):
            self.assertEqual(403, self.api("GET", path, subject="outsider")[0])
            self.assertEqual(403, self.api("GET", path, subject="owner")[0])
        directory = "/api/v1/session/workspaces?limit=50"
        status, owner = self.api("GET", directory)
        self.assertEqual(200, status)
        self.assertEqual(report["ownerEntries"], owner["entries"])
        self.assertEqual(owner["entries"], self.cli("workspace", "list")["entries"])
        self.assertIsNone(owner["nextAfter"])
        self.assertEqual(401, self.api("GET", directory, subject=None)[0])
        status, withdrawn = self.api("GET", directory, subject="outsider")
        self.assertEqual((200, [], None), (status, withdrawn["entries"], withdrawn["nextAfter"]))
        self.assertEqual(404, self.api("GET", f"/api/v1/workspaces/{self.workspace}/membership", subject="outsider")[0])

        # Exercise workspace-less CLI discovery with the same withdrawn canonical identity.
        command = [self.tools["dotnet"], str(self.root / "cli/OrchestrixCli.dll"),
                   "--loopback-ca", str(self.tls_cert), "--origin", f"https://127.0.0.1:{self.web_port}",
                   "--token-stdin", "--json", "workspace", "list", "--limit", "1"]
        cli = subprocess.run(command, input=self.jwt("outsider") + "\n", capture_output=True, text=True,
                             timeout=15, cwd=self.root, env={"PATH": os.defpath, "HOME": str(self.root)})
        self.assertEqual(0, cli.returncode, "CLI directory read failed for the withdrawn identity")
        self.assertEqual([], json.loads(cli.stdout)["data"]["entries"])
        transitions = self.sql("orchestrix_test", f"""
            SELECT revision || ':' || member_status || ':' || actor_id
            FROM orchestration.workspace_membership_events
            WHERE workspace_id='{self.workspace}' AND principal_id='{self.outsider}' ORDER BY revision""").stdout.splitlines()
        self.assertEqual([f"1:0:{self.owner}", f"2:1:{self.outsider}", f"3:2:{self.owner}"], transitions)

    def provision_sole_owner(self, base):
        owner = self.api("GET", base + "/membership")[1]
        if owner["role"] == 0:
            self.assertEqual(204, self.api("PUT", f"{base}/members/{self.owner}/role?role=Administrator&revision={owner['revision']}", subject="admin")[0])
            admin = self.api("GET", base + "/membership", subject="admin")[1]
            self.assertEqual(204, self.api("PUT", f"{base}/members/{self.admin}/disabled?revision={admin['revision']}")[0])
        members = self.api("GET", base + "/members?limit=50")[1]
        self.assertEqual([self.owner], [row["principal"] for row in members if row["status"] == 1])

    def browser_journey(self, journey, adapter, *, recovery=None):
        # Both the browser issuers and the separately invoked CLI map into the same fixture principals.
        identity_path = self.root / "identity.json"
        identity_bytes = identity_path.read_bytes()
        identity = json.loads(identity_bytes)
        cli_spec = next(spec for spec in identity["Issuers"] if spec["Issuer"] == installed.ISSUER)
        cli_links = [link for link in identity["Links"] if link["Issuer"] == installed.ISSUER]
        original_jwt = self.jwt
        self.jwt = self.signed
        self.addCleanup(setattr, self, "jwt", original_jwt)
        app = self
        challenge = {}
        lock = threading.Lock()

        def installed_cookie(header):
            from http.cookies import SimpleCookie
            cookies = SimpleCookie(header)
            value = cookies.get("v061-fixture-user")
            return value.value if value else ""

        class Bridge(BaseHTTPRequestHandler):
            def log_message(self, *_parts):
                return

            def reply(self, status, body=None, content_type="application/json", location=None):
                self.send_response(status)
                self.send_header("Content-Security-Policy", CSP)
                self.send_header("Cache-Control", "no-store")
                self.send_header("Referrer-Policy", "no-referrer")
                self.send_header("X-Content-Type-Options", "nosniff")
                if INTEGRATION and self.headers.get("Origin") == application_origin:
                    self.send_header("Access-Control-Allow-Origin", application_origin)
                    self.send_header("Vary", "Origin")
                if location:
                    self.send_header("Location", location)
                if body is not None:
                    self.send_header("Content-Type", content_type)
                    self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                if body is not None:
                    self.wfile.write(body)

            def json(self, status, value):
                self.reply(status, json.dumps(value).encode())

            def handle_route(self):
                path = urlsplit(self.path)
                origin = "https://127.0.0.1:" + str(self.server.server_port)
                if self.headers.get("Host") != origin.removeprefix("https://"):
                    return self.reply(400)
                issuer = origin + "/issuer"
                callback = application_origin + "/console/callback"
                if journey == "directory" and path.path == "/issuer/operations-evaluation-fixture":
                    return app.operations_evaluation.control(self)
                if INTEGRATION and not path.path.startswith("/issuer/"):
                    return self.reply(404)
                if path.path == "/console/registration":
                    return self.json(200, dict(issuer=issuer, discovery=issuer + "/metadata", authorizationEndpoint=issuer + "/authorize",
                                               tokenEndpoint=issuer + "/token", clientId="fixture-cli", redirectUri=callback,
                                               resourceParameter="resource", resource=installed.RESOURCE, scope=app.portal_scopes))
                if path.path == "/issuer/metadata":
                    return self.json(200, dict(issuer=issuer, authorization_endpoint=issuer + "/authorize", token_endpoint=issuer + "/token",
                                               code_challenge_methods_supported=["S256"]))
                if path.path == "/issuer/authorize" and self.command == "GET":
                    cookie = installed_cookie(self.headers.get("Cookie", ""))
                    if cookie not in ("owner", "outsider"):
                        return self.reply(400)
                    values = parse_qs(path.query)
                    expected = dict(redirect_uri=[callback], client_id=["fixture-cli"], resource=[installed.RESOURCE],
                                    response_type=["code"], code_challenge_method=["S256"])
                    if any(values.get(name) != exact for name, exact in expected.items()):
                        return self.reply(400)
                    if not all(len(values.get(name, [])) == 1 and len(values[name][0]) == 43 for name in ("state", "code_challenge")):
                        return self.reply(400)
                    code = installed.secrets.token_urlsafe(24)
                    with lock:
                        challenge[code] = (values["code_challenge"][0], cookie)
                    return self.reply(302, location=callback + "?" + urlencode({"code": code, "state": values["state"][0]}))
                if path.path == "/issuer/token" and self.command == "POST":
                    fields = parse_qs(self.rfile.read(min(8192, int(self.headers.get("Content-Length", "0")))).decode())
                    if fields.get("redirect_uri") != [callback] or fields.get("client_id") != ["fixture-cli"]:
                        return self.reply(400)
                    code = fields.get("code", [""])[0]
                    verifier = fields.get("code_verifier", [""])[0]
                    with lock:
                        expected, subject = challenge.pop(code, ("", ""))
                    if installed.b64(hashlib.sha256(verifier.encode()).digest()) != expected:
                        return self.reply(400)
                    return self.json(200, {"token_type": "Bearer",
                        "access_token": app.signed(subject, issuer=issuer, adapter=adapter), "expires_in": 240})
                if path.path == "/console" or path.path.startswith("/console/"):
                    index = PORTAL / "dist/index.html"
                    if path.path.startswith("/console/assets/"):
                        name = path.path.removeprefix("/console/assets/")
                        asset = PORTAL / "dist/assets" / name
                        if asset.parent != PORTAL / "dist/assets" or asset.suffix not in (".js", ".css") or not asset.is_file():
                            return self.reply(404)
                        return self.reply(200, asset.read_bytes(), "text/css" if asset.suffix == ".css" else "text/javascript")
                    return self.reply(200, index.read_bytes(), "text/html; charset=utf-8")
                if not (path.path.startswith("/api/v1/") or path.path.startswith("/health/")):
                    return self.reply(404)
                length = int(self.headers.get("Content-Length", "0"))
                if length > 8192:
                    return self.reply(413)
                headers = {name: self.headers[name] for name in ("Authorization", "Content-Type") if name in self.headers}
                with closing(installed.http.client.HTTPSConnection("127.0.0.1", app.web_port, context=app.tls, timeout=15)) as upstream:
                    upstream.request(self.command, self.path, body=self.rfile.read(length) if length else None, headers=headers)
                    result = upstream.getresponse()
                    raw = result.read(1_048_577)
                    if len(raw) > 1_048_576:
                        return self.reply(502)
                    return self.reply(result.status, raw if raw else None, result.getheader("Content-Type", "application/json"))

            do_GET = handle_route
            do_POST = handle_route
            do_PUT = handle_route

        with ThreadingHTTPServer(("127.0.0.1", 0), Bridge) as bridge, ExitStack() as identity_cleanup:
            tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
            tls.load_cert_chain(str(self.tls_cert), str(self.tls_key))
            bridge.socket = tls.wrap_socket(bridge.socket, server_side=True)
            origin = "https://127.0.0.1:" + str(bridge.server_port)
            application_origin = ("https://127.0.0.1:" + str(self.web_port)) if INTEGRATION else origin
            issuer = origin + "/issuer"
            identity["Issuers"].append(dict(cli_spec, Issuer=issuer, Provider=adapter))
            identity["Links"].extend(dict(link, Issuer=issuer) for link in cli_links)
            identity_cleanup.callback(identity_path.write_bytes, identity_bytes)
            identity_path.write_text(json.dumps(identity))
            telemetry = self.root / "observability.json"
            telemetry.write_text(json.dumps(dict(version=1, sampleSeconds=5 if journey=="directory" else 1, historySamples=60 if journey=="directory" else 30,
                                                  traceCapacity=128, retentionDays=1, batchSize=16,
                                                  deployment=(self.directory_environment["ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID"]
                                                              if journey == "directory" else self.generation_environment["ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID"]
                                                              if journey.startswith("engineering-") else self.credential_environment["ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID"]
                                                              if journey == "credentials" else self.billing_environment["ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID"]
                                                              if journey in {"billing-recovery", "personal-evidence"} else self.workflow_runtime["ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID"]
                                                              if INTEGRATION and journey == "workflow" else self.funding_environment["ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID"]
                                                              if journey.startswith("funding-") else str(uuid.uuid4())), export=None,
                                                  operationsWorkspace=self.workspace)))
            reporting = self.root / "reporting.json"
            report_config = json.loads((ROOT / "deploy/reporting/public-settings.example.json").read_text())
            report_config["workspaces"][0].update(workspace=self.workspace,
                humans=[{"principal": self.owner, "human": True}],
                grants=[{"principal": self.owner, "confirm": True}])
            reporting.write_text(json.dumps(report_config))
            engineering = {"ORCHESTRIX_MANAGEMENT_OBSERVABILITY_FILE": str(telemetry),
                           "ORCHESTRIX_MANAGEMENT_REPORTING_FILE": str(reporting)}
            if INTEGRATION:
                registration = self.root / "console-registration.json"
                registration.write_text(json.dumps(dict(issuer=issuer, discovery=issuer + "/metadata",
                    authorizationEndpoint=issuer + "/authorize", tokenEndpoint=issuer + "/token", clientId="fixture-cli",
                    redirectUri=application_origin + "/console/callback", resourceParameter="resource",
                    resource=installed.RESOURCE, scope=self.portal_scopes)))
                engineering.update(ORCHESTRIX_MANAGEMENT_PORTAL="operations",
                    ORCHESTRIX_MANAGEMENT_CONSOLE_REGISTRATION=str(registration),
                    ORCHESTRIX_MANAGEMENT_CONSOLE_ASSETS=str(PORTAL / "dist"))
            if journey == "directory":
                engineering.update(self.directory_environment, **self.operations_evaluation.settings)
                self.directory_material["operationsEvaluation"] = self.operations_evaluation.browser_material(issuer)
            if INTEGRATION and journey == "workflow":
                engineering.update(self.workflow_runtime)
            if journey == "credentials":
                engineering.update(self.credential_environment)
            if journey in {"billing-recovery", "personal-evidence"}:
                engineering.update(self.billing_environment)
            if journey.startswith("funding-"):
                engineering.update(self.funding_environment)
            if journey.startswith("engineering-"):
                engineering.update(self.generation_environment)
            if recovery is not None:
                engineering["ORCHESTRIX_MANAGEMENT_DISPATCH"] = "disabled"
            if INTEGRATION and journey == "team":
                label_policy = self.root / "workspace-names.json"
                deployment = json.loads(telemetry.read_text())["deployment"]
                payload = {"version":1,"deployment":deployment,"managePersonal":False,"workspaces":[
                    {"workspace":self.workspace,"ownership":"managed","displayName":None}]}
                label_policy.write_text(json.dumps(payload))
                label_policy.chmod(0o600)
                engineering.update(ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID=deployment,
                                   ORCHESTRIX_MANAGEMENT_WORKSPACE_NAMES_FILE=str(label_policy),
                                   ORCHESTRIX_MANAGEMENT_WORKSPACE_NAMES_SHA256=hashlib.sha256(label_policy.read_bytes()).hexdigest())
                activation = subprocess.run([self.tools["dotnet"],str(self.root/"worker/Orchestrix.Worker.dll"),
                    "workspace-names","activate",str(label_policy),deployment,"uninitialized",
                    engineering["ORCHESTRIX_MANAGEMENT_WORKSPACE_NAMES_SHA256"]],
                    cwd=self.root,env={"HOME":str(self.root),"PATH":os.defpath,"DOTNET_CLI_TELEMETRY_OPTOUT":"1"},
                    capture_output=True,text=True,timeout=20)
                self.assertEqual(0,activation.returncode,"Could not activate fixture workspace naming policy")
                self.assertEqual(str(uuid.UUID(activation.stdout.strip())),activation.stdout.strip())
            self.start_worker(engineering_env=engineering)
            base = f"/api/v1/workspaces/{self.workspace}"
            self.provision_sole_owner(base)
            if journey == "directory":
                for path in ("/api/v1/platform/configuration", "/api/v1/platform/observability", "/api/v1/platform/providers", "/api/v1/platform/finance", "/api/v1/platform/governance", "/api/v1/platform/governance/rules", "/api/v1/platform/infrastructure"):
                    status, projection = self.api("GET", path, subject="outsider")
                    self.assertEqual(200, status)
                    serialized = json.dumps(projection)
                    self.assertFalse(any(value and value in serialized for value in
                                         (self.password, self.task, self.expected, self.workspace, self.owner)),
                                     "Installation projection disclosed protected fixture material")
                model_cli=subprocess.run([self.tools["dotnet"],str(self.root/"cli/OrchestrixCli.dll"),
                    "--loopback-ca",str(self.tls_cert),"--origin",application_origin,"--token-stdin","--json",
                    "platform","models","offline-rehearsal"],input=self.jwt("outsider")+"\n",text=True,capture_output=True,
                    cwd=self.root,env={"HOME":str(self.root),"PATH":os.defpath},timeout=15)
                self.assertEqual(0,model_cli.returncode,"Explicit synthetic model catalog CLI read failed")
                self.directory_material["cliModels"]=json.loads(model_cli.stdout)["data"]
                infrastructure_cli=subprocess.run([self.tools["dotnet"],str(self.root/"cli/OrchestrixCli.dll"),"--loopback-ca",str(self.tls_cert),
                    "--origin",application_origin,"--token-stdin","--json","platform","infrastructure"],input=self.jwt("outsider")+"\n",
                    text=True,capture_output=True,cwd=self.root,env={"HOME":str(self.root),"PATH":os.defpath},timeout=15)
                self.assertEqual(0,infrastructure_cli.returncode,"Headless installation infrastructure read failed")
                self.directory_material["cliInfrastructure"]=json.loads(infrastructure_cli.stdout)["data"]
                rules_cli=subprocess.run([self.tools["dotnet"],str(self.root/"cli/OrchestrixCli.dll"),"--loopback-ca",str(self.tls_cert),
                    "--origin",application_origin,"--token-stdin","--json","platform","governance-rules"],input=self.jwt("outsider")+"\n",
                    text=True,capture_output=True,cwd=self.root,env={"HOME":str(self.root),"PATH":os.defpath},timeout=15)
                self.assertEqual(0,rules_cli.returncode,"Headless foundational rules read failed")
                self.directory_material["cliRules"]=json.loads(rules_cli.stdout)["data"]
                self.directory_material["cliWorkspacePolicy"]=self.cli("workspace","providers")
                self.assertEqual(["offline-rehearsal"], self.directory_material["cliWorkspacePolicy"]["eligibleProviderRefs"])
                # Wait for a real sample with the operator-selected five-second interval.
                runtime_path="/api/v1/platform/runtime"
                deadline=time.monotonic()+20
                while True:
                    status,runtime=self.api("GET",runtime_path,subject="outsider")
                    self.assertEqual(200,status)
                    if runtime["state"]=="retained":
                        break
                    self.assertEqual(("awaiting-sample",[]),(runtime["state"],runtime["samples"]))
                    self.assertLess(time.monotonic(),deadline,"Runtime sampler did not produce its first observation")
                    time.sleep(0.2)
                runtime_cli=subprocess.run([self.tools["dotnet"],str(self.root/"cli/OrchestrixCli.dll"),"--loopback-ca",
                    str(self.tls_cert),"--origin",application_origin,"--token-stdin","--json","platform","runtime"],
                    input=self.jwt("outsider")+"\n",text=True,capture_output=True,cwd=self.root,
                    env={"HOME":str(self.root),"PATH":os.defpath},timeout=15)
                self.assertEqual(0,runtime_cli.returncode,"Headless runtime history read failed")
                captured=json.loads(runtime_cli.stdout)["data"]
                self.assertEqual(("retained",5),(captured["state"],captured["sampleIntervalSeconds"]))
                self.assertTrue(any(row in captured["samples"] for row in runtime["samples"]))
                self.directory_material["cliRuntime"]=captured["samples"][-1]
                # A separately authenticated headless client can traverse the same durable global accounts.
                found = []
                after = None
                while True:
                    args = ["--limit", "1"] + (["--after", after] if after else [])
                    result = subprocess.run([self.tools["dotnet"], str(self.root/"cli/OrchestrixCli.dll"),
                        "--loopback-ca", str(self.tls_cert), "--origin", f"https://127.0.0.1:{self.web_port}",
                        "--token-stdin", "--json", "platform", "finance", *args], input=self.jwt("outsider")+"\n",
                        text=True, capture_output=True, timeout=15, cwd=self.root, env={"HOME":str(self.root),"PATH":os.defpath})
                    self.assertEqual(0,result.returncode,"Headless finance request failed")
                    data = json.loads(result.stdout)["data"]
                    self.assertEqual(1,len(data["accounts"]))
                    row = data["accounts"][0]
                    self.assertNotIn(row["id"],found)
                    found.append(row["id"])
                    after = data["nextAfter"]
                    if after is None:
                        break
                    self.assertEqual(row["id"],after)
                    self.assertLess(len(found),len(self.directory_material["fundingIds"]))
                self.assertEqual(self.directory_material["fundingIds"],found)
                usd=self.directory_material["managedUsd"]
                op=str(uuid.uuid4())
                self.directory_material["fundingOperation"]=op
                cli_args=[self.tools["dotnet"],str(self.root/"cli/OrchestrixCli.dll"),"--loopback-ca",str(self.tls_cert),
                          "--origin",f"https://127.0.0.1:{self.web_port}","--token-stdin","--json","platform","ceiling",op,usd,"0","90"]
                for _ in range(2):
                    result=subprocess.run(cli_args,input=self.jwt("outsider")+"\n",text=True,capture_output=True,timeout=15,cwd=self.root,
                                          env={"HOME":str(self.root),"PATH":os.defpath})
                    self.assertEqual(0,result.returncode,"Authorized synthetic financial adjustment failed")
                    self.assertEqual(dict(operation=op,account=usd,version=1,ceiling="90"),json.loads(result.stdout)["data"])
                for requested,expected,code in [("80",0,409),("101",1,422),("9",1,422)]:
                    invalid=dict(version=1,account=usd,operation=str(uuid.uuid4()),expectedVersion=expected,ceiling=requested)
                    self.assertEqual(code,self.api("POST","/api/v1/platform/finance/ceiling",invalid,subject="outsider")[0])
                self.assertIn(self.api("POST","/api/v1/platform/finance/ceiling",invalid,subject="owner")[0],(403,404))
                # A grant file alone does not grant a token additional scopes.
                token = self.signed("outsider", overrides={"scope": "identity:read platform:observe"})
                with closing(installed.http.client.HTTPSConnection("127.0.0.1", self.web_port, context=self.tls, timeout=6)) as upstream:
                    upstream.request("GET", "/api/v1/session/capabilities", headers={"Authorization": "Bearer " + token})
                    reply = upstream.getresponse()
                    self.assertEqual(200, reply.status)
                    grants = json.loads(reply.read(32_768))["installationGrants"]
                    # Both grants were explicitly enrolled and require the same platform:observe claim.
                    self.assertCountEqual(["installation.observability.read", "installation.runtime.read"],
                                          [grant["operation"] for grant in grants])
                    upstream.request("GET", "/api/v1/platform/configuration", headers={"Authorization": "Bearer " + token})
                    reply = upstream.getresponse()
                    self.assertEqual(401, reply.status)
                    reply.read()
            if journey.startswith("engineering-"):
                engineering.update(self.generation_environment)
            # Personal evidence reads the already settled receipt at its confirmed version.
            if recovery is not None and journey != "personal-evidence":
                run = recovery["job"]
                path = f"{base}/backlog/{self.task}/runs/{run}"
                self.assertEqual(202, self.api("POST", path + "/cancel")[0])
                recorded, = [row for row in self.api("GET", base + "/reconciliation")[1] if row["job"] == run]
                self.assertEqual(recovery["dispatch"], recorded["dispatch"])
                recovery = {**recovery, "version": recorded["version"]}
                if INTEGRATION:
                    personal = self.cli("observe", "run-unresolved", self.task, run)
                    case, = personal["rows"]
                    self.assertEqual((self.workspace, self.task, run, None),
                                     (personal["workspace"], personal["task"], personal["run"], personal["nextAfter"]))
                    self.assertEqual((run, recovery["dispatch"], recorded["version"]),
                                     (case["job"], case["dispatch"], case["version"]))
                    self.assertEqual(404, self.api("GET", f"{base}/self/unresolved?task={self.task}&run={run}", subject="outsider")[0])
                    witness = self.sql("orchestrix_test", f"""SELECT j.job_id,j.dispatch_id,j.version,e.governance->>'actor'
                        FROM orchestration.scheduled_jobs j JOIN observability.operational_events e
                          ON e.job_id=j.job_id AND e.dispatch_id=j.dispatch_id AND e.governance->>'request'=j.dispatch_id::text
                        WHERE j.job_id='{run}' AND j.state=4 AND e.workspace_id='{self.workspace}' AND e.run_id='{run}'
                          AND e.task_id='{self.task}' AND e.kind='security-decision' AND e.governance->>'rule'='14'
                          AND e.governance->>'outcome'='4' ORDER BY e.sequence DESC LIMIT 1""").stdout.strip()
                    self.assertEqual(f"{run}|{case['dispatch']}|{case['version']}|{self.owner}", witness)
            for claims in ({"iss": "https://invalid.example"}, {"aud": "other"},
                           {"exp": 1, "iat": 0}, {"client_id": "unregistered"}):
                token = self.signed("owner", issuer=issuer, adapter=adapter, overrides=claims)
                with closing(installed.http.client.HTTPSConnection("127.0.0.1", self.web_port, context=self.tls, timeout=6)) as upstream:
                    upstream.request("GET", "/api/v1/identity", headers={"Authorization": "Bearer " + token})
                    response = upstream.getresponse()
                    self.assertEqual(401, response.status)
                    response.read()
            thread = threading.Thread(target=bridge.serve_forever, daemon=True)
            thread.start()
            try:
                public = self.openssl("x509", "-in", str(self.tls_cert), "-pubkey", "-noout")
                der = self.openssl("pkey", "-pubin", "-outform", "DER", data=public)
                data = dict(origin=application_origin, workspace=self.workspace, task=self.task, outsider=self.outsider,
                            journey=journey, recovery=recovery,
                            integrated=bool(INTEGRATION), directoryMaterial=self.directory_material if journey == "directory" else None,
                            generationMaterial=self.generation_material if journey.startswith("engineering-") else None,
                            fundingMaterial=self.funding_material if journey.startswith("funding-") else None,
                            spki=base64.b64encode(hashlib.sha256(der).digest()).decode())
                result = subprocess.run(["node", str(PORTAL / "tools/baseline-journey.mjs")],
                                        input=json.dumps(data), text=True, capture_output=True, timeout=220)
                if result.returncode == 75 and "V061_BROWSER_STARTUP_BLOCKED" in result.stderr:
                    raise BrowserStartupUnavailable("Chromium startup failed. Remaining browser cases stopped.")
                # Print only the failed predicate label so browser data stays out of verification receipts.
                self.assertEqual(0, result.returncode, "Baseline browser returned a failed journey: " +
                                 next((line for line in result.stderr.splitlines() if line.startswith("Journey check: ")), "launch or assertion"))
                return json.loads(result.stdout)
            finally:
                bridge.shutdown()
                thread.join(timeout=10)


class BaselineBootstrap(BaselineFixture):
    log_directory = "v06-1/personal-bootstrap"

    @classmethod
    def prepare_databases(cls):
        module = importlib.util.spec_from_file_location("personal_workspace_acceptance", PORTAL / "tools/personal_workspace_acceptance.py")
        cls.personal_fixture = importlib.util.module_from_spec(module)
        module.loader.exec_module(cls.personal_fixture)
        cls.personal_fixture.prepare(cls)

    def test_integrated_personal_workspace_bootstrap(self):
        self.personal_fixture.exercise(self, installed, BrowserStartupUnavailable)


class BaselinePolicyLifecycle(BaselineBootstrap):
    log_directory = "v06-1/managed-lifecycle"

    def test_integrated_managed_policy_restart_and_rollback(self):
        self.personal_fixture.exercise(self, installed, BrowserStartupUnavailable, managed=True)


class BaselinePublication(BaselineBrowser):
    log_directory = "v06-1/portal-publication"

    @classmethod
    def prepare_databases(cls):
        super().prepare_databases()
        cls.pilot_connection = str(uuid.uuid4())
        catalog = cls.root / "engineering.json"
        settings = json.loads(catalog.read_bytes())
        settings["connection"] = cls.pilot_connection
        catalog.write_text(json.dumps(settings))
        cls.command("dotnet", "publish", str(ROOT / "tests/independent/pilot/SyntheticPilot/SyntheticPilot.csproj"),
                    "-c", "Release", "--no-self-contained", "--disable-build-servers", "-m:1", "-o", str(cls.root / "pilot"))
        cls.remote = cls.root / "synthetic-draft"
        cls.remote.mkdir(mode=0o700)
        cls.launcher = cls.root / "launch-pilot"
        arguments = [cls.tools["dotnet"], str(cls.root / "pilot/SyntheticPilot.dll"), str(catalog), str(cls.remote)]
        cls.launcher.write_text("#!/bin/sh\nexec " + shlex.join(arguments) + "\n")
        cls.launcher.chmod(0o700)

    def start_worker(self, *args, engineering_env=None, **kwargs):
        dotnet = self.tools["dotnet"]
        self.tools["dotnet"] = str(self.launcher)
        try:
            super().start_worker(*args, engineering_env={
                "ORCHESTRIX_MANAGEMENT_PUBLICATION": "enabled", **(engineering_env or {})
            }, **kwargs)
        finally:
            self.tools["dotnet"] = dotnet

    def test_draft_publication_and_recovery(self):
        self.start_worker()
        base = f"/api/v1/workspaces/{self.workspace}"
        source = f"{base}/work-sources/{self.pilot_connection}"
        query = "?container=team/release"
        self.assertEqual(200, self.api("POST", source + "/sync" + query + "&reconcile=true", subject="admin")[0])
        version = self.api("GET", source + query, subject="admin")[1]["version"]
        self.assertEqual(204, self.api("PUT", source + "/mapping" + query +
                                     f"&account=17&verifiedPrincipal={self.owner}&version={version}", subject="admin")[0])
        imported, = [row for row in self.api("GET", base + "/backlog")[1]
                     if row["source"]["connection"] == self.pilot_connection]
        self.task = imported["id"]
        self.stop()
        observed = self.browser_journey("publication", "auth0")
        digest = observed["digest"]
        self.assertRegex(digest, r"^[A-Fa-f0-9]{64}$")
        run = str(uuid.UUID(observed["runs"]["Build"]))
        path = f"{base}/backlog/{self.task}/runs/{run}"
        manifest = self.api("GET", path + "/candidate/publication")[1]
        self.assertEqual(digest, manifest["digest"])
        pull_path = self.remote / "pull.json"
        pull_bytes = pull_path.read_bytes()
        pull, = json.loads(pull_bytes)
        self.assertTrue(pull["draft"])
        self.assertEqual(manifest["manifest"]["git"]["candidateCommit"], pull["head"]["sha"])
        self.assertIn(digest, pull["body"])
        self.assertEqual(["branch.json", "pull.json"], sorted(path.name for path in self.remote.iterdir()))
        self.stop()
        self.start_worker()
        status, recovered = self.api("POST", path + "/candidate/publication/" + digest + "/reconcile")
        self.assertEqual((200, "Published"), (status, recovered["state"]))
        self.assertEqual(pull_bytes, pull_path.read_bytes())
        self.assertEqual("1", self.sql("orchestrix_test", f"""SELECT count(*) FROM orchestration.draft_publication_events
            WHERE digest='{digest}' AND has_receipt""").stdout.strip())
        self.assertIn("dispatches=2", self.state(run))


class BaselineReceipt(BaselineBrowser):
    log_directory = "v06-1/portal-terminal-receipt"

    def test_operator_terminal_receipt(self):
        self.start_worker()
        self.jwt = self.signed
        workspace = f"/api/v1/workspaces/{self.workspace}"
        self.provision_sole_owner(workspace)
        job = str(uuid.uuid4())
        path = f"{workspace}/backlog/{self.task}/runs/{job}"
        self.assertEqual(202, self.api("POST", path + "?mode=Analyze")[0])
        question, = [row for row in self.api("GET", workspace + "/questions")[1] if row["run"] == job]

        # Let exactly this synthetic execution record a provider receipt while preventing settlement.
        guard = "v061_fixture_hold_settlement"
        db = "orchestrix_test"
        self.sql(db, f"""ALTER TABLE observability.governance_archive ADD CONSTRAINT {guard}
            CHECK (job_id <> '{job}' OR kind <> 'settlement')""")
        try:
            answer = {"version": question["version"], "scope": question["scope"],
                      "values": {"acceptance": "regression"}}
            self.assertEqual(204, self.api("POST", f"/api/v1/runs/{job}/clarification/answer", answer)[0])
            deadline = time.monotonic() + 35
            dispatch = ""
            while time.monotonic() < deadline:
                dispatch = self.sql(db, f"""SELECT j.dispatch_id FROM orchestration.scheduled_jobs j
                    JOIN observability.execution_completions e ON e.execution_id=j.dispatch_id
                    WHERE j.job_id='{job}'""").stdout.strip()
                if dispatch:
                    break
                time.sleep(0.15)
            self.assertEqual(str(uuid.UUID(dispatch)), dispatch, "Expected one persisted synthetic dispatch receipt.")
        finally:
            self.stop()
            self.sql(db, f"ALTER TABLE observability.governance_archive DROP CONSTRAINT {guard}")

        observed = self.browser_journey("billing-recovery" if getattr(self,"billing_environment",None) else "recovery", "auth0", recovery={"job": job, "dispatch": dispatch})
        if INTEGRATION:
            self.assertEqual([], self.cli("observe", "run-unresolved", self.task, job)["rows"])
        version = observed["version"]
        self.assertIsInstance(version, int)
        self.assertGreater(version, 0)
        state = self.api("GET", path)[1]["state"]
        self.assertEqual(observed["state"], state)
        self.assertEqual([], [row for row in self.api("GET", workspace + "/reconciliation")[1] if row["job"] == job])
        effect = f"{workspace}/reconciliation/{job}/receipts/{dispatch}?version={version}"
        self.assertEqual(404, self.api("POST", effect, subject="outsider")[0])
        status, replay = self.api("POST", effect)
        self.assertEqual((200, "AlreadyApplied"), (status, replay["status"]))
        ledger = self.sql(db, f"""SELECT governance::text FROM observability.governance_archive
            WHERE kind='settlement' AND job_id='{job}'""").stdout
        settlement, = map(json.loads, ledger.splitlines())
        self.assertEqual((self.owner, 13, 5, 4, 5),
                         tuple(settlement[key] for key in ("actor", "rule", "outcome", "before", "after")))
        if getattr(self,"billing_environment",None):
            intent={"version":1,"operation":dispatch,"workspace":self.workspace,"job":job,
                    "receipt":dispatch,"expectedVersion":version,"reason":"terminal-receipt"}
            billing="/api/v1/platform/billing/reconciliation"
            self.assertIn(self.api("POST",billing,intent,subject="outsider")[0],(403,404))
            command=[self.tools["dotnet"],str(self.root/"cli/OrchestrixCli.dll"),"--loopback-ca",str(self.tls_cert),
                "--origin",f"https://127.0.0.1:{self.web_port}","--token-stdin","--json","platform","billing-reconcile",
                self.workspace,job,dispatch,str(version)]
            cli=subprocess.run(command,input=self.jwt("owner")+"\n",text=True,capture_output=True,cwd=self.root,timeout=15,
                env={"HOME":str(self.root),"PATH":os.defpath})
            self.assertEqual(0,cli.returncode,"Headless billing receipt reconciliation failed")
            self.assertEqual({"status":"AlreadyApplied","state":state},json.loads(cli.stdout)["data"])
            count=self.sql(db,f"SELECT count(*) FROM observability.governance_archive WHERE kind='settlement' AND job_id='{job}'").stdout.strip()
            self.assertEqual("1",count)
        self.assertIn("dispatches=1", self.state(job))
        if getattr(self, "billing_environment", None):
            self.confirmed_recovery = {"job": job, "dispatch": dispatch, "version": version}, state


class BaselineBillingReceipt(BaselineReceipt):
    log_directory = "v06-1/portal-billing-terminal-receipt"

    def test_integrated_terminal_billing_reconciliation(self):
        deployment = str(uuid.uuid4())
        root = self.root / "installation-billing"
        root.mkdir(mode=0o700)
        grants = root / "grants.json"
        with grants.open("xb") as stream:
            os.fchmod(stream.fileno(),0o600)
            stream.write(json.dumps({"version":1,"deployment":deployment,"grants":[{"principal":self.owner,"operation":op}
                for op in ("installation.finance.read","installation.finance.reconcile","installation.recovery.read")]}).encode())
        result = subprocess.run([self.tools["dotnet"],str(self.root/"worker/Orchestrix.Worker.dll"),"installation-grants",
            "activate",str(grants),deployment,"uninitialized",hashlib.sha256(grants.read_bytes()).hexdigest()],
            capture_output=True,timeout=20,cwd=self.root,env={"HOME":str(self.root),"PATH":os.defpath})
        self.assertEqual(0,result.returncode,"Unable to activate disposable billing scope")
        activation = str(uuid.UUID(result.stdout.decode("ascii").strip()))
        self.portal_scopes += " platform:finance:read platform:finance:reconcile platform:recovery:read"
        self.billing_environment={"ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID":deployment,
            "ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE":str(grants)}
        self.test_operator_terminal_receipt()
        from personal_incident_acceptance import exercise
        exercise(self, grants, deployment, activation, *self.confirmed_recovery)


class BaselineCredentials(BaselineBrowser):
    log_directory = "v06-1/provider-credential-references"

    def test_integrated_credential_reference_custody(self):
        from credential_reference_acceptance import exercise
        exercise(self)


class BaselineEngineeringGenerations(BaselineBrowser):
    log_directory = "v06-1/engineering-generations"

    def test_integrated_engineering_generation_restart_and_rollback(self):
        from engineering_generation_acceptance import exercise
        exercise(self)


class BaselineExecution(BaselineBrowser):
    log_directory = "v06-1/execution-profile"

    def test_integrated_execution_profile_parity(self):
        from execution_profile_acceptance import exercise
        exercise(self)


class BaselineFundingAllocations(BaselineBrowser):
    log_directory = "v06-1/funding-allocations"

    def test_integrated_funding_allocation_lifecycle(self):
        from funding_allocation_acceptance import exercise
        exercise(self)


class BaselineRouting(BaselineBrowser):
    log_directory = "v06-1/routing-profile"

    def test_integrated_routing_profile_parity(self):
        from engineering_routing_acceptance import exercise
        exercise(self)


class BaselineHeadless(BaselineFixture):
    def test_headless_with_cli(self):
        self.start_worker()
        base = f"/api/v1/workspaces/{self.workspace}"
        for path in ("/", "/console/user", "/console/registration", "/console/assets/index.js"):
            self.assertEqual(404, self.api("GET", path, subject=None)[0])
        self.assertEqual(200, self.api("GET", "/health/ready", subject=None)[0])
        task = self.api("GET", base + "/backlog/" + self.task)[1]
        self.assertEqual(task, self.cli("task", "show", self.task))
        self.assertEqual(self.api("GET", base + "/balance")[1], self.cli("balance"))
        # Exercise the protected, released business predicates directly in the no-browser lane.
        self.stop()
        self.test_installed_modes_recovery_and_authority()


if __name__ == "__main__":
    lane = sys.argv[1:] or ["headless"]
    if any(name not in {"browser", "individual", "headless", "directory", "bootstrap", "managed", "engineering", "execution", "credentials", "billing", "funding", "routing"} for name in lane):
        raise SystemExit("Choose browser, individual, directory, bootstrap, managed, engineering, execution, credentials, billing, funding, routing or headless")
    if any(chosen in lane for chosen in ("browser", "individual", "directory", "bootstrap", "managed", "engineering", "execution", "credentials", "billing", "funding", "routing")) and os.environ.get("ORCHESTRIX_V061_OWNER_NATIVE") != "1":
        raise SystemExit("Run browser journeys through verify-owner-native.sh in a normal terminal.")
    if INTEGRATION is None:
        require_baseline()
    elif not matches_integration(ROOT, INTEGRATION):
        raise SystemExit("Integrated journeys require the exact clean product with all three source histories.")
    cases = []
    if "individual" in lane and "browser" not in lane:
        cases.append(BaselineBrowser("test_individual_workflow"))
    if "browser" in lane:
        cases.extend(BaselineBrowser(name) for name in ("test_individual_workflow", "test_team_expansion"))
        cases.append(BaselinePublication("test_draft_publication_and_recovery"))
        cases.append(BaselineReceipt("test_operator_terminal_receipt"))
    if any(chosen in lane for chosen in ("directory", "bootstrap", "managed", "engineering", "execution", "credentials", "billing", "funding", "routing")) and INTEGRATION is None:
        raise SystemExit("These journeys require an integrated Worker.")
    if INTEGRATION and ("browser" in lane or "directory" in lane):
        cases.append(BaselineBrowser("test_integrated_directory_onboarding_and_withdrawal"))
    if INTEGRATION and ("browser" in lane or "bootstrap" in lane):
        cases.append(BaselineBootstrap("test_integrated_personal_workspace_bootstrap"))
    if INTEGRATION and ("browser" in lane or "managed" in lane):
        cases.append(BaselinePolicyLifecycle("test_integrated_managed_policy_restart_and_rollback"))
    if INTEGRATION and ("browser" in lane or "engineering" in lane):
        cases.append(BaselineEngineeringGenerations("test_integrated_engineering_generation_restart_and_rollback"))
    if INTEGRATION and ("browser" in lane or "execution" in lane):
        cases.append(BaselineExecution("test_integrated_execution_profile_parity"))
    if INTEGRATION and ("browser" in lane or "credentials" in lane):
        cases.append(BaselineCredentials("test_integrated_credential_reference_custody"))
    if INTEGRATION and ("browser" in lane or "billing" in lane):
        cases.append(BaselineBillingReceipt("test_integrated_terminal_billing_reconciliation"))
    if INTEGRATION and ("browser" in lane or "funding" in lane):
        cases.append(BaselineFundingAllocations("test_integrated_funding_allocation_lifecycle"))
    if INTEGRATION and ("browser" in lane or "routing" in lane):
        cases.append(BaselineRouting("test_integrated_routing_profile_parity"))
    if "headless" in lane:
        cases.append(BaselineHeadless("test_headless_with_cli"))
    result = unittest.TextTestRunner(verbosity=2, resultclass=NativeTestResult).run(unittest.TestSuite(cases))
    raise SystemExit(0 if result.wasSuccessful() and result.testsRun == len(cases) else 1)
