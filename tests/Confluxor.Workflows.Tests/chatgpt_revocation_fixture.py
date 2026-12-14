"""Exercise the production revocation bridge on isolated TLS sockets."""
import hashlib
import json
import os
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import threading
import time

os.umask(0o077)
def pinned_file(path_name, digest_name):
    value = Path(os.environ[path_name])
    expected = os.environ[digest_name].lower()
    if not value.is_absolute() or value.resolve(strict=True) != value or not value.is_file():
        raise RuntimeError(f"Non-canonical fixture input: {path_name}")
    with value.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != expected:
            raise RuntimeError(f"Fixture input differs from its pin: {path_name}")
    return str(value), expected

openssl, _ = pinned_file("CONFLUXOR_TEST_REVOCATION_OPENSSL", "CONFLUXOR_TEST_REVOCATION_OPENSSL_SHA256")
library, digest = pinned_file("CONFLUXOR_HYBRID_CURL_LIBRARY", "CONFLUXOR_HYBRID_CURL_SHA256")
test = str(Path(sys.argv[1]).resolve(strict=True))
root = Path(tempfile.mkdtemp(prefix="chatgpt-revocation-fixture-")).resolve()
os.chdir(root)

def run(label, *args):
    with Path(label+".log").open("x") as f:
        result = subprocess.run([openssl, *args], stdout=f, stderr=f, timeout=15)
    Path(label+".exit").open("x").write(f"{result.returncode}\n")
    if result.returncode:
        raise RuntimeError(label+" failed")

config = """[req]
distinguished_name=req_dn
[req_dn]
[ca]
default_ca=local
[local]
database=index.txt
serial=serial
crlnumber=crlnumber
new_certs_dir=issued
certificate=ca.pem
private_key=ca.key
default_md=sha256
default_days=2
default_crl_days=1
policy=policy
unique_subject=no
[policy]
commonName=supplied
[local_name]
subjectAltName=DNS:localhost
extendedKeyUsage=serverAuth
[intermediate_ca]
basicConstraints=critical,CA:TRUE,pathlen:0
keyUsage=critical,keyCertSign,cRLSign
[wrong_name]
subjectAltName=DNS:unrelated.invalid
extendedKeyUsage=serverAuth
"""

def ca(directory):
    directory.mkdir()
    old = Path.cwd()
    os.chdir(directory)
    try:
        Path("ca.ini").write_text(config)
        Path("index.txt").touch()
        Path("serial").write_text("1000\n")
        Path("crlnumber").write_text("1000\n")
        Path("issued").mkdir()
        run("root", "req", "-config", "ca.ini", "-x509", "-newkey", "rsa:2048", "-nodes", "-keyout", "ca.key", "-out", "ca.pem",
            "-subj", "/CN="+directory.name+" generated test root", "-days", "2",
            "-addext", "basicConstraints=critical,CA:TRUE", "-addext", "keyUsage=critical,keyCertSign,cRLSign")
        run("root-der", "x509", "-in", "ca.pem", "-outform", "DER", "-out", "ca.der")
        run("fresh-crl", "ca", "-config", "ca.ini", "-gencrl", "-out", "fresh.pem")
    finally:
        os.chdir(old)

main, foreign = root/"primary", root/"foreign"
ca(main)
ca(foreign)
os.chdir(main)
for name, extension in (("leaf", "local_name"), ("wrong-host", "wrong_name")):
    run(name+"-req", "req", "-config", "ca.ini", "-new", "-newkey", "rsa:2048", "-nodes", "-keyout", name+".key", "-out", name+".csr", "-subj", "/CN="+name)
    run(name+"-sign", "ca", "-batch", "-notext", "-config", "ca.ini", "-extensions", extension,
        "-in", name+".csr", "-out", name+".pem")
run("revoke", "ca", "-config", "ca.ini", "-revoke", "leaf.pem")
run("revoked-crl", "ca", "-config", "ca.ini", "-gencrl", "-out", "revoked.pem")
run("stale-crl", "ca", "-config", "ca.ini", "-gencrl", "-crl_lastupdate", "20000101000000Z",
    "-crl_nextupdate", "20000102000000Z", "-out", "stale.pem")
(root/"invalid.pem").write_text("Invalid PEM\n")

intermediate = root / "intermediate"
intermediate.mkdir()
run("intermediate-request", "req", "-config", "ca.ini", "-new", "-newkey", "rsa:2048", "-nodes",
    "-keyout", str(intermediate/"ca.key"), "-out", str(intermediate/"ca.csr"), "-subj", "/CN=synthetic intermediate")
run("intermediate-sign", "ca", "-batch", "-notext", "-config", "ca.ini", "-extensions", "intermediate_ca",
    "-in", str(intermediate/"ca.csr"), "-out", str(intermediate/"ca.pem"))
