"""The native bridge sends one request over a private Unix socket that the caller has already connected.

Synthetic only: a generated root, leaves and CRLs, and a stand-in guard in this process. No provider is contacted. The
stand-in answers one line on the socket first, like the real guard, and only then speaks TLS on the same connection.
macOS only: a small inserted library counts lookups, sockets, connections and closes, and moves the clocks.

Usage: test_connected_socket_transfer.py --library BRIDGE --library-sha256 HEX --openssl OPENSSL --openssl-sha256 HEX
           --toolchain DIR   (the toolchain directory from deploy/crypto/README.md, with include/ and lib/)
Needs Python with OpenSSL 3.5 or later. Every case runs in its own process, four at a time.
"""
import argparse
from concurrent.futures import ThreadPoolExecutor
import ctypes
from functools import partial
import hashlib
import json
import os
from pathlib import Path
import socket
import ssl
import subprocess
import sys
import tempfile
import threading
import time

os.umask(0o077)
HERE = Path(__file__).resolve().parent
ORIGIN = "https://api.openai.com"
OK, COULDNT_CONNECT, PARTIAL, TIMED_OUT, TLS, CANCELLED, BAD_ARGUMENT, EMPTY, RECEIVE, PEER, CRL = \
    0, 7, 18, 28, 35, 42, 43, 52, 56, 60, 82
parser = argparse.ArgumentParser()
parser.add_argument("--library", type=Path, required=True)
parser.add_argument("--library-sha256", required=True)
parser.add_argument("--openssl", type=Path, required=True)
parser.add_argument("--openssl-sha256", required=True)
parser.add_argument("--toolchain", type=Path, required=True)
parser.add_argument("--case", help=argparse.SUPPRESS)
args = parser.parse_args()
CASES = {}


def case(function):
    CASES[function.__name__] = function
    return function


def pinned(path, digest):
    path = path.resolve(strict=True)
    with path.open("rb") as stream:
        assert hashlib.file_digest(stream, "sha256").hexdigest() == digest.lower(), f"{path.name} differs from its pin"
    return str(path)


# ---- one case, in its own process -------------------------------------------------------------------------------------

RECEIVE_FN = ctypes.CFUNCTYPE(ctypes.c_int, ctypes.c_void_p, ctypes.c_size_t, ctypes.c_int)
CANCEL_FN = ctypes.CFUNCTYPE(ctypes.c_int)


class Guard:
    """Answers one line, then serves TLS on the same connection. It records what it saw."""

    def __init__(self, leaf="leaf", behave=None, group="X25519MLKEM768", maximum=None, before_tls=None):
        self.path = tempfile.mkdtemp(prefix="g-", dir=".") + "/s"
        self.listener = socket.socket(socket.AF_UNIX)
        self.listener.bind(self.path)
        self.listener.listen(4)
        self.leaf, self.behave, self.group, self.maximum, self.before_tls = leaf, behave, group, maximum, before_tls
        self.requests, self.handshake, self.ended, self.early = [], None, False, b""
        self.asked = threading.Event()
        self.thread = threading.Thread(target=self.serve, daemon=True)
        self.thread.start()

    def connect(self):
        """What the sender does before the native call: ask, and read exactly the answer. It keeps its socket."""
        client = socket.socket(socket.AF_UNIX)
        client.connect(self.path)
        client.sendall(b"connect\n")
        assert client.recv(8, socket.MSG_WAITALL) == b"allowed\n"
        return client.detach()

    def serve(self):
        plain, _ = self.listener.accept()
        plain.settimeout(20)
        assert plain.recv(8, socket.MSG_WAITALL) == b"connect\n"
        plain.sendall(b"allowed\n")
        if self.before_tls:
            return self.before_tls(self, plain)
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.load_cert_chain(self.leaf + ".pem", self.leaf + ".key")
        if self.group != "X25519MLKEM768":
            context.set_ecdh_curve(self.group)
        if self.maximum:
            context.maximum_version = self.maximum
        try:
            tls = context.wrap_socket(plain, server_side=True)
            self.handshake = tls.version()
        except (ssl.SSLError, OSError) as error:
            self.handshake, self.ended = type(error).__name__, True
            return
        try:
            data = b""
            while b"\r\n\r\n" not in data:
                if not (more := tls.recv(65536)):
                    self.ended = True
                    return
                data += more
            head, body = data.split(b"\r\n\r\n", 1)
            length = next((int(line.split(b":")[1]) for line in head.split(b"\r\n") if line.lower().startswith(b"content-length:")), 0)
            while len(body) < length:
                body += tls.recv(65536)
            self.requests.append((head, body))
            self.asked.set()
            (self.behave or answer())(self, tls)
            self.ended = tls.recv(1) == b""
        except (ssl.SSLError, OSError):
            self.ended = True

    def second_connection(self):
        self.listener.settimeout(0.3)
        try:
            self.listener.accept()
            return True
        except TimeoutError:
            return False


