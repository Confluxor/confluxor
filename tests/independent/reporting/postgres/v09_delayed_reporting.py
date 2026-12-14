"""Drive mandatory clarification while a separate production reporting read is blocked."""

from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timedelta, timezone
import hashlib
import importlib.util
import json
from pathlib import Path
import subprocess
import time
import unittest

WORK = Path(__file__).resolve().parents[4]
source = Path(__file__).resolve().parents[2] / "engineering/test_installed_runtime.py"
spec = importlib.util.spec_from_file_location("installed_engineering_fixture", source)
installed = importlib.util.module_from_spec(spec)
spec.loader.exec_module(installed)


class DelayedReporting(installed.InstalledEngineeringWorker):
    log_directory = "v09/delayed-reporting-does-not-block-clarification"

    @classmethod
    def prepare_databases(cls):
        super().prepare_databases()
        cls.stop_database()
        cls.db_ca=cls.root/'db-retry.pem'
        key=cls.root/'db-retry.key'
        cls.openssl('req','-x509','-newkey','rsa:2048','-nodes','-days','1','-subj','/CN=127.0.0.1',
            '-addext','subjectAltName=IP:127.0.0.1','-addext','extendedKeyUsage=serverAuth',
            '-keyout',str(key),'-out',str(cls.db_ca))
        key.chmod(0o600)
        with (cls.data/'postgresql.conf').open('a') as stream:
            stream.write(f"\nssl=on\nssl_cert_file='{cls.db_ca}'\nssl_key_file='{key}'\nssl_min_protocol_version='TLSv1.2'\n")
        hba=cls.data/'pg_hba.conf'
        original=hba.read_text()
        updated='\n'.join('hostssl'+line[4:] if line.startswith('host ') else line
                          for line in original.splitlines())+'\n'
        if updated==original or 'hostssl' not in updated:
            raise RuntimeError('Private PostgreSQL TLS-only authentication preflight differed.')
        hba.write_text(updated)
        cls.start()
        rows=cls.sql('orchestrix_test',"SELECT account_id,scope,coalesce(scope_id,''),resource_kind,capacity FROM accounting.capacity_accounts WHERE scope IN(0,1) ORDER BY scope,resource_kind").stdout.strip().splitlines()
        caps=[]
        for row in rows:
            ident,kind,provider,resource,limit=row.split('|')
            caps.append({'id':ident,'scope':['Global','Provider'][int(kind)],'scopeId':provider or None,
                'resource':{'kind':{5:'OutputTokens',9:'ConcurrentExecutions'}[int(resource)]},'limit':int(limit)})
        assert len(caps)==4
        cls.installation=installed.random_id()
        catalog=cls.root/'engineering.json'
        cls.compute=cls.root/'compute-plan.json'
        cls.compute.write_text(json.dumps({'version':1,'installation':cls.installation,'workspace':cls.workspace,
          'administrator':cls.admin,'catalog':hashlib.sha256(catalog.read_bytes()).hexdigest(),
          'providers':[{'id':'offline-rehearsal','funding':'Local'}],'capacity':caps}))
    def test_clarification_completes_while_reporting_waits(self):
        config=json.loads((WORK/"deploy/reporting/public-settings.example.json").read_text())
        config["workspaces"][0]["workspace"]=self.workspace
        config["workspaces"][0]["humans"][0]["principal"]=self.owner
        profile=self.root/"reporting.json"
        profile.write_text(json.dumps(config))
        self.start_worker(engineering_env={
            "CONFLUXOR_MANAGEMENT_REPORTING_FILE":str(profile),
            "CONFLUXOR_MANAGEMENT_CLARIFICATION_DB":"portable-test-tls",
            "CONFLUXOR_MANAGEMENT_DB_CA_FILE":str(self.db_ca),
            "CONFLUXOR_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID":self.installation,
            "CONFLUXOR_MANAGEMENT_COMPUTE_PROVISIONING_FILE":str(self.compute),
            "CONFLUXOR_MANAGEMENT_COMPUTE_PROVISIONING_SHA256":hashlib.sha256(self.compute.read_bytes()).hexdigest()})
        trust=self.sql("orchestrix_test","SELECT count(*),count(*) FILTER(WHERE s.ssl) FROM pg_stat_activity a LEFT JOIN pg_stat_ssl s USING(pid) WHERE a.application_name='Confluxor Management'").stdout.strip()
        total,secured=map(int,trust.split("|"))
        self.assertGreater(total,0)
        self.assertEqual(total,secured)
        today=datetime.now(timezone.utc).date()
        monday=today-timedelta(days=today.weekday())
        root=f"/api/v1/workspaces/{self.workspace}"
        report=root+"/reports/self?week="+monday.isoformat()
        self.assertEqual(200,self.api("GET",report)[0])
        self.assertEqual(404,self.api("GET",report,subject="outsider")[0])
        run=installed.random_id()
        runpath=f"{root}/backlog/{self.task}/runs/{run}"
        locker=subprocess.Popen([self.tools["psql"],"-X","-qAt","-v","ON_ERROR_STOP=1"],
            env={**self.env,"PGDATABASE":"orchestrix_test","PGAPPNAME":"v09-exact-report-lock"},
            stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE,text=True)
        reader=ThreadPoolExecutor(max_workers=1)
        def status():
            return self.sql("orchestrix_test","SELECT count(*) FROM pg_stat_activity WHERE 'v09-exact-report-lock' = application_name AND state = 'idle in transaction'").stdout.strip()
        try:
            locker.stdin.write("BEGIN; LOCK TABLE observability.reporting_events IN ACCESS EXCLUSIVE MODE;\n")
            locker.stdin.flush()
            start=time.monotonic()
            while status()!="1" and time.monotonic()-start<3:
                time.sleep(.06)
            self.assertEqual("1",status())
            pending=reader.submit(self.api,"GET",report)
            waiting="SELECT count(*) FROM pg_stat_activity WHERE application_name='Confluxor Management' AND wait_event_type='Lock' AND query LIKE '%observability.reporting_events%'"
            start=time.monotonic()
            while self.sql("orchestrix_test",waiting).stdout.strip()!="1" and time.monotonic()-start<3:
                time.sleep(.06)
            self.assertEqual("1",self.sql("orchestrix_test",waiting).stdout.strip())
            status,reply=self.api("POST",runpath+"?mode=Analyze")
            self.assertEqual((202,"Deferred"),(status,reply["status"]))
            question=next(row for row in self.api("GET",root+"/questions")[1] if row["run"]==run)
            self.assertEqual(204,self.api("POST",f"/api/v1/runs/{run}/clarification/answer",
                 dict(version=question["version"],scope=question["scope"],values=dict(acceptance="regression")))[0])
            start=time.monotonic()
            while time.monotonic()-start<4:
                status,job=self.api("GET",runpath)
                if status==200 and job["state"]=="Completed":
                    break
                time.sleep(.08)
            else:
                self.fail("Scoped Analyze did not complete while a report connection independently waited.")
            self.assertFalse(pending.done())
            self.assertEqual("1",self.sql("orchestrix_test",waiting).stdout.strip())
        finally:
            locker.stdin.write("ROLLBACK;\n")
            locker.stdin.close()
            try:
                self.assertEqual(0,locker.wait(timeout=4))
            finally:
                reader.shutdown(wait=True)
                locker.stdout.close()
                locker.stderr.close()
        self.assertEqual((409, None), pending.result(), "Withhold report bytes selected before the scheduler changed.")
        self.assertEqual(200, self.api("GET", report)[0], "A fresh report can read the new scheduler revision.")
        self.stop()


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([DelayedReporting("test_clarification_completes_while_reporting_waits")])


if __name__ == "__main__":
    unittest.main()
