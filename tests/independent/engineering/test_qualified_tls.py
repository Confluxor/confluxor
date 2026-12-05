"""Real TLS provider contracts with a disposable loopback server, private trust and in-memory scheduling."""
import base64
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
import uuid

ROOT = Path(__file__).resolve().parents[3]
spec = importlib.util.spec_from_file_location("qualified_runtime", Path(__file__).with_name("qualified_runtime.py"))
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)


class QualifiedHttpsProfiles(unittest.TestCase):
    def test_stock_https_four_profiles(self):
        with tempfile.TemporaryDirectory(prefix="orchestrix-https-") as temporary:
            self.root = Path(temporary).resolve()
            tools = {name: shutil.which(name) for name in ("git", "openssl", "dotnet")}
            self.assertTrue(all(tools.values()), "Git, OpenSSL and the .NET 10 SDK are required.")
            self.workspace, self.owner, self.source_task = (str(uuid.uuid4()) for _ in range(3))
            self.source_path = "src/interval.py"
            self.function = "in_window_" + uuid.uuid4().hex[:10]
            before = f"def {self.function}(value, lower, upper):\n    return lower < value < upper\n"
            self.after = before.replace("lower <", "lower <=")
            project = ROOT / "tests/Orchestrix.Workflows.Tests"
            subprocess.run([tools["dotnet"], "build", str(project), "-m:1", "--nologo"], cwd=ROOT, check=True,
                           stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=150)
            binary = project / "bin/Debug/net10.0/Orchestrix.Workflows.Tests.dll"
            isolated = {"PATH":os.defpath, "HOME":str(self.root), "GIT_CONFIG_GLOBAL":os.devnull,
                        "GIT_CONFIG_NOSYSTEM":"1", "GIT_ALLOW_PROTOCOL":"file", "DOTNET_CLI_TELEMETRY_OPTOUT":"1"}
            def git(*args):
                return subprocess.check_output([tools["git"], *args], env=isolated, cwd=self.root, text=True,
                                               stderr=subprocess.PIPE).strip()
            git("init", "-q", "--template=", "work")
            source = self.root / "work" / self.source_path
            source.parent.mkdir()
            source.write_text(before)
            git("-C", "work", "add", self.source_path)
            git("-C", "work", "-c", "user.name=fixture", "-c", "user.email=fixture@example.invalid", "commit", "-qm", "fixture")
            git("clone", "--bare", "--no-local", "work", "source.git")
            self.base = git("--git-dir", "source.git", "rev-parse", "HEAD")
            artifacts = self.root / "outputs"
            artifacts.mkdir(mode=0o700)
            self.base_catalog = json.loads((ROOT / "deploy/engineering/catalog.example.json").read_text())
            self.base_catalog.update(workspace=self.workspace, connection=str(uuid.uuid4()), gitExecutable=tools["git"],
                bareRepository=str(self.root/"source.git"), baseRevision=self.base, outputDirectory=str(artifacts))
            (self.root/"engineering.json").write_text(json.dumps(self.base_catalog))
            def openssl(*args, data=None):
                return subprocess.run([tools["openssl"], *args], input=data, stdout=subprocess.PIPE,
                    stderr=subprocess.PIPE, env=isolated, cwd=self.root, check=True, timeout=10).stdout
            self.openssl = openssl
            def execute(case, catalog, env, run):
                endpoints = [json.loads(base64.b64decode(json.loads(Path(path).read_text())["payload"]))["endpoint"]
                             for path in json.loads(catalog.read_text())["gateways"]["evidenceFiles"]]
                self.assertEqual(len(endpoints), len(set(endpoints)))
                probe = os.environ.get("ORCHESTRIX_TEST_TELEMETRY_PROBE")
                arguments = ["--qualified-telemetry", probe] if probe in ("on", "off") else ["--qualified-https"]
                result = subprocess.run([tools["dotnet"], str(binary), *arguments, str(catalog),
                    env["ORCHESTRIX_ENGINEERING_GATEWAY_TRUST_KEY"], ",".join(endpoints)], env={**isolated, **env},
                    cwd=self.root, text=True, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=80)
                self.assertEqual(0, result.returncode, result.stderr)
                if probe in ("on", "off"):
                    print("v04-profile " + json.dumps(json.loads(result.stderr)))
                return json.loads(result.stdout)
            def check_peer(key, anchor, evidence, endpoint):
                wrong_cert = self.root/"unrelated.pem"
                openssl("req","-x509","-newkey","rsa:2048","-nodes","-days","1","-subj","/CN=unrelated",
                        "-keyout",str(self.root/"unrelated.key"),"-out",str(wrong_cert))
                unrelated = openssl("x509", "-in", str(wrong_cert), "-outform", "DER")
                original = json.loads(base64.b64decode(json.loads(evidence.read_text())["payload"]))
                for label, delta in [("wrong-leaf", dict(certificateSha256=fixture.digest(unrelated))),
                                     ("wrong-root", dict(tlsRootDer=fixture.encode(unrelated)))]:
                    wire = json.dumps(dict(original, **delta)).encode()
                    signature = fixture.p1363(openssl("dgst", "-sha256", "-sign", str(key), data=wire))
                    bad = self.root/(label+".json")
                    bad.write_text(json.dumps(dict(version=1, algorithm="ES256", payload=fixture.encode(wire),
                                                   signature=fixture.encode(signature))))
                    result = subprocess.run([tools["dotnet"], str(binary), "--reject-https-peer", str(bad),
                        str(anchor), endpoint], env=isolated, cwd=self.root, text=True, stdout=subprocess.PIPE,
                        stderr=subprocess.PIPE, timeout=20)
                    self.assertEqual(0, result.returncode, label + ": " + result.stderr)
            try:
                fixture.exercise_profiles(self, "1:1", execute, check_peer)
            finally:
                self.doCleanups()
