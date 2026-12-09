"""Verify the stock Npgsql checkout and POSIX epoch lock before database credentials can be sent."""
import hashlib
import importlib.util
import os
from pathlib import Path
import select
import shutil
import socket
import subprocess
import tempfile
import unittest

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[3]
spec = importlib.util.spec_from_file_location("checkout_epoch", ROOT/"deploy/recovery/credential-epoch.py")
epoch = importlib.util.module_from_spec(spec)
spec.loader.exec_module(epoch)


class EnrolledCheckout(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temp = tempfile.TemporaryDirectory(prefix="orx-npgsql-checkout-",dir=os.path.realpath(tempfile.gettempdir()))
        cls.addClassCleanup(cls.temp.cleanup)
        cls.root = Path(cls.temp.name)
        cls.dotnet = shutil.which("dotnet")
        openssl = shutil.which("openssl")
        if not openssl or not cls.dotnet:
            raise RuntimeError("Managed runtime and certificate fixture generator required")
        subprocess.run([cls.dotnet,"build","-m:1","-c","Release",str(HERE/"driver/NativeCheckout.csproj"),
                        "--artifacts-path",str(cls.root/"managed")],check=True,capture_output=True,timeout=240)
        cls.driver=cls.root/"managed/bin/NativeCheckout/release/Orchestrix.Workflows.Tests.dll"
        cls.pem=cls.root/"fixture.pem"
        subprocess.run([openssl,"req","-x509","-newkey","rsa:2048","-nodes","-days","1","-subj","/CN=test-root",
                        "-out",str(cls.pem),"-keyout",str(cls.root/"fixture.key")],check=True,capture_output=True,timeout=20)

    def exercise(self,lineage):
        folder=self.root/lineage
        folder.mkdir(mode=0o700)
        marker=folder/"credential-epoch.json"
        artifact=hashlib.sha256(self.pem.read_bytes()).hexdigest()
        active={"version":1,"generation":1,"phase":"active","artifacts":{"postgres-trust":artifact}}
        with epoch.rotation.rotation_lock(folder):
            epoch.rotation.write_json(marker,active)
        env={**os.environ,"ORX_FIXTURE_EPOCH":str(marker),"ORX_FIXTURE_EPOCH_SHA256":hashlib.sha256(marker.read_bytes()).hexdigest()}
        def line(proc,expected):
            self.assertTrue(select.select([proc.stdout],[],[],12)[0],"Owned child response timed out")
            self.assertEqual(expected,proc.stdout.readline().strip())
        with socket.socket() as listener:
            listener.bind(("127.0.0.1",0)); listener.listen(1); listener.settimeout(10)
            command=[self.dotnet,str(self.driver),"handshake",lineage,str(listener.getsockname()[1]),str(self.pem)]
            with subprocess.Popen(command,env=env,text=True,stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL) as proc:
                try:
                    proc.stdin.write("a"*64+"\n");proc.stdin.flush()
                    peer,_=listener.accept()
                    with peer:
                        peer.settimeout(5)
                        with peer.makefile("rb") as wire:
                            self.assertEqual(bytes.fromhex("0000000804d2162f"),wire.read(8),"Npgsql attempted its pre-authentication TLS negotiation")
                            with self.assertRaises(BlockingIOError),epoch.rotation.rotation_lock(folder):
                                self.fail("Credential cutover overlapped the actual Npgsql checkout")
                    line(proc,"failed checkout released")
                    with epoch.rotation.rotation_lock(folder):
                        epoch.rotation.write_json(marker,{**active,"phase":"fenced","generation":2})
                    proc.stdin.write("observe fence\n");proc.stdin.flush()
                    line(proc,"retired")
                    with epoch.rotation.rotation_lock(folder):
                        epoch.rotation.write_json(marker,{**active,"generation":3})
                    proc.stdin.write("finish\n");proc.stdin.flush()
                    self.assertEqual(0,proc.wait(timeout=10),"Retired source revived after restoring its original trust root")
                    listener.settimeout(.2)
                    with self.assertRaises(TimeoutError): listener.accept()
                finally:
                    if proc.poll() is None: proc.terminate();proc.wait(timeout=5)

    def test_legacy_guarded_checkout(self):
        self.exercise("legacy")

    def test_portable_guarded_checkout(self):
        self.exercise("portable")


if __name__=="__main__":
    unittest.main()
