"""Exercise the configured native transfer bound through the managed transport on isolated TLS sockets.

Synthetic only: a generated root, leaf and CRL and a loopback TLS 1.3 X25519MLKEM768 peer. No provider is contacted.
Environment (all pinned):
  CONFLUXOR_TEST_REVOCATION_OPENSSL(_SHA256)        OpenSSL used for the CA and the peer
  CONFLUXOR_HYBRID_CURL_LIBRARY(_SHA256)            a bridge with ox_curl_transfer_revocation_v2
  CONFLUXOR_TEST_LEGACY_HYBRID_CURL_LIBRARY(_SHA256) a bridge with only the fixed-bound version 1 transfer
Usage: subscription_timed_transfer_fixture.py Confluxor.Workflows.Tests.dll
"""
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
timed = pinned_file("CONFLUXOR_HYBRID_CURL_LIBRARY", "CONFLUXOR_HYBRID_CURL_SHA256")
legacy = pinned_file("CONFLUXOR_TEST_LEGACY_HYBRID_CURL_LIBRARY", "CONFLUXOR_TEST_LEGACY_HYBRID_CURL_SHA256")
test = str(Path(sys.argv[1]).resolve(strict=True))
root = Path(tempfile.mkdtemp(prefix="subscription-timed-transfer-")).resolve()
os.chdir(root)


def run(label, *args):
    with Path(label + ".log").open("x") as f:
        result = subprocess.run([openssl, *args], stdout=f, stderr=f, timeout=30)
    if result.returncode:
        raise RuntimeError(label + " failed")


Path("ca.ini").write_text("""[req]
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
""")
Path("index.txt").touch()
Path("serial").write_text("1000\n")
Path("crlnumber").write_text("1000\n")
Path("issued").mkdir()
run("root", "req", "-config", "ca.ini", "-x509", "-newkey", "rsa:2048", "-nodes", "-keyout", "ca.key", "-out", "ca.pem",
    "-subj", "/CN=timed transfer generated test root", "-days", "2",
    "-addext", "basicConstraints=critical,CA:TRUE", "-addext", "keyUsage=critical,keyCertSign,cRLSign")
run("root-der", "x509", "-in", "ca.pem", "-outform", "DER", "-out", "ca.der")
run("fresh-crl", "ca", "-config", "ca.ini", "-gencrl", "-out", "fresh.pem")
run("leaf-req", "req", "-config", "ca.ini", "-new", "-newkey", "rsa:2048", "-nodes", "-keyout", "leaf.key", "-out", "leaf.csr",
    "-subj", "/CN=leaf")
run("leaf-sign", "ca", "-batch", "-notext", "-config", "ca.ini", "-extensions", "local_name", "-in", "leaf.csr", "-out", "leaf.pem")

# Peer behaviours: answer after a delay, never answer, or send part of a body and then stall.
RESPONSES = {"delay-3": (3, b"HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"),
             "prompt": (0, b"HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"),
             "silent": (None, None),
             "partial": (0, b"HTTP/1.1 200 OK\r\nContent-Length: 100000\r\nConnection: close\r\n\r\n" + b"x" * 1000)}
receipts = []