def answer(body=b"OK", status=b"200 OK", extra=b"", length=None):
    def respond(guard, tls):
        tls.sendall(b"HTTP/1.1 " + status + b"\r\nContent-Length: " + str(length or len(body)).encode() + b"\r\n" + extra + b"\r\n" + body)
    return respond


def silent(guard, tls):
    pass


class Bridge:
    def __init__(self):
        self.probe = ctypes.CDLL(str(Path("probe.dylib").resolve()))
        self.probe.probe_sleep.argtypes = self.probe.probe_date.argtypes = [ctypes.c_long]
        self.native = ctypes.CDLL(str(args.library))
        assert self.native.ox_curl_initialize() == 1, "unsupported backend or version"
        common = [ctypes.c_char_p, ctypes.c_char_p, ctypes.c_char_p, ctypes.c_char_p, ctypes.c_int, ctypes.c_char_p,
                  ctypes.c_int, ctypes.c_char_p, ctypes.c_char_p, ctypes.c_int, ctypes.c_int]
        tail = [RECEIVE_FN, CANCEL_FN, ctypes.POINTER(ctypes.c_int)]
        self.v2 = self.native.ox_curl_transfer_revocation_v2
        self.v2.argtypes = [*common, *tail]
        self.connected = self.native.ox_curl_transfer_connected_v1
        self.connected.argtypes = [ctypes.c_int, *common, *tail]

    def call(self, descriptor, url=ORIGIN + "/v1/responses", seconds=20, body=b'{"input":"synthetic"}', root="ca.pem",
             crls="fresh.pem", pin=None, cancel=lambda: 0, during=None, missing=None):
        received = {0: b"", 1: b""}

        def receive(data, length, header):
            received[header] += ctypes.string_at(data, length)
            return 1
        status = ctypes.c_int(0)
        trust = Path(root).read_bytes() if root else b""
        crl = Path(crls).read_bytes() if crls else b""
        receiver, canceller = RECEIVE_FN(receive), CANCEL_FN(cancel)
        headers = ctypes.create_string_buffer(b"Expect:\nAuthorization: Bearer synthetic\nContent-Type: application/json\n")
        arguments = [url.encode(), b"POST", headers, body, len(body), trust, len(trust), pin, crl, len(crl), seconds,
                     receiver, canceller, ctypes.byref(status)]
        if missing:
            position = {"url": 0, "method": 1, "headers": 2, "body": 3, "receive": 11, "cancel": 12, "status": 13}[missing]
            arguments[position] = {"receive": RECEIVE_FN(), "cancel": CANCEL_FN()}.get(missing)
        if during:
            threading.Thread(target=during, daemon=True).start()
        counts = (ctypes.c_int * 7)()
        self.probe.probe_arm(-1 if descriptor is None else descriptor)
        started = time.perf_counter()
        result = self.v2(*arguments) if descriptor is None else self.connected(descriptor, *arguments)
        elapsed = time.perf_counter() - started
        self.probe.probe_disarm()
        self.probe.probe_read(counts)
        lookups, sockets, connects, closes, copies, copy_closes, failed = counts
        return dict(result=result, status=status.value, body=received[0], head=received[1], elapsed=elapsed,
                    lookups=lookups, sockets=sockets, connects=connects, closes=closes, copies=copies, copy_closes=copy_closes, failed_closes=failed)


def transfer(guard, **options):
    """One call through the stand-in guard. Whatever the result, the library closes its own copy, leaves the caller's
    socket open but ends the connection on it, and opens nothing else."""
    descriptor = guard.connect()
    outcome = Bridge().call(descriptor, **options)
    assert outcome["closes"] == outcome["failed_closes"] == 0 and outcome["copies"] == outcome["copy_closes"] <= 1, outcome
    assert outcome["copies"] or not guard.requests, outcome
    assert (outcome["lookups"], outcome["sockets"], outcome["connects"]) == (0, 0, 0), outcome
    guard.thread.join(timeout=5)
    assert not guard.thread.is_alive() and not guard.second_connection(), "the guard is still waiting or got a second call"
    assert guard.ended or guard.before_tls, "the guard did not see the connection end"
    os.close(descriptor)  # Fails if the library closed it.
    return outcome


