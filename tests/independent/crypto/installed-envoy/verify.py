"""Exercise the signed, supported Envoy executable on loopback against the actual Worker ingress boundary."""
import argparse
from contextlib import ExitStack
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import platform
import re
import shutil
import socket
import subprocess
import sys
import tempfile
import time
import uuid

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[3]
# Upstream v1.39.6 checksums.txt.asc, signed by 0AFCE836BA4D1D35763C8523D8CDC3750181F31F.
RELEASE = {
    "aarch64": "16eceb471fdb29935fa7307afd2a1497d5053cd5e88eef3f975cd627091f0324",
    "x86_64": "116ef1d0d4e0685bbb0749134aa84ebd6d56a37c568ce6418f1242138d9d10cf",
}
TARGET = "/qualification?probe=%2F"


class Missing(Exception):
    pass


def tool(name):
    path = shutil.which(name)
    if not path:
        raise Missing(f"Missing {name}")
    return path


def run(args, **options):
    return subprocess.run(args, check=True, capture_output=True, timeout=90, **options)


def port():
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def certificate_material(root, openssl):
    def cert(*args):
        run([openssl, *args], cwd=root)
    for name in ("public", "worker", "hop"):
        cert("req", "-x509", "-newkey", "rsa:2048", "-noenc", "-days", "1", "-sha256",
             "-subj", "/CN=synthetic-" + name, "-addext", "basicConstraints=critical,CA:TRUE",
             "-addext", "keyUsage=critical,keyCertSign,cRLSign", "-keyout", name + "-ca.key", "-out", name + "-root.pem")
    for name, ca, usage in (("public", "public", "serverAuth"), ("worker", "worker", "serverAuth"),
                             ("hop-client", "hop", "clientAuth"), ("other-client", "hop", "clientAuth")):
        (root/"extensions").write_text("basicConstraints=critical,CA:FALSE\nkeyUsage=critical,digitalSignature,keyEncipherment\n"
                                    "subjectKeyIdentifier=hash\nauthorityKeyIdentifier=keyid,issuer\n"
                                    "subjectAltName=IP:127.0.0.1\nextendedKeyUsage=" + usage + "\n")
        cert("req", "-new", "-newkey", "rsa:2048", "-noenc", "-subj", "/CN=fixture-" + name,
             "-keyout", name + "-key.pem", "-out", name + ".csr")
        cert("x509", "-req", "-in", name + ".csr", "-CA", ca + "-root.pem", "-CAkey", ca + "-ca.key",
             "-CAcreateserial", "-days", "1", "-sha256", "-extfile", "extensions", "-out", name + "-chain.pem")


def stop(process):
    if process.poll() is None:
        process.terminate()
        try:
            process.wait(8)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait(5)


def handshake(root, openssl, target_port, authority_port, group, ca, headers, client=None):
    cmd = [openssl, "s_client", "-connect", f"127.0.0.1:{target_port}", "-tls1_3", "-groups", group,
           "-CAfile", str(root/(ca+"-root.pem")), "-verify_ip", "127.0.0.1", "-verify_return_error", "-brief", "-ign_eof"]
    if client:
        cmd += ["-cert", str(root/(client+"-chain.pem")), "-key", str(root/(client+"-key.pem"))]
    request = [f"GET {TARGET} HTTP/1.1", f"Host: 127.0.0.1:{authority_port}", "Connection: close", *headers, "", ""]
    return subprocess.run(cmd, input="\r\n".join(request).encode("ascii"), capture_output=True, timeout=12)


def evidence(nonce):
    return [f"x-orchestrix-ingress-{key}: {value}" for key, value in (
        ("version", "1"), ("group", "X25519MLKEM768"), ("time", str(int(time.time()))), ("nonce", nonce),
        ("method", "GET"), ("target", TARGET))]


def prepare_binary(source, root):
    arch = platform.machine()
    if platform.system() != "Linux" or arch not in RELEASE:
        raise Missing(f"Envoy 1.39.6 publishes standalone executables for Linux aarch64 and x86_64; current host is {platform.system()} {arch}")
    if not source or not source.is_file():
        raise Missing("Provide --envoy with the supported upstream release executable")
    target = root / "verified-envoy"
    with source.open("rb") as src, target.open("xb") as dst:
        shutil.copyfileobj(src, dst)
    with target.open("rb") as archive:
        actual = hashlib.file_digest(archive, "sha256").hexdigest()
    if actual != RELEASE[arch]:
        raise ValueError("Executable differs from exact signed upstream binary")
    target.chmod(0o700)
    version = run([target, "--version"]).stdout.decode("ascii")
    if "1.39.6" not in version or "aacd034" not in version:
        raise ValueError("Unexpected Envoy executable version/commit")
    return target


