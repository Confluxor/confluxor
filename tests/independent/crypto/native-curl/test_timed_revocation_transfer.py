"""The native bridge's version 2 revocation transfer applies the caller's whole-transfer bound.

Synthetic only: a generated root, leaf and CRLs, and a loopback TLS 1.3 X25519MLKEM768 peer. No provider is contacted.
Usage: test_timed_revocation_transfer.py --library BRIDGE --library-sha256 HEX --openssl OPENSSL --openssl-sha256 HEX

Cases:
- a 2 s bound against a peer that never answers ends in CURLE_OPERATION_TIMEDOUT (28) after about 2 s;
- a 6 s bound lets a response delayed by 3 s complete with HTTP 200;
- the 900 s maximum is accepted; 0, -1 and 901 are refused with CURLE_BAD_FUNCTION_ARGUMENT (43) before any connection;
- a revoked leaf is still refused under version 2;
- the version 1 export still completes a prompt transfer.
"""
import argparse
import ctypes
import hashlib
import json
import os
from pathlib import Path
import socket
import subprocess
import tempfile
import threading
import time

os.umask(0o077)
parser = argparse.ArgumentParser()
parser.add_argument("--library", type=Path, required=True)
parser.add_argument("--library-sha256", required=True)
parser.add_argument("--openssl", type=Path, required=True)
parser.add_argument("--openssl-sha256", required=True)
args = parser.parse_args()


def pinned(path, digest):
    path = path.resolve(strict=True)
    with path.open("rb") as stream:
        assert hashlib.file_digest(stream, "sha256").hexdigest() == digest.lower(), f"{path.name} differs from its pin"
    return str(path)


library, openssl = pinned(args.library, args.library_sha256), pinned(args.openssl, args.openssl_sha256)
os.environ.pop("SSLKEYLOGFILE", None)
work = Path(tempfile.mkdtemp(prefix="timed-revocation-transfer-")).resolve()
os.chdir(work)


def run(label, *command):
    with Path(label + ".log").open("x") as log:
        result = subprocess.run([openssl, *command], stdout=log, stderr=log, timeout=30)
    assert result.returncode == 0, label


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
    "-subj", "/CN=timed transfer test root", "-days", "2",
    "-addext", "basicConstraints=critical,CA:TRUE", "-addext", "keyUsage=critical,keyCertSign,cRLSign")
run("fresh-crl", "ca", "-config", "ca.ini", "-gencrl", "-out", "fresh.pem")
for name in ("leaf", "revoked"):
    run(name + "-req", "req", "-config", "ca.ini", "-new", "-newkey", "rsa:2048", "-nodes", "-keyout", name + ".key",
        "-out", name + ".csr", "-subj", "/CN=" + name)
    run(name + "-sign", "ca", "-batch", "-notext", "-config", "ca.ini", "-extensions", "local_name",
        "-in", name + ".csr", "-out", name + ".pem")
run("revoke", "ca", "-config", "ca.ini", "-revoke", "revoked.pem")
run("revoked-crl", "ca", "-config", "ca.ini", "-gencrl", "-out", "revoked-crl.pem")
root_pem = Path("ca.pem").read_bytes()

bridge = ctypes.CDLL(library)
assert bridge.ox_curl_initialize() == 1, "unsupported backend or version"
RECEIVE = ctypes.CFUNCTYPE(ctypes.c_int, ctypes.c_void_p, ctypes.c_size_t, ctypes.c_int)
CANCEL = ctypes.CFUNCTYPE(ctypes.c_int)
common = [ctypes.c_char_p, ctypes.c_char_p, ctypes.c_char_p, ctypes.c_char_p, ctypes.c_int, ctypes.c_char_p, ctypes.c_int,
          ctypes.c_char_p, ctypes.c_char_p, ctypes.c_int]
v1, v2 = bridge.ox_curl_transfer_revocation_v1, bridge.ox_curl_transfer_revocation_v2
v1.argtypes = [*common, RECEIVE, CANCEL, ctypes.POINTER(ctypes.c_int)]
v2.argtypes = [*common, ctypes.c_int, RECEIVE, CANCEL, ctypes.POINTER(ctypes.c_int)]
v1.restype = v2.restype = ctypes.c_int
received = []
receive = RECEIVE(lambda data, length, header: received.append((header, ctypes.string_at(data, length))) or 1)
proceed = CANCEL(lambda: 0)


