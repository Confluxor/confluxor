"""Exercise the stock epoch cutover against two real, fixture-owned PostgreSQL 17 runtime roles."""
import hashlib
import importlib.util
import os
from pathlib import Path
import pwd
import re
import secrets
import select
import subprocess
import sys
import unittest

ROOT = Path(__file__).resolve().parents[4]
sys.path.insert(0, str(ROOT / "tests/independent/persistence"))
from test_t05_postgresql import DisposablePostgreSqlFixture

spec = importlib.util.spec_from_file_location("login_cutover", ROOT / "deploy/recovery/postgres-login-cutover.py")
cutover = importlib.util.module_from_spec(spec)
spec.loader.exec_module(cutover)


class NativeLogin(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v06/epoch-native-login"
    extra_tools = ("openssl",)

    @classmethod
    def prepare_databases(cls):
        cls.operator = pwd.getpwuid(os.geteuid()).pw_name
        if not re.fullmatch(r"[a-z_][a-z0-9_-]{0,62}", cls.operator):
            raise RuntimeError("Fixture requires a supported local peer identity")
        hba = cls.data / "pg_hba.conf"
        hba.write_text("local all t05_fixture_admin peer map=orx_native_operator\n" + hba.read_text())
        with (cls.data / "pg_ident.conf").open("a") as stream:
            stream.write(f"\norx_native_operator {cls.operator} t05_fixture_admin\n")
        # Use a short authentication window only on the fixture's new database.
        with (cls.data / "postgresql.conf").open("a") as stream:
            stream.write("\nauthentication_timeout='3s'\n")
            stream.write("ssl=on\nssl_min_protocol_version='TLSv1.3'\n")
        for version in ("first","second"):
            ca=cls.root/(version+".pem")
            cls.command("openssl","req","-x509","-newkey","rsa:2048","-nodes","-days","2","-subj","/CN=fixture-"+version,
                        "-addext","basicConstraints=critical,CA:TRUE","-out",str(ca),"-keyout",str(cls.root/(version+".key")))
        cls.command("openssl","req","-new","-newkey","rsa:2048","-nodes","-subj","/CN=fixture","-keyout",str(cls.data/"server.key"),
                    "-out",str(cls.root/"server.csr"))
        (cls.data/"server.key").chmod(0o600)
        (cls.root/"extensions").write_text("basicConstraints=CA:FALSE\nextendedKeyUsage=serverAuth\nsubjectAltName=IP:127.0.0.1\n")
        for version in ("first","second"):
            cls.command("openssl","x509","-req","-in",str(cls.root/"server.csr"),"-CA",str(cls.root/(version+".pem")),
                "-CAkey",str(cls.root/(version+".key")),"-set_serial","11","-days","1","-extfile",str(cls.root/"extensions"),
                "-out",str(cls.root/(version+"-server.pem")))
        (cls.data/"server.crt").write_bytes((cls.root/"first-server.pem").read_bytes())
        cls.stop_database()
        cls.start()
        for database, role in (("engineering_orchestrator_test","orchestrator_test"),("orchestrix_test","orchestrix_test")):
            cls.create_database(database, role+"_owner", role+"_migrator", role)
        project=Path(__file__).with_name("driver")/"NativeCheckout.csproj"
        cls.command("dotnet","build","-m:1","-c","Release",str(project),"--artifacts-path",str(cls.root/"managed"))
        cls.driver=cls.root/"managed/bin/NativeCheckout/release/Orchestrix.Workflows.Tests.dll"
        cls.psql = Path(cls.tools["psql"]).resolve(strict=True)
        with cls.psql.open("rb") as stream:
            cls.psql_pin = hashlib.file_digest(stream,"sha256").hexdigest()

    def exercise(self, database, role):
        def scalar(sql):
            return self.sql(database,sql).stdout.strip()
        lineage="portable" if database=="orchestrix_test" else "legacy"
        def checkout(password,trust,code=0,action="checkout"):
            self.command("dotnet",str(self.driver),action,lineage,str(self.port),str(self.root/(trust+".pem")),
                         data=password+"\n",expected=code)
        checkout(self.password,"first",action="migrate")
        before, after = secrets.token_hex(16), secrets.token_hex(16)
        first, second = secrets.token_hex(32), secrets.token_hex(32)
        for version,password in ((before,first),(after,second)):
            # All secrets and staging roles are synthetic and confined to this cluster.
            self.sql(database,f"CREATE ROLE orx_cred_{version} NOLOGIN PASSWORD '{password}'")
        def stage(version):
            scalar(f"""DO $stage$ DECLARE verifier text;
                BEGIN SELECT rolpassword INTO STRICT verifier FROM pg_authid WHERE rolname='orx_cred_{version}';
                EXECUTE format('ALTER ROLE %I PASSWORD %L','{role}',verifier); END $stage$;""")
        stage(before)
        def runtime(password, query):
            return subprocess.run([str(self.psql),"-X","-qAtw","-v","ON_ERROR_STOP=1","-h","127.0.0.1","-p",str(self.port),
                                   "-U",role,"-d",database,"-c",query],env={**self.env,"PGPASSWORD":password,"PGCONNECT_TIMEOUT":"3"},
                                  capture_output=True,text=True,timeout=8)
        self.assertEqual("t",runtime(first,"SELECT current_user=session_user").stdout.strip())
        self.assertNotEqual(0,runtime(second,"SELECT 1").returncode)
        checkout(first,"first")
        checkout(second,"first",4)
        checkout(first,"second",5)
        folder=self.root/("epoch-"+role)
        folder.mkdir(mode=0o700)
        pin=lambda v: hashlib.sha256(cutover.reference(database,role,v)).hexdigest()
        state={"version":1,"generation":2,"phase":"fenced","artifacts":{"postgres-login":pin(after)},
               "priorArtifacts":{"postgres-login":pin(before)},"approval":"1"*64,"proof":None}
        cutover.rotation.write_json(folder/"credential-epoch.json",state)
        plan={"version":1,"operation":"postgres-login-cutover","epoch":cutover.epoch.seal(state),
              "cluster":scalar("SELECT system_identifier::text FROM pg_control_system()"),"database":database,
              "databaseOid":int(scalar("SELECT oid FROM pg_database WHERE datname=current_database()")),"role":role,
              "roleOid":int(scalar(f"SELECT oid FROM pg_roles WHERE rolname='{role}'")),"priorVersion":before,"nextVersion":after,
              "priorStageOid":int(scalar(f"SELECT oid FROM pg_roles WHERE rolname='orx_cred_{before}'")),
              "nextStageOid":int(scalar(f"SELECT oid FROM pg_roles WHERE rolname='orx_cred_{after}'")),"admin":"t05_fixture_admin",
              "peer":self.operator,"operatorOsUser":self.operator,"socket":str(self.socket),"port":self.port,
              "psql":str(self.psql),"psqlSha256":self.psql_pin}
        for direction,current,target,target_version in (("activate",first,second,after),("rollback",second,first,before)):
            approval=folder/(direction+".json")
            cutover.rotation.write_json(approval,dict(plan,direction=direction))
            pin_approval=hashlib.sha256(approval.read_bytes()).hexdigest()
            def transition(apply=cutover.execute):
                return cutover.operate(folder,approval,pin_approval,apply=apply)
            def lose(selected):
                def execute(binding,phase):
                    cutover.execute(binding,phase)
                    if phase==selected:raise ConnectionError("Synthetic loss after actual psql phase acknowledgement")
                return execute
            with subprocess.Popen([str(self.psql),"-X","-qAtw","-v","ON_ERROR_STOP=1","-h","127.0.0.1","-p",str(self.port),
                                   "-U",role,"-d",database],env={**self.env,"PGPASSWORD":current},text=True,
                                  stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL) as held:
                try:
                    held.stdin.write("SELECT pg_backend_pid();\nSELECT pg_sleep(45);\n");held.stdin.flush()
                    self.assertTrue(select.select([held.stdout],[],[],8)[0],"Runtime did not report a physical backend")
                    pid=int(held.stdout.readline().strip())
                    self.assertEqual(str(pid),scalar(f"SELECT pid FROM pg_stat_activity WHERE pid={pid} AND usename='{role}'"))
                    with self.assertRaises(ConnectionError): transition(lose("withdraw"))
                    self.assertNotEqual(0,held.wait(timeout=8))
                    self.assertEqual("0",scalar(f"SELECT count(*) FROM pg_stat_activity WHERE pid={pid} AND usename='{role}'"))
                finally:
                    if held.poll() is None:held.terminate();held.wait(timeout=8)
            self.assertEqual("f",scalar(f"SELECT rolcanlogin FROM pg_roles WHERE rolname='{role}'"))
            witness = self.command("psql","-X","-qAtw","-h","127.0.0.1","-p",str(self.port),"-U",role+"_migrator","-d",database,
                "-c","SELECT current_user=session_user AND EXISTS(SELECT FROM pg_stat_ssl WHERE pid=pg_backend_pid() AND ssl AND version='TLSv1.3')",
                env={**self.env,"PGSSLMODE":"verify-full","PGSSLROOTCERT":str(self.root/"first.pem"),"PGPASSWORD":self.password})
            self.assertEqual("t",witness.stdout.strip(),"Independent fixture login must succeed on the same TLS endpoint")
            for denied_password in (current,target):
                denial = self.command("dotnet",str(self.driver),"checkout",lineage,str(self.port),str(self.root/"first.pem"),
                                      data=denied_password+"\n",expected=None)
                self.assertIn(denial.returncode,(4,6),"Only PostgreSQL SQLSTATE 28P01 or 28000 proves login refusal")
            with self.assertRaises(cutover.ReplacementPending):transition()
            with self.assertRaises(ValueError):cutover.epoch.require_completed_login_cutover(folder,state,direction)
            stage(target_version)
            with self.assertRaises(ConnectionError):transition(lose("replace"))
            with self.assertRaises(ConnectionError):transition(lose("admit"))
            receipt=transition()
            self.assertEqual(3,receipt["confirmed"])
            self.assertEqual(receipt,transition())
            cutover.epoch.require_completed_login_cutover(folder,state,direction)
            self.assertEqual("t",runtime(target,"SELECT current_user=session_user").stdout.strip())
            self.assertNotEqual(0,runtime(current,"SELECT 1").returncode)
            checkout(target,"first")
            checkout(current,"first",4)
        # Independent trust-only transition on this fixture's TLS endpoint. The
        # password stays fixed while the unrelated root and leaf replace the old chain.
        def switch_authority(version):
            self.stop_database()
            (self.data/"server.crt").write_bytes((self.root/(version+"-server.pem")).read_bytes())
            self.start()
        def retire_pooled_connection(old, new):
            with subprocess.Popen(["dotnet", str(self.driver), "hold", lineage, str(self.port),
                                   str(self.root / (old + ".pem"))], env=self.env, text=True,
                                  stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL) as held:
                try:
                    held.stdin.write(first + "\n")
                    held.stdin.flush()
                    self.assertTrue(select.select([held.stdout], [], [], 12)[0], "Npgsql did not report its old TLS backend")
                    pid = int(held.stdout.readline())
                    started = scalar(f"SELECT backend_start FROM pg_stat_activity WHERE pid={pid} AND usename='{role}'")
                    self.assertTrue(started)
                    switch_authority(new)
                    held.stdin.write("verify closed\n")
                    held.stdin.flush()
                    self.assertEqual(0, held.wait(timeout=12), "The original authenticated connection could still execute")
                    self.assertEqual("0", scalar(f"SELECT count(*) FROM pg_stat_activity WHERE pid={pid} " +
                                     f"AND backend_start='{started}'::timestamptz AND usename='{role}'"))
                finally:
                    if held.poll() is None:
                        held.terminate()
                        held.wait(timeout=8)
        try:
            retire_pooled_connection("first", "second")
            checkout(first,"first",5)
            checkout(first,"second")
        except BaseException:
            # Reestablish the initial certificate for the next lineage only after a failure.
            switch_authority("first")
            raise
        retire_pooled_connection("second", "first")
        checkout(first,"second",5)
        checkout(first,"first")
        self.trust_reload(database,role,lineage,first)

    def trust_reload(self,database,role,lineage,password):
        module = importlib.util.spec_from_file_location("orchestrix_fixture_trust_reload", Path(__file__).with_name("trust_reload.py"))
        procedure = importlib.util.module_from_spec(module)
        module.loader.exec_module(procedure)
        procedure.exercise_trust_reload(self,cutover,database,role,lineage,password)

    def test_legacy_physical_withdrawal_interrupted_activation_and_rollback(self):
        self.exercise("engineering_orchestrator_test","orchestrator_test")

    def test_portable_physical_withdrawal_interrupted_activation_and_rollback(self):
        self.exercise("orchestrix_test","orchestrix_test")


if __name__=="__main__":
    unittest.main()