def refused(outcome, guard, *results):
    assert outcome["result"] in results and outcome["status"] == 0 and not outcome["body"] and not outcome["head"], outcome
    assert not guard.requests, "the guard received a request"


@case
def success():
    question, reply = b"q" * 1_000_000, b"r" * 1_500_000
    guard = Guard(behave=answer(reply))
    outcome = transfer(guard, body=question)
    assert (outcome["result"], outcome["status"]) == (OK, 200) and outcome["body"] == reply, outcome["result"]
    (head, body), = guard.requests
    assert body == question and head.startswith(b"POST /v1/responses HTTP/1.1\r\n") and b"\r\nHost: api.openai.com\r\n" in head
    assert b"\r\nAuthorization: Bearer synthetic" in head and guard.handshake == "TLSv1.3" and guard.ended


@case
def untrusted_certificate():
    guard = Guard()
    refused(transfer(guard, root="other-ca.pem"), guard, PEER)


@case
def wrong_name():
    guard = Guard("wrong-name")
    refused(transfer(guard), guard, PEER)


@case
def revoked_certificate():
    guard = Guard("revoked")
    refused(transfer(guard, crls="revoked-crl.pem"), guard, PEER)


@case
def stale_revocation_list():
    guard = Guard()
    refused(transfer(guard, crls="stale.pem"), guard, PEER)


@case
def missing_revocation_list():
    guard = Guard()
    refused(transfer(guard, crls=None), guard, CRL)


@case
def missing_trust_anchor():
    """Without this refusal, libcurl would trust the certificates that come with the Mac."""
    guard = Guard()
    refused(transfer(guard, root=None), guard, CRL)


@case
def oversized_revocation_list():
    exact = Path("fresh.pem").read_bytes()
    exact += b"\n" * (8 * 1024 * 1024 - len(exact))
    Path("largest.pem").write_bytes(exact)
    Path("too-large.pem").write_bytes(exact + b"\n")
    assert transfer(Guard(), crls="largest.pem")["status"] == 200
    guard = Guard()
    refused(transfer(guard, crls="too-large.pem"), guard, CRL)


@case
def pinned_certificate():
    pin = hashlib.sha256(ssl.PEM_cert_to_DER_cert(Path("leaf.pem").read_text())).digest()
    assert transfer(Guard(), pin=pin)["status"] == 200
    guard = Guard()
    refused(transfer(guard, pin=pin[:-1] + bytes([pin[-1] ^ 1])), guard, CANCELLED)


@case
def proxy_settings_are_ignored():
    for name in ("https_proxy", "HTTPS_PROXY", "all_proxy", "ALL_PROXY"):
        os.environ[name] = "http://proxy.invalid:9"
    guard = Guard()
    assert transfer(guard)["status"] == 200 and len(guard.requests) == 1


@case
def path_is_sent_unchanged():
    guard = Guard()
    assert transfer(guard, url=ORIGIN + "/v1/./a/../responses")["status"] == 200
    assert guard.requests[0][0].startswith(b"POST /v1/./a/../responses HTTP/1.1\r\n")


@case
def missing_arguments():
    for name in ("url", "method", "headers", "body", "receive", "cancel", "status"):
        guard = Guard()
        refused(transfer(guard, missing=name), guard, BAD_ARGUMENT)


@case
def classical_key_exchange():
    guard = Guard(group="X25519")
    refused(transfer(guard), guard, TLS)


@case
def old_tls_version():
    guard = Guard(maximum=ssl.TLSVersion.TLSv1_2)
    refused(transfer(guard), guard, TLS)


@case
def redirect_is_not_followed():
    guard = Guard(behave=answer(b"", b"302 Found", b"Location: https://api.openai.com/elsewhere\r\n"))
    outcome = transfer(guard)
    assert (outcome["result"], outcome["status"], len(guard.requests)) == (OK, 302, 1), outcome