run("root-valid-crl", "ca", "-config", "ca.ini", "-gencrl", "-out", "valid-intermediate.pem")
run("revoke-intermediate", "ca", "-config", "ca.ini", "-revoke", str(intermediate/"ca.pem"))
run("root-revoked-intermediate-crl", "ca", "-config", "ca.ini", "-gencrl", "-out", "revoked-intermediate.pem")
os.chdir(intermediate)
Path("ca.ini").write_text(config)
Path("index.txt").touch()
Path("serial").write_text("2000\n")
Path("crlnumber").write_text("2000\n")
Path("issued").mkdir()
run("leaf-request", "req", "-config", "ca.ini", "-new", "-newkey", "rsa:2048", "-nodes",
    "-keyout", "leaf.key", "-out", "leaf.csr", "-subj", "/CN=synthetic leaf")
run("leaf-sign", "ca", "-batch", "-notext", "-config", "ca.ini", "-extensions", "local_name", "-in", "leaf.csr", "-out", "leaf.pem")
run("intermediate-crl", "ca", "-config", "ca.ini", "-gencrl", "-out", "fresh.pem")
for name in ("valid-intermediate", "revoked-intermediate"):
    (root/(name+".pem")).write_bytes((main/(name+".pem")).read_bytes()+(intermediate/"fresh.pem").read_bytes())
os.chdir(root)

receipts = []

def fixture(label, expected, leaf, anchor, crls, chain=None):
    with socket.socket() as reservation:
        reservation.bind(("127.0.0.1",0)); port=reservation.getsockname()[1]
    server_command=[openssl,"s_server","-accept",f"127.0.0.1:{port}","-cert",str(main/(leaf+".pem")),
                    "-key",str(main/(leaf+".key")),"-tls1_3","-groups","X25519MLKEM768","-quiet","-naccept","1"]
    if chain is not None:
        server_command.extend(("-cert_chain", str(chain)))
    with Path(label + ".server.log").open("xb") as stderr:
        server=subprocess.Popen(server_command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=stderr)
        request=[]
        def responder():
            line=server.stdout.readline()
            if line:
                request.append(line)
                while server.stdout.readline() not in (b"", b"\r\n", b"\n"):
                    pass
                server.stdin.write(b"HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK")
                server.stdin.flush()
        thread=threading.Thread(target=responder,daemon=True)
        thread.start()
        try:
            end=time.monotonic()+4
            while True:
                ready=subprocess.run(["/usr/sbin/lsof","-a","-p",str(server.pid),f"-iTCP:{port}","-sTCP:LISTEN","-t"],capture_output=True)
                if ready.stdout.strip()==str(server.pid).encode():break
                if server.poll() is not None or time.monotonic()>end:raise RuntimeError("owned fixture listener did not start")
                time.sleep(.05)
            env={k:v for k,v in os.environ.items() if k!="SSLKEYLOGFILE"}
            env.update(CONFLUXOR_HYBRID_CURL_LIBRARY=library,CONFLUXOR_HYBRID_CURL_SHA256=digest)
            command=["/opt/homebrew/bin/dotnet",test,"--chatgpt-oauth-revocation-fixture",f"https://localhost:{port}/",
                     str(anchor),str(crls),expected]
            with Path(label+".client.log").open("xb") as output:
                child=subprocess.run(command,env=env,stdout=output,stderr=output,timeout=12)
        finally:
            if server.poll() is None: server.terminate()
            server.wait(timeout=5)
            thread.join(timeout=1)

    row={"case":label,"clientExit":child.returncode,"applicationRequests":len(request),"expected":expected}
    receipts.append(row)
    with Path("partial.jsonl").open("a") as f:
        f.write(json.dumps(row)+"\n"); f.flush(); os.fsync(f.fileno())
    if child.returncode != 0 or len(request)!=(0 if expected=="deny" else 1):
        raise RuntimeError("fixture did not confirm the expected HTTP effect: "+label)
    print("PASS", label, "requests", len(request), flush=True)

for args in (
    ("fresh", "pass", "leaf", main/"ca.der", main/"fresh.pem"),
    ("legacy-fresh", "legacy-pass", "leaf", main/"ca.der", main/"fresh.pem"),
    ("revoked", "deny", "leaf", main/"ca.der", main/"revoked.pem"),
    ("wrong-host", "deny", "wrong-host", main/"ca.der", main/"fresh.pem"),
    ("malformed-crl", "deny", "leaf", main/"ca.der", root/"invalid.pem"),
    ("wrong-issuer-crl", "deny", "leaf", main/"ca.der", foreign/"fresh.pem"),
    ("stale-crl", "deny", "leaf", main/"ca.der", main/"stale.pem"),
    ("wrong-root", "deny", "leaf", foreign/"ca.der", main/"fresh.pem"),
    ("chain-current", "pass", "../intermediate/leaf", main/"ca.der", root/"valid-intermediate.pem", intermediate/"ca.pem"),
    ("revoked-intermediate", "deny", "../intermediate/leaf", main/"ca.der", root/"revoked-intermediate.pem", intermediate/"ca.pem"),
):
    fixture(*args)
Path("receipt.json").open("x").write(json.dumps(receipts,indent=2)+"\n")
print("PASS ChatGPT native TLS revocation (10 checks)")
