"""Disposable subprocess crash boundaries and independent financial oracles (PostgreSQL 17)."""
from contextlib import ExitStack, contextmanager
from decimal import Decimal
import importlib.util
import json
from pathlib import Path
import select
import signal
import subprocess
import tempfile
import unittest
import uuid

HELPER = Path(__file__).with_name("test_t05_postgresql.py")
spec = importlib.util.spec_from_file_location("recovery_fixture", HELPER)
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)
DB = "orchestrix_test"


def key(family, number):
    return uuid.UUID(fields=(number, family, 1, 0, 0, 0))


class ProcessRecovery(fixture.DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v05/crash-database"

    @classmethod
    def prepare_databases(cls):
        cls.create_database(DB, "orchestrix_test_owner", "orchestrix_test_migrator", "orchestrix_test")
        cls.command("dotnet", "build", str(fixture.ROOT / "tests/independent/recovery/RecoveryChecks.csproj"),
                    "--artifacts-path", str(cls.root / "artifacts"), "--disable-build-servers", "-m:1",
                    "-p:NuGetAudit=true", "-p:NuGetAuditMode=all")
        cls.dll = cls.root / "artifacts/bin/RecoveryChecks/debug/RecoveryChecks.dll"
        for operation in ("migrate", "seed"):
            cls.command("dotnet", str(cls.dll), operation, str(cls.port), "0", "0", data=cls.password+"\n")

    @contextmanager
    def process(self, action, n, worker, *extra):
        cmd = [self.tools["dotnet"], str(self.dll), action, str(self.port), str(n), str(worker), *extra]
        child = subprocess.Popen(cmd,cwd=self.root,env=self.env,stdin=subprocess.PIPE,stdout=subprocess.PIPE,
                                 stderr=subprocess.DEVNULL,bufsize=0)
        try:
            child.stdin.write((self.password + "\n").encode())
            yield child
        finally:
            try:
                if child.poll() is None:
                    child.kill()
                child.wait(timeout=10)
            except (OSError, subprocess.TimeoutExpired) as exc:
                # Preserve the fixture directory when the owned process might still be using it.
                failure = fixture.pg.PrerequisiteError("cleanup-failure", "Fixture worker shutdown is unconfirmed")
                type(self).bootstrap_stop_failure = failure
                raise failure from exc
            finally:
                child.stdin.close()
                child.stdout.close()

    def marker(self, child):
        ready, _, _ = select.select([child.stdout], [], [], 30)
        self.assertTrue(ready, "owned fixture subprocess did not reach the expected boundary")
        value = child.stdout.readline(80).decode("ascii", errors="replace").strip()
        self.assertTrue(value in ("ready","boundary","Applied","Deferred","AlreadyApplied","Denied","Conflict"),
                        "missing or invalid fixture marker")
        return value

    def claims(self, jobs):
        with ExitStack() as children:
            processes = [children.enter_context(self.process("claim", job, w)) for w,job in enumerate(jobs)]
            for child in processes:
                self.assertEqual("ready",self.marker(child))
            for child in processes:
                child.stdin.write(b"go\n")
            results = [self.marker(child) for child in processes]
            for child in processes:
                self.assertEqual(0,child.wait(timeout=30))
            self.assertEqual(1,results.count("Applied"))
            winner = results.index("Applied")
            return jobs[winner],winner

    def run_probe(self, action, n, worker, *extra):
        with self.process(action,n,worker,*extra) as child:
            child.stdin.close()
            self.assertEqual(0,child.wait(timeout=30), f"fixture {action}")

    def interrupt(self, action, job, worker, *extra):
        with self.process(action,job,worker,*extra) as child:
            if action == "interrupted-settle":
                self.assertEqual("Applied",self.marker(child))
            self.assertEqual("boundary",self.marker(child))
            if action == "interrupted-claim":
                result = self.sql("postgres", """
                    SELECT count(*) FROM pg_stat_activity WHERE application_name='orchestrix-recovery-fixture'
                    AND datname='orchestrix_test' AND state='idle in transaction'
                    """)
                self.assertEqual("1",result.stdout.strip())
            child.kill()
            self.assertEqual(-signal.SIGKILL,child.wait(timeout=10))
        self.completed.append(action)

    def funds(self, family, identity):
        result = self.sql(DB,f"SELECT reserved,consumed FROM accounting.capacity_accounts WHERE account_id='{key(family,identity)}'")
        return tuple(map(Decimal,result.stdout.strip().split("|")))

    def test_contended_admission_and_crash_boundaries(self):
        archive = fixture.ROOT / "diagnostics/v05"
        archive.mkdir(parents=True,exist_ok=True)
        receipt = Path(tempfile.mkdtemp(prefix="crash-",dir=archive)) / "summary.json"
        self.completed = []
        report = {"passed":False,"completedBoundaries":self.completed,
                  "revision":subprocess.check_output(["git","rev-parse","HEAD"],cwd=fixture.ROOT,text=True).strip(),
                  "dirty":bool(subprocess.check_output(["git","status","--porcelain"],cwd=fixture.ROOT))}
        try:
            self.exercise()
            report["passed"] = True
        finally:
            receipt.write_text(json.dumps(report,indent=2)+"\n")
            print(receipt.relative_to(fixture.ROOT))

    def exercise(self):
        self.interrupt("interrupted-claim",0,0)
        self.assertEqual((0,0),self.funds(7,1))
        self.assertEqual("0|0",self.sql(DB,f"SELECT claims,state FROM orchestration.scheduled_jobs WHERE job_id='{key(1,0)}'").stdout.strip())
        # Same job, two tokens and two independent processes.
        job,worker = self.claims([0,0])
        self.assertEqual((30,0),self.funds(7,1))
        self.run_probe("cancel",job,worker)
        self.assertEqual((0,0),self.funds(7,1))
        self.completed.append("contended-same-job")

        # Only the global prepaid ceiling binds for 4/5. Only the member allowance binds for 6/8.
        for jobs, account in (([4,5],(18,0)),([6,8],(6,0))):
            job,worker = self.claims(jobs)
            self.assertEqual((30,0),self.funds(*account))
            self.run_probe("cancel",job,worker)
            self.assertEqual((0,0),self.funds(*account))
        self.completed.extend(["shared-global-prepaid-ceiling","member-ceiling"])

        # The provider's USD 50 limit is shared by distinct tenants, each with its own USD 50 grant.
        job,worker = self.claims([1,2])
        self.assertEqual((30,0),self.funds(7,1))
        self.assertEqual((30,0),self.funds(6,job%2))
        self.assertEqual((0,0),self.funds(6,1-job%2))
        self.interrupt("effect",job,worker)
        self.run_probe("inspect-replay",job,worker)
        self.run_probe("cancel",job,worker)
        self.run_probe("unknown",job,worker)
        self.assertEqual((30,0),self.funds(6,job%2))
        # The receiver records every invocation without deduplication. Use its independently
        # observed amount as the recovery evidence after the worker lost its response.
        charges = (self.root / "fixture-effects.log").read_text().splitlines()
        self.assertEqual([f"{job} 12"],charges)
        amount = charges[0].split()[1]
        self.interrupt("interrupted-settle",job,worker,amount)
        with self.process("settle",job,worker,amount) as first, self.process("settle",job,worker,amount) as second:
            for child in (first,second):
                self.assertEqual("AlreadyApplied", self.marker(child))
                self.assertEqual(0,child.wait(timeout=30))
        self.run_probe("fence",job,worker)
        self.assertEqual((0,12),self.funds(7,1))
        self.assertEqual((0,12),self.funds(6,job%2))
        self.assertEqual((0,0),self.funds(6,1-job%2))
        self.completed.append("concurrent-replay-after-settlement-commit")

        # Kill a second child after durable intent and before sending the external operation.
        other,owner = self.claims([3])
        self.interrupt("intent",other,owner)
        self.run_probe("inspect-replay",other,owner)
        self.run_probe("cancel",other,owner)
        self.run_probe("unknown",other,owner)
        self.assertEqual((30,12),self.funds(7,1))
        observed = (self.root / "fixture-effects.log").read_text().splitlines()
        self.assertFalse(any(line.startswith(f"{other} ") for line in observed))
        self.run_probe("settle",other,owner,"0")
        self.assertEqual((0,12),self.funds(7,1))
        self.assertEqual(charges,(self.root / "fixture-effects.log").read_text().splitlines())

        # Independent database restart and read of aggregate balances, evidence and projections.
        type(self).stop_database()
        type(self).start()
        self.assertEqual((0,12),self.funds(7,0))
        for index in (job,other):
            self.assertEqual("2",self.sql(DB,f"SELECT count(*) FROM accounting.settlement_events WHERE job_id='{key(1,index)}'").stdout.strip())
            self.assertEqual("2",self.sql(DB,f"SELECT count(*) FROM observability.operational_events WHERE kind='settlement' AND job_id='{key(1,index)}' AND workspace_id='{key(10,index%2)}'").stdout.strip())
        self.completed.append("database-restart-verified")


if __name__=="__main__":
    unittest.main()