@case
def closed_before_answer_is_not_resent():
    guard = Guard(behave=lambda guard, tls: tls.close())
    outcome = transfer(guard)
    assert outcome["result"] in (EMPTY, RECEIVE) and outcome["status"] == 0 and len(guard.requests) == 1, outcome


@case
def closed_during_handshake():
    def leave(guard, plain):
        guard.early = plain.recv(65536)
        plain.close()
    guard = Guard(before_tls=leave)
    outcome = transfer(guard)
    refused(outcome, guard, TLS)
    assert guard.early[:1] == b"\x16" and b"Bearer" not in guard.early


@case
def closed_midway_through_answer():
    def cut(guard, tls):
        answer(b"half", length=1000)(guard, tls)
        time.sleep(0.2)
        tls.close()
    guard = Guard(behave=cut)
    outcome = transfer(guard)
    assert outcome["result"] in (PARTIAL, RECEIVE) and outcome["status"] == 0 and outcome["body"] == b"half", outcome
    assert len(guard.requests) == 1


@case
def silent_provider_ends_at_bound():
    guard = Guard(behave=silent)
    outcome = transfer(guard, seconds=2)
    assert outcome["result"] == TIMED_OUT and 1.8 <= outcome["elapsed"] < 5 and len(guard.requests) == 1, outcome


@case
def silent_handshake_ends():
    def wait(guard, plain):
        while plain.recv(65536):
            pass
    guard = Guard(before_tls=wait)
    outcome = transfer(guard, seconds=60)
    assert outcome["result"] == TIMED_OUT and 4.5 <= outcome["elapsed"] < 8, outcome


@case
def cancelled_call_ends():
    guard = Guard(behave=silent)
    outcome = transfer(guard, cancel=lambda: int(guard.asked.is_set()))
    assert outcome["result"] == CANCELLED and outcome["elapsed"] < 4 and len(guard.requests) == 1, outcome


@case
def cancelled_before_sending():
    guard = Guard()
    refused(transfer(guard, cancel=lambda: 1), guard, CANCELLED)


def moved_clock(function, seconds):
    guard = Guard(behave=silent)

    def move():
        guard.asked.wait(10)
        getattr(ctypes.CDLL(str(Path("probe.dylib").resolve())), function)(ctypes.c_long(seconds))
    return guard, move


@case
def mac_sleep_counts_towards_bound():
    guard, move = moved_clock("probe_sleep", 700)
    outcome = transfer(guard, seconds=600, during=move)
    assert outcome["result"] == TIMED_OUT and outcome["elapsed"] < 4 and len(guard.requests) == 1, outcome


@case
def date_set_back_does_not_extend_bound():
    guard, move = moved_clock("probe_date", -3600)
    outcome = transfer(guard, seconds=2, during=move)
    assert outcome["result"] == TIMED_OUT and 1.8 <= outcome["elapsed"] < 5, outcome


@case
def bound_is_limited():
    for seconds in (0, -1, 901):
        guard = Guard()
        refused(transfer(guard, seconds=seconds), guard, BAD_ARGUMENT)
    guard = Guard()
    assert transfer(guard, seconds=900)["status"] == 200


@case
def only_the_fixed_destination():
    for url in ("https://auth.openai.com/v1/responses", "http://api.openai.com/v1/responses", "https://api.openai.com",
                "https://api.openai.com:8443/", "https://api.openai.com.example/", "https://user@api.openai.com/",
                "https://localhost/"):
        guard = Guard()
        refused(transfer(guard, url=url), guard, BAD_ARGUMENT)


@case
def key_log_is_refused():
    os.environ["SSLKEYLOGFILE"] = str(Path("keys.log").resolve())
    guard = Guard()
    refused(transfer(guard), guard, TLS)
    assert Path("keys.log").stat().st_size == 0  # libcurl creates it when it starts. No key may reach it.