def fixture(label, library, seconds, expected, peer, request_bound=None):
    with socket.socket() as reservation:
        reservation.bind(("127.0.0.1", 0)); port = reservation.getsockname()[1]
    delay, answer = RESPONSES.get(peer, (0, b""))
    with Path(label + ".server.log").open("xb") as stderr:
        server = subprocess.Popen([openssl, "s_server", "-accept", f"127.0.0.1:{port}", "-cert", "leaf.pem", "-key", "leaf.key",
                                   "-tls1_3", "-groups", "X25519MLKEM768", "-quiet", "-naccept", "1"],
                                  stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=stderr)
        request = []

        def responder():
            line = server.stdout.readline()
            if not line:
                return
            request.append(line)
            length = 0
            while (field := server.stdout.readline()) not in (b"", b"\r\n", b"\n"):
                if field.lower().startswith(b"content-length:"):
                    length = int(field.split(b":")[1])
            reply = answer
            if peer == "digest":
                # The reply proves that the complete body crossed the native bridge.
                body = server.stdout.read(length)
                reply = b"HTTP/1.1 200 OK\r\nContent-Length: 64\r\nConnection: close\r\n\r\n" + \
                    hashlib.sha256(body).hexdigest().encode()
            if answer is None:
                return
            time.sleep(delay)
            try:
                server.stdin.write(reply); server.stdin.flush()
            except BrokenPipeError:
                pass
        thread = threading.Thread(target=responder, daemon=True)
        thread.start()
        try:
            end = time.monotonic() + 4
            while True:
                ready = subprocess.run(["/usr/sbin/lsof", "-a", "-p", str(server.pid), f"-iTCP:{port}", "-sTCP:LISTEN", "-t"],
                                       capture_output=True)
                if ready.stdout.strip() == str(server.pid).encode(): break
                if server.poll() is not None or time.monotonic() > end: raise RuntimeError("owned fixture listener did not start")
                time.sleep(.05)
            env = {k: v for k, v in os.environ.items() if k != "SSLKEYLOGFILE"}
            env.update(CONFLUXOR_HYBRID_CURL_LIBRARY=library[0], CONFLUXOR_HYBRID_CURL_SHA256=library[1])
            command = [os.environ.get("CONFLUXOR_TEST_DOTNET", "/opt/homebrew/bin/dotnet"), test, "--subscription-timed-transfer-fixture", f"https://localhost:{port}/",
                       str(root / "ca.der"), str(root / "fresh.pem"), str(seconds), expected]
            if request_bound is not None:
                command[2:] = ["--subscription-request-bound-fixture", f"https://localhost:{port}/", str(root / "ca.der"),
                               str(root / "fresh.pem"), str(request_bound[0]), str(request_bound[1]), expected]
            with Path(label + ".client.log").open("xb") as output:
                child = subprocess.run(command, env=env, stdout=output, stderr=output, timeout=40)
        finally:
            if server.poll() is None: server.terminate()
            server.wait(timeout=5)
            thread.join(timeout=1)
    requests = len(request)
    row = {"case": label, "clientExit": child.returncode, "applicationRequests": requests, "expected": expected}
    receipts.append(row)
    if child.returncode != 0 or requests != (0 if expected in ("refused", "unsupported") else 1):
        raise RuntimeError("fixture did not confirm the expected effect: " + label)
    print("PASS", label, "requests", requests, flush=True)


for args in (
    ("timed-native-deadline", timed, 2, "native-deadline", "silent"),
    ("timed-longer-than-response", timed, 6, "pass", "delay-3"),
    ("timed-maximum", timed, 900, "pass", "prompt"),
    ("timed-cancel-reports-bytes", timed, 60, "cancelled-after-bytes", "partial"),
    ("timed-above-maximum", timed, 901, "refused", "prompt"),
    ("legacy-refuses-longer-bound", legacy, 301, "refused", "prompt"),
    ("legacy-fixed-bound", legacy, 300, "pass", "prompt"),
):
    fixture(*args)
# A personal route selects its own request bound; every other caller keeps 256 KiB.
for name, size, maximum, expected in (
    ("request-default-exact", 262144, 0, "pass"),
    ("request-default-exceeded", 262145, 0, "refused"),
    ("request-personal-exact", 786432, 786432, "pass"),
    ("request-personal-exceeded", 786433, 786432, "refused"),
    ("request-unsupported-bound", 1, 786432 + 8192 + 1, "unsupported"),
):
    fixture(name, timed, 900, expected, "digest", (size, maximum))
Path("receipt.json").open("x").write(json.dumps(receipts, indent=2) + "\n")
print(f"PASS configured native transfer and request bounds ({len(receipts)} checks)")
