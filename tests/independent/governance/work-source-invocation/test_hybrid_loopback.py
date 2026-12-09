"""Exercise the typed HTTP codec over a verified guarded libcurl TLS session."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import socket
import ssl
import subprocess
import sys
import tempfile


def certificate(openssl, root, host):
    subprocess.run([openssl, "req", "-x509", "-newkey", "rsa:2048", "-noenc", "-days", "1",
        "-subj", f"/CN={host}", "-addext", f"subjectAltName=DNS:{host}",
        "-addext", "subjectKeyIdentifier=hash", "-addext", "extendedKeyUsage=serverAuth",
        "-keyout", root / "private.pem", "-out", root / "public.pem"], check=True, capture_output=True, timeout=15)


def exchange(peer, write, should_reply):
    request = bytearray()
    while b"\r\n\r\n" not in request and len(request) < 4096:
        try:
            part = peer.recv(4096 - len(request))
        except (ConnectionResetError, ssl.SSLEOFError):
            if write:
                raise
            break
        if not part:
            break
        request.extend(part)
    if not write:
        assert not request, "the peer received HTTP after source or epoch withdrawal"
        return
    assert request.endswith(b"\r\n\r\n"), "the peer did not receive one framed GET"
    assert b"\r\nauthorization: bearer synthetic-typed-source\r\n" in request.lower()
    first, target, version = bytes(request).split(b"\r\n", 1)[0].split(b" ")
    assert first == b"GET" and target.startswith(b"/") and version == b"HTTP/1.1"
    if not should_reply:
        return
    if target.startswith(b"/ex/jira/"):
        assert b"/search/jql?" in target
        body = {"issues": [], "isLast": True}
    else:
        assert target.startswith(b"/repos/synthetic/fixture")
        body = [] if b"/issues?" in target else {"id": 43}
    payload = json.dumps(body).encode("ascii")
    peer.sendall(b"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " +
                 str(len(payload)).encode("ascii") + b"\r\nConnection: close\r\n\r\n" + payload)


def fixture(root, openssl, dll, library, case, expected_connections, expected_writes, native=None):
    host = "api.github.com" if case in ("github", "between") else "api.atlassian.com"
    certificate(openssl, root, "unmatched.example" if case == "host" else host)
    certificate_file = root / "public.pem"
    tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    tls.minimum_version = ssl.TLSVersion.TLSv1_3
    tls.set_groups("X25519" if case == "group" else "X25519MLKEM768")
    tls.set_alpn_protocols(["http/1.1"])
    tls.load_cert_chain(certificate_file, root / "private.pem")
    digest = hashlib.sha256(library.read_bytes()).hexdigest()
    expected_digest = os.environ.get("ORCHESTRIX_HYBRID_CURL_SHA256")
    if expected_digest is not None and digest != expected_digest:
        raise ValueError("Hybrid fixture bridge digest differs")
    env = {**os.environ, "ORCHESTRIX_HYBRID_CURL_LIBRARY": str(library),
           "ORCHESTRIX_HYBRID_CURL_SHA256": digest,
           "ORCHESTRIX_WORK_SOURCE_HTTPS_POLICY": "hybrid-required"}
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as listener:
        listener.bind(("127.0.0.1", 0))
        listener.listen()
        listener.settimeout(40 if native else 10)
        command = ["dotnet", str(dll)]
        if native is not None:
            command.extend(["native", native[0], str(native[1])])
        command.extend(["hybrid-tls", str(listener.getsockname()[1]), str(certificate_file), case])
        with subprocess.Popen(command, stdin=subprocess.PIPE if native else None, stdout=subprocess.PIPE,
                              stderr=subprocess.PIPE, text=True, env=env) as child:
            try:
                if native:
                    child.stdin.write(native[2] + "\n")
                    child.stdin.close()
                    child.stdin = None
                for attempt in range(expected_connections):
                    sock, _ = listener.accept()
                    with sock:
                        sock.settimeout(8)
                        if case in ("group", "host"):
                            try:
                                with tls.wrap_socket(sock, server_side=True) as wrong:
                                    assert not wrong.recv(1), "HTTP reached an unauthorized TLS peer"
                            except ssl.SSLError:
                                pass
                            continue
                        with tls.wrap_socket(sock, server_side=True) as peer:
                            assert peer.version() == "TLSv1.3" and peer.group() == "X25519MLKEM768"
                            exchange(peer, attempt < expected_writes, case != "drop")
                stdout, stderr = child.communicate(timeout=10)
                assert child.returncode == 0 and f"PASS strict typed source {case}" in stdout, (stdout, stderr)
                listener.settimeout(.15)
                try:
                    unexpected, _ = listener.accept()
                except TimeoutError:
                    pass
                else:
                    unexpected.close()
                    raise AssertionError("the source opened a second connection after a terminal attempt")
            finally:
                if child.poll() is None:
                    child.kill()
    print(f"PASS {case}", flush=True)


if __name__ == "__main__":
    if not hasattr(ssl.SSLContext, "set_groups") or not hasattr(ssl.SSLSocket, "group"):
        raise SystemExit("Use an approved Python/OpenSSL test peer exposing TLS group policy and evidence.")
    openssl = shutil.which("openssl")
    assert openssl, "OpenSSL is required."
    dll, library = (Path(argument).resolve(strict=True) for argument in sys.argv[1:3])
    cases = {"jira": (1, 1), "github": (3, 3), "actor": (1, 0), "epoch": (1, 0),
             "between": (2, 1), "host": (1, 0), "group": (1, 0), "drop": (1, 1)}
    selected = sys.argv[3:] or tuple(cases)
    for case in selected:
        with tempfile.TemporaryDirectory(prefix="typed-hybrid-peer-") as temporary:
            fixture(Path(temporary).resolve(), openssl, dll, library, case, *cases[case])
    print(f"Strict typed source TLS checks: {len(selected)} passed, 0 failed, 0 skipped.")