@case
def only_a_connected_private_stream_socket():
    listener = socket.create_server(("127.0.0.1", 0))
    internet = socket.create_connection(listener.getsockname())
    datagram, other = socket.socketpair(socket.AF_UNIX, socket.SOCK_DGRAM)
    read_end, write_end = os.pipe()
    gone, peer = socket.socketpair()
    peer.close()
    # A wrong number may belong to something else. The library does not end or close it.
    for name, descriptor, expected in (
            ("internet", os.dup(internet.fileno()), BAD_ARGUMENT), ("datagram", datagram.detach(), BAD_ARGUMENT),
            ("pipe", read_end, BAD_ARGUMENT), ("unconnected", socket.socket(socket.AF_UNIX).detach(), COULDNT_CONNECT),
            ("peer gone", gone.detach(), COULDNT_CONNECT)):
        outcome = Bridge().call(descriptor)
        assert (outcome["result"], outcome["closes"], outcome["copies"]) == (expected, 0, 0), (name, outcome)
        os.close(descriptor)
        assert (outcome["lookups"], outcome["sockets"], outcome["connects"], outcome["status"]) == (0, 0, 0, 0), (name, outcome)
    internet.sendall(b"still here")
    assert listener.accept()[0].recv(10, socket.MSG_WAITALL) == b"still here"
    for descriptor in (-1, 9999):
        outcome = Bridge().call(descriptor)
        assert (outcome["result"], outcome["closes"], outcome["copies"]) == (BAD_ARGUMENT, 0, 0), outcome


@case
def existing_export_still_connects_itself():
    """Also shows that the probe really sees lookups and connections."""
    listener = socket.create_server(("127.0.0.1", 0))
    guard = Guard("loopback")

    def bridge_tcp():
        plain, _ = listener.accept()
        private = socket.socket(fileno=guard.connect())
        for source, target in ((plain, private), (private, plain)):
            threading.Thread(target=copy, args=(source, target), daemon=True).start()

    def copy(source, target):
        try:
            while data := source.recv(65536):
                target.sendall(data)
            target.shutdown(socket.SHUT_WR)
        except OSError:
            pass
    threading.Thread(target=bridge_tcp, daemon=True).start()
    outcome = Bridge().call(None, url=f"https://localhost:{listener.getsockname()[1]}/v1/responses")
    assert (outcome["result"], outcome["status"], outcome["body"]) == (OK, 200, b"OK"), outcome
    assert outcome["connects"] > 0 and outcome["sockets"] > 0, outcome
    outcome = Bridge().call(None, url="https://confluxor-check.invalid/")  # The probe answers this lookup itself.
    assert outcome["result"] == 6 and outcome["lookups"] > 0, outcome


# Not in the normal list: the parent runs these against a library in which it removed the first of two protections.

def group_checked_after_handshake():
    guard = Guard(group="X25519")
    refused(transfer(guard), guard, CANCELLED)


def certificate_checked_after_handshake():
    guard = Guard()
    refused(transfer(guard, root="other-ca.pem"), guard, CANCELLED)


WEAKENED = {
    group_checked_after_handshake: ('SET(CURLOPT_SSL_EC_CURVES, "X25519MLKEM768");', 'SET(CURLOPT_SSL_EC_CURVES, "X25519");'),
    certificate_checked_after_handshake: ("SET(CURLOPT_SSL_VERIFYPEER, 1L);", "SET(CURLOPT_SSL_VERIFYPEER, 0L);"),
}

if args.case:
    {**CASES, **{function.__name__: function for function in WEAKENED}}[args.case]()
    sys.exit(0)


# ---- the parent: synthetic certificates, then every case ----------------------------------------------------------------

assert sys.platform == "darwin", "this check needs macOS"
assert ssl.OPENSSL_VERSION_INFO >= (3, 5), "this check needs Python with OpenSSL 3.5 or later"
library, openssl = pinned(args.library, args.library_sha256), pinned(args.openssl, args.openssl_sha256)
toolchain = args.toolchain.resolve(strict=True)
environment = {name: value for name, value in os.environ.items() if name != "SSLKEYLOGFILE"}
script, work = Path(__file__).resolve(), Path(tempfile.mkdtemp(prefix="connected-socket-")).resolve()
os.chdir(work)


