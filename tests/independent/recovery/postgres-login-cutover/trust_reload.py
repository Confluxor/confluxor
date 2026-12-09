"""Qualify the enrolled Worker pool and coordinator without restarting the fixture's database."""
from contextlib import ExitStack
from hashlib import sha256
from types import SimpleNamespace
import json
import os
import select
import signal
import subprocess
import time


def exercise_trust_reload(fixture, cutover, database, role, lineage, password):
    root = fixture.root / ("trust-epoch-" + lineage)
    root.mkdir(mode=0o700)
    marker = root / "credential-epoch.json"
    roots = {name: sha256((fixture.root / (name + ".pem")).read_bytes()).hexdigest() for name in ("first","second")}
    scalar = lambda sql: fixture.sql(database, sql).stdout.strip()
    postmaster = scalar("SELECT pg_postmaster_start_time()")
    epoch = cutover.epoch

    def driver(name):
        return fixture.command("dotnet", str(fixture.driver), "checkout", lineage, str(fixture.port),
                               str(fixture.root / (name + ".pem")), data=password+"\n", expected=None).returncode

    def declaration(label, value):
        path = root / (label + ".json")
        cutover.rotation.write_json(path,value)
        return path, sha256(path.read_bytes()).hexdigest()

    def transition(operation, prior, generation, name, observation=None):
        proof = pin = None
        if observation is not None:
            evidence = sha256(json.dumps(observation,sort_keys=True).encode()).hexdigest()
            proof,pin = declaration(f"proof-{generation}-{operation}",{
                "version":1,"generation":generation,"backends":{"postgres-trust":{
                    "artifact":roots[name],"observation":evidence,"checks":{
                    "oldRootDenied":observation["oldRootExit"]==5,
                    "formerPhysicalSessionsAbsent":observation["remaining"]==0,
                    "newVerifyFullVerified":observation["newRootExit"]==0}}}})
        approval,approved = declaration(f"approval-{generation}-{operation}",{
            "version":1,"operation":operation,"prior":epoch.seal(prior) if prior else None,
            "generation":generation,"artifacts":{"postgres-trust":roots[name]},"proof":pin})
        return epoch.operate(SimpleNamespace(root=root,approval=approval,approval_sha256=approved,proof=proof,operation=operation))

    def scoped_sessions():
        # The fixture owns this database/role and both test applications.
        sql = ("SELECT pid,(extract(epoch FROM backend_start)*1000000)::bigint FROM pg_stat_activity WHERE datname=current_database() AND usename='" + role +
               "' AND application_name IN ('Orchestrix fixture trust owned','Orchestrix fixture trust standby') ORDER BY pid")
        return [tuple(map(int,line.split("|"))) for line in scalar(sql).splitlines()]

    def survivors(sessions):
        # A former backend must disappear even if its application_name changed during a reset.
        keys=",".join(f"({pid},{started})" for pid,started in sessions)
        return int(scalar("SELECT count(*) FROM pg_stat_activity p JOIN (VALUES "+keys+
                          ") AS old(pid,started) ON old.pid=p.pid AND "
                          "old.started=(extract(epoch FROM p.backend_start)*1000000)::bigint"))

    def line(proc,expected):
        fixture.assertTrue(select.select([proc.stdout],[],[],12)[0], "Owned checkout driver response timed out")
        fixture.assertEqual(expected,proc.stdout.readline().strip())

    def tell(proc,value):
        proc.stdin.write(value+"\n")
        proc.stdin.flush()

    def start(stack,action,trust):
        env = {**fixture.env,"ORX_FIXTURE_EPOCH":str(marker),"ORX_FIXTURE_EPOCH_SHA256":sha256(marker.read_bytes()).hexdigest()}
        proc = subprocess.Popen([fixture.tools["dotnet"],str(fixture.driver),action,lineage,str(fixture.port),str(fixture.root/(trust+".pem"))],
                                env=env,stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,text=True)
        def finish():
            if proc.poll() is None:
                proc.terminate()
            proc.wait(timeout=8)
            proc.stdin.close(); proc.stdout.close()
        stack.callback(finish)
        tell(proc,password)
        line(proc,"checkout held" if action=="owned" else "returned")
        return proc

    def reload_certificate(name):
        next_leaf=fixture.data/"server.crt.next"
        next_leaf.write_bytes((fixture.root/(name+"-server.pem")).read_bytes())
        os.replace(next_leaf,fixture.data/"server.crt")
        if fixture.server is None or fixture.server.poll() is not None:
            raise RuntimeError("The fixture does not own a running postmaster")
        fixture.server.send_signal(signal.SIGHUP)
        end=time.monotonic()+8
        while True:
            code=driver(name)
            fixture.assertIn(code,(0,5),"Only peer-trust refusal is expected while the certificate reloads")
            if code==0: break
            if time.monotonic()>=end: raise TimeoutError("Certificate reload did not complete")
            time.sleep(0.05)
        fixture.assertEqual(postmaster,scalar("SELECT pg_postmaster_start_time()"),"Trust qualification must preserve the same server")

    fixture.assertEqual([],scoped_sessions())
    first_good,second_refused=driver("first"),driver("second")
    fixture.assertEqual((0,5),(first_good,second_refused))
    active=transition("initialize",None,1,"first",{"oldRootExit":second_refused,"newRootExit":first_good,"remaining":0,"postmaster":postmaster})
    retired=[]
    with ExitStack() as children:
        try:
            for gen,old,new in [(2,"first","second"),(3,"second","first")]:
                idle=start(children,"standby",old)
                busy=start(children,"owned",old)
                old_sessions=scoped_sessions()
                fixture.assertEqual(2,len(old_sessions),"Both independent Npgsql data sources must own a real physical session")
                with fixture.assertRaises(BlockingIOError):
                    transition("fence",active,gen,new)
                fixture.assertEqual(active,cutover.storage.load(marker))
                tell(busy,"release checkout")
                line(busy,"returned")
                fixture.assertEqual(old_sessions,scoped_sessions(),"The same two physical backends must still be pooled before the fence")
                fenced=transition("fence",active,gen,new)
                for proc in (busy,idle):
                    tell(proc,"observe fence")
                    line(proc,"retired")
                end=time.monotonic()+8
                while survivors(old_sessions) and time.monotonic()<end: time.sleep(0.05)
                remaining=survivors(old_sessions)
                fixture.assertEqual(0,remaining,"The source-owned old physical backends must disappear without restarting PostgreSQL")
                reload_certificate(new)
                denied,admitted=driver(old),driver(new)
                fixture.assertEqual((5,0),(denied,admitted),"VerifyFull must reject only the displaced trust root")
                actual={"oldRootExit":denied,"newRootExit":admitted,"remaining":remaining,
                        "formerPhysical":old_sessions,"samePostmaster":postmaster}
                active=transition("activate",fenced,gen,new,actual)
                retired.extend((busy,idle))
            for proc in retired:
                tell(proc,"finish")
                fixture.assertEqual(0,proc.wait(timeout=8),"Old process must stay fenced after original root bytes are restored")
        finally:
            reload_certificate("first")