def examine(options, receipt):
    def check(ok, name):
        if not ok:
            raise AssertionError(name)
        receipt["passed"].append(name)
    with tempfile.TemporaryDirectory(prefix="envoy-1.39.6-") as d, ExitStack() as owned:
        root = Path(d).resolve()
        envoy = None if options.receiver_only else prepare_binary(options.envoy, root)
        openssl, dotnet = tool("openssl"), tool("dotnet")
        groups = run([openssl, "list", "-tls-groups"]).stdout.decode("ascii")
        if "X25519MLKEM768" not in groups:
            raise Missing("OpenSSL TLS client lacks X25519MLKEM768")
        if options.preflight:
            return
        public, hop, authority = port(), port(), port()
        if len({public,hop,authority}) != 3:
            raise RuntimeError("Distinct fixture ports unavailable")
        certificate_material(root, openssl)
        run([dotnet, "build", "-m:1", "--nologo", "-c", "Release", HERE/"IngressReceiver.csproj"], cwd=ROOT)
        receiver = HERE/"bin/Release/net10.0/Orchestrix.Workflows.Tests.dll"
        child = subprocess.Popen([dotnet, receiver, root, str(hop), str(authority)], cwd=root,
                                 stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
        owned.callback(stop, child)
        until = time.monotonic()+12
        while not (root/"receiver.ready").is_file():
            if child.poll() is not None:
                diagnosis = child.stderr.read(8192).decode(errors="replace")
                if "keychain" in diagnosis.lower() or "SecKeychain" in diagnosis:
                    raise Missing("macOS Keychain refused the disposable synthetic Worker identity")
                raise RuntimeError("Synthetic Worker ingress receiver exited during startup: " + diagnosis.splitlines()[0][:350])
            if time.monotonic()>until:
                raise RuntimeError("Synthetic Worker ingress receiver did not start")
            time.sleep(.05)
        nonce = str(uuid.uuid4())
        def direct(headers, client):
            return handshake(root, openssl, hop, authority, "X25519", "worker", headers, client)
        first = direct(evidence(nonce), "hop-client")
        check(b"HTTP/1.1 200" in first.stdout and ("accepted 1 "+nonce).encode() in first.stdout,
              "real Kestrel private hop accepted the exact client and request")
        check(b"HTTP/1.1 403" in direct(evidence(nonce), "hop-client").stdout, "previously consumed nonce refused")
        check(b"HTTP/1.1" not in direct(evidence(str(uuid.uuid4())), "other-client").stdout,
              "another client certificate signed by the same CA never reaches the handler")
        if options.receiver_only:
            return
        config = (ROOT/"deploy/management/envoy-hybrid.yaml").read_text()
        for old, new in (("/etc/orchestrix/ingress/", str(root)+"/"), ("9443", str(public)),
                         ("8444", str(hop)), ("8443", str(authority))):
            config = config.replace(old,new)
        path = root/"ingress.yaml"
        path.write_text(config)
        run([envoy, "--mode", "validate", "-c", path])
        proc = subprocess.Popen([envoy, "-c", path, "--concurrency", "1", "--base-id", str(os.getpid())],
                                cwd=root, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        owned.callback(stop, proc)
        until = time.monotonic()+12
        while True:
            try:
                with socket.create_connection(("127.0.0.1",public),timeout=.2):break
            except OSError:
                if proc.poll() is not None or time.monotonic()>until:
                    raise RuntimeError("Verified Envoy did not bind the disposable loopback listener")
                time.sleep(.05)
        def external(group,ca,headers):
            return handshake(root,openssl,public,public,group,ca,headers)
        wrong_group = external("X25519","public",[])
        check(wrong_group.returncode!=0 and b"HTTP/1.1" not in wrong_group.stdout, "classical-only peer refused before HTTP")
        wrong_ca = external("X25519MLKEM768","hop",[])
        check(wrong_ca.returncode!=0 and b"HTTP/1.1" not in wrong_ca.stdout, "wrong public server root rejected")
        offered = str(uuid.uuid4())
        supplied = evidence(offered)
        supplied[1] = "x-orchestrix-ingress-group: untrusted"
        accepted = external("X25519MLKEM768","public",supplied+["X-Request-ID: "+offered])
        check(b"TLSv1.3" in accepted.stderr and b"X25519MLKEM768" in accepted.stderr and b"HTTP/1.1 200" in accepted.stdout,
              "actual downstream TLS 1.3 hybrid negotiation and verified public peer")
        match = re.search(rb"accepted 2 ([a-f0-9-]{36})", accepted.stdout)
        check(match is not None and str(uuid.UUID(match[1].decode()))!=offered,
              "exactly one forwarded effect after refused peers; trusted nonce and group replaced client input")


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--envoy",type=Path)
    group=parser.add_mutually_exclusive_group()
    group.add_argument("--preflight",action="store_true")
    group.add_argument("--receiver-only",action="store_true")
    group.add_argument("--rollover",action="store_true")
    options=parser.parse_args()
    mode = "rollover" if options.rollover else "receiver-only" if options.receiver_only else "preflight" if options.preflight else "installed"
    receipt={"version":"1.39.6","host":platform.platform(),"mode":mode,"passed":[]}
    try:
        if options.rollover:
            spec = importlib.util.spec_from_file_location("installed_ingress_rollover", HERE / "rollover.py")
            rollover = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(rollover)
            rollover.examine(options, receipt, sys.modules[__name__])
        else:
            examine(options, receipt)
        receipt["status"] = "passed"
        code=0
    except Missing as error:
        receipt.update(status="blocked",reason=str(error))
        code=78
    except (OSError, ValueError, RuntimeError, AssertionError, subprocess.SubprocessError) as error:
        receipt.update(status="failed",reason=str(error))
        code=1
    print(json.dumps(receipt,indent=2))
    return code


if __name__ == "__main__":
    sys.exit(main())