def run(label, *command):
    with Path(label + ".log").open("x") as log:
        result = subprocess.run(command, stdout=log, stderr=log, timeout=60, env=environment)
    assert result.returncode == 0, f"{label}: {Path(label + '.log').read_text()[-2000:]}"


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
""" + "".join(f"[{name}]\nsubjectAltName=DNS:{host}\nextendedKeyUsage=serverAuth\n" for name, host in (
    ("leaf", "api.openai.com"), ("revoked", "api.openai.com"), ("wrong-name", "auth.openai.com"), ("loopback", "localhost"))))
Path("index.txt").touch()
Path("serial").write_text("1000\n")
Path("crlnumber").write_text("1000\n")
Path("issued").mkdir()
for name in ("ca", "other-ca"):
    run(name, openssl, "req", "-config", "ca.ini", "-x509", "-newkey", "rsa:2048", "-nodes", "-keyout", name + ".key",
        "-out", name + ".pem", "-subj", "/CN=connected socket test root", "-days", "2",
        "-addext", "basicConstraints=critical,CA:TRUE", "-addext", "keyUsage=critical,keyCertSign,cRLSign")
run("fresh", openssl, "ca", "-config", "ca.ini", "-gencrl", "-out", "fresh.pem")
run("stale", openssl, "ca", "-config", "ca.ini", "-gencrl", "-crl_lastupdate", "20200101000000Z",
    "-crl_nextupdate", "20200102000000Z", "-out", "stale.pem")
for name in ("leaf", "revoked", "wrong-name", "loopback"):
    run(name + "-request", openssl, "req", "-config", "ca.ini", "-new", "-newkey", "rsa:2048", "-nodes", "-keyout", name + ".key",
        "-out", name + ".csr", "-subj", "/CN=" + name)
    run(name + "-sign", openssl, "ca", "-batch", "-notext", "-config", "ca.ini", "-extensions", name, "-in", name + ".csr",
        "-out", name + ".pem")
run("revoke", openssl, "ca", "-config", "ca.ini", "-revoke", "revoked.pem")
run("revoked-crl", openssl, "ca", "-config", "ca.ini", "-gencrl", "-out", "revoked-crl.pem")
run("probe", "/usr/bin/cc", "-std=c11", "-Wall", "-Wextra", "-Werror", "-dynamiclib", str(HERE / "connected_socket_probe.c"), "-o", "probe.dylib")


def build(label, source, output, *options):
    run(label, "/usr/bin/cc", "-std=c11", "-Wall", "-Wextra", "-Werror", *options, f"-I{toolchain / 'include'}", str(source),
        *(str(toolchain / "lib" / f"lib{name}.a") for name in ("curl", "ssl", "crypto")), "-lz",
        "-framework", "SystemConfiguration", "-framework", "CoreFoundation", "-o", output)


def second_attempt_is_refused():
    build("once-build", HERE / "connected_socket_once.c", "once")
    run("once", str(work / "once"))


def weakened(function):
    """The check after the handshake must hold on its own when the TLS setting before it is gone."""
    name, (setting, weaker) = function.__name__, WEAKENED[function]
    source = (HERE / "../../../../deploy/crypto/hybrid-curl.c").read_text()
    assert setting in source, "the setting to weaken has moved"
    Path(name + ".c").write_text(source.replace(setting, weaker))
    build(name + "-build", work / (name + ".c"), name + ".dylib", "-dynamiclib")
    isolated(name, str(work / (name + ".dylib")))


def isolated(name, bridge=library):
    command = [sys.executable, "-I", "-B", str(script), "--library", bridge, "--library-sha256", args.library_sha256,
               "--openssl", openssl, "--openssl-sha256", args.openssl_sha256, "--toolchain", str(toolchain), "--case", name]
    with Path(name + ".case.log").open("x") as log:
        result = subprocess.run(command, stdout=log, stderr=log, timeout=45,
                                env={**environment, "DYLD_INSERT_LIBRARIES": str(work / "probe.dylib")})
    assert result.returncode == 0, (Path(name + ".case.log").read_text().strip() or f"ended with {result.returncode}").splitlines()[-1]


EXTRA = {"second_attempt_is_refused": second_attempt_is_refused,
         **{function.__name__: partial(weakened, function) for function in WEAKENED}}


def attempt(name):
    try:
        EXTRA[name]() if name in EXTRA else isolated(name)
        return name, None
    except (AssertionError, subprocess.TimeoutExpired, OSError) as error:
        return name, str(error)[:600]


with ThreadPoolExecutor(4) as pool:
    outcomes = dict(pool.map(attempt, [*EXTRA, *CASES]))
(work / "outcomes.json").write_text(json.dumps(outcomes, indent=2) + "\n")
failed = {name: reason for name, reason in outcomes.items() if reason}
for name, reason in outcomes.items():
    print(("FAIL " + name + ": " + reason) if reason else "ok   " + name)
print(f"Connected socket transfer: {len(outcomes) - len(failed)} passed, {len(failed)} failed. Logs: {work}")
sys.exit(1 if failed else 0)