def peer(leaf, delay):
    """A one-connection TLS 1.3 X25519MLKEM768 peer. delay None never answers; otherwise it answers after delay s."""
    with socket.socket() as reservation:
        reservation.bind(("127.0.0.1", 0)); port = reservation.getsockname()[1]
    server = subprocess.Popen([openssl, "s_server", "-accept", f"127.0.0.1:{port}", "-cert", leaf + ".pem",
                               "-key", leaf + ".key", "-tls1_3", "-groups", "X25519MLKEM768", "-quiet", "-naccept", "1"],
                              stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
    requests = []

    def respond():
        line = server.stdout.readline()
        if not line:
            return
        requests.append(line)
        while server.stdout.readline() not in (b"", b"\r\n", b"\n"):
            pass
        if delay is None:
            return
        time.sleep(delay)
        try:
            server.stdin.write(b"HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"); server.stdin.flush()
        except BrokenPipeError:
            pass
    thread = threading.Thread(target=respond, daemon=True); thread.start()
    end = time.monotonic() + 5
    while subprocess.run(["/usr/sbin/lsof", "-a", "-p", str(server.pid), f"-iTCP:{port}", "-sTCP:LISTEN", "-t"],
                         capture_output=True).stdout.strip() != str(server.pid).encode():
        assert server.poll() is None and time.monotonic() < end, "the loopback peer did not start"
        time.sleep(0.05)
    return server, thread, port, requests


def transfer(version, seconds, leaf="leaf", crls="fresh.pem", delay=0.0, connect=True):
    server, thread, port, requests = peer(leaf, delay)
    status = ctypes.c_int(0)
    crl = Path(crls).read_bytes()
    url = f"https://localhost:{port}/".encode()
    headers = ctypes.create_string_buffer(b"Accept: text/plain\n")
    started = time.monotonic()
    try:
        if version == 1:
            result = v1(url, b"GET", headers, None, -1, root_pem, len(root_pem), None, crl, len(crl), receive, proceed,
                        ctypes.byref(status))
        else:
            result = v2(url, b"GET", headers, None, -1, root_pem, len(root_pem), None, crl, len(crl), seconds, receive,
                        proceed, ctypes.byref(status))
        elapsed = time.monotonic() - started
    finally:
        if server.poll() is None:
            server.terminate()
        server.wait(timeout=5); thread.join(timeout=2)
    return {"result": result, "status": status.value, "elapsed": round(elapsed, 2), "requests": len(requests)}


outcomes = {}
outcomes["v2-silent-peer-2s"] = silent = transfer(2, 2, delay=None)
assert silent["result"] == 28 and 1.8 <= silent["elapsed"] < 5 and silent["requests"] == 1, silent
outcomes["v2-slow-peer-within-6s"] = slow = transfer(2, 6, delay=3)
assert slow["result"] == 0 and slow["status"] == 200 and 2.8 <= slow["elapsed"] < 6, slow
outcomes["v2-maximum-900s"] = maximum = transfer(2, 900)
assert maximum["result"] == 0 and maximum["status"] == 200, maximum
for seconds in (0, -1, 901):
    outcomes[f"v2-refused-{seconds}"] = refused = transfer(2, seconds)
    assert refused["result"] == 43 and refused["status"] == 0 and refused["requests"] == 0, refused
outcomes["v2-revoked-leaf"] = revoked = transfer(2, 60, leaf="revoked", crls="revoked-crl.pem")
assert revoked["result"] != 0 and revoked["status"] == 0 and revoked["requests"] == 0, revoked
outcomes["v1-prompt-peer"] = legacy = transfer(1, None)
assert legacy["result"] == 0 and legacy["status"] == 200, legacy
(work / "timed-transfer-outcomes.json").write_text(json.dumps(outcomes, indent=2) + "\n")
print(json.dumps(outcomes))
print(f"PASS: version 2 revocation transfer applies its bound; {len(outcomes)} cases")
