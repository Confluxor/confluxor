"""One ChatGPT call through all five parts: the owner's Touch ID helper, the guard, its signed proof, the sender and the native HTTPS library.

macOS only. Real: the helper's own code, the guard's parts and its private socket, the proof, the Worker's handoff, the receiver, the permit ledger,
and the library with its certificate checks. Replaced: the owner and the Secure Enclave (StandIn.swift), OpenAI's sign-in and
model list, OpenAI's answer (a TLS server in this program with a made-up certificate authority), the scheduler's database and the TLS program in
front of the receiver. Every credential is made up and nothing leaves this computer.

There is only one account here. The guard therefore has two doors: this account is the owner at one and the sender at
the other. That three real accounts keep each other out is NOT shown here. The Worker does not ask for proofs or
announce calls yet, so this program does that.

Usage: test_whole_path.py --library BRIDGE --library-sha256 HEX --openssl OPENSSL --openssl-sha256 HEX [--part long|others]
Needs Python with OpenSSL 3.5 or later. It takes about 100 seconds. The call of over 60 seconds has its own guard and sender and runs beside the rest.
"""
import argparse
import base64
import hashlib
import http.client
import json
import os
from pathlib import Path
import select
import shutil
import signal
import socket
import ssl
import struct
import subprocess
import sys
import tempfile
import threading
import time
import traceback
import uuid

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[3]
TOKEN = "access-new"  # What the simulated sign-in gives.
DEPLOYMENT, PROFILE, MODEL = str(uuid.uuid4()), "second", "model-1"
parser = argparse.ArgumentParser()
for option in ("library", "openssl"):
    parser.add_argument("--" + option, type=Path, required=True)
    parser.add_argument(f"--{option}-sha256", required=True)
parser.add_argument("--part", choices=("long", "others"), help="only the call of over 60 seconds, or only the rest")
args = parser.parse_args()
if sys.platform != "darwin" or os.geteuid() == 0:
    sys.exit("Run on macOS, not as root.")


def pinned(path, digest):
    path = path.resolve(strict=True)
    assert hashlib.sha256(path.read_bytes()).hexdigest() == digest.lower(), f"{path.name} differs from its pin"
    return path


LIBRARY, OPENSSL = pinned(args.library, args.library_sha256), pinned(args.openssl, args.openssl_sha256)


def need(condition, detail):
    if not condition:
        raise AssertionError(str(detail)[:600])


def wait(condition, detail, seconds=10):
    end = time.monotonic() + seconds
    while not (value := condition()):
        need(time.monotonic() < end, detail)
        time.sleep(0.02)
    return value


class OpenAi:
    """OpenAI's answer to a call. A prompt that starts with HOLD is answered only after release()."""

    def __init__(self, folder):
        self.folder, self.leaf = folder, "leaf"
        self.calls, self.connections = [], 0
        self.released = threading.Event()
        self.listener = socket.create_server(("127.0.0.1", 0))
        self.port = self.listener.getsockname()[1]
        threading.Thread(target=self.accept, daemon=True).start()

    def accept(self):
        while True:
            connection, _ = self.listener.accept()
            self.connections += 1
            threading.Thread(target=self.serve, args=(connection,), daemon=True).start()

    def serve(self, plain):
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.load_cert_chain(self.folder / (self.leaf + ".pem"), self.folder / (self.leaf + ".key"))
        try:
            plain.settimeout(20)
            tls, data = context.wrap_socket(plain, server_side=True), b""
            while b"\r\n\r\n" not in data:
                if not (more := tls.recv(65536)):
                    return
                data += more
            head, body = data.split(b"\r\n\r\n", 1)
            headers = dict(line.lower().split(": ", 1) if i else ("line", line) for i, line in enumerate(head.decode().split("\r\n")))
            while len(body) < int(headers["content-length"]):
                body += tls.recv(65536)
            text = body.decode()
            call = {"line": headers["line"], "host": headers["host"], "bearer": headers["authorization"], "tls": tls.version(), "body": text, "ended": None}
            self.calls.append(call)
            while "HOLD" in text and not self.released.is_set():
                if select.select([tls], [], [], 0.05)[0] and tls.recv(1) == b"":
                    raise ConnectionError
            completed = {"type": "response.completed", "response": {"object": "response", "model": MODEL, "status": "completed",
                "usage": {"input_tokens": 13, "input_tokens_details": {"cached_tokens": 0}, "output_tokens": 3, "total_tokens": 16},
                "output": [{"type": "message", "role": "assistant", "status": "completed", "content": [{"type": "output_text", "text": "made-up answer"}]}]}}
            answer = ("data: " + json.dumps(completed) + "\n\n").encode()
            tls.sendall(b"HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nContent-Length: %d\r\n\r\n" % len(answer) + answer)
            call["answered"] = True
            tls.recv(1)
            call["ended"] = time.monotonic()
        except OSError:
            if self.calls and "call" in locals():
                call["ended"] = time.monotonic()
        finally:
            plain.close()

    def named(self, prompt):
        return [call for call in self.calls if prompt in call["body"]]


class Program:
    """One of the two .NET programs. It answers JSON lines."""

    def __init__(self, command, log):
        self.log = open(log, "ab")
        self.process = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=self.log, text=True,
                                        env={**os.environ, "DOTNET_EnableDiagnostics": "0"})
        self.first = json.loads(self.process.stdout.readline() or '{"error": "did not start"}')
        need("error" not in self.first, Path(log).read_text()[-600:])

    def ask(self, line):
        self.process.stdin.write(line + "\n")
        self.process.stdin.flush()
        return json.loads(self.process.stdout.readline())

    def stop(self, kill=False):
        if kill:
            self.process.send_signal(signal.SIGKILL)
        else:
            self.process.stdin.close()
        self.process.wait(30)
        self.log.close()


class Sender(Program):
    """The sender and the Worker's side. Several commands can run at once."""

    def __init__(self, *arguments):
        super().__init__(*arguments)
        self.lock, self.number, self.answers = threading.Condition(), 0, {}
        threading.Thread(target=self.read, daemon=True).start()

    def read(self):
        for line in self.process.stdout:
            answer = json.loads(line)
            with self.lock:
                self.answers[answer["id"]] = answer["answer"]
                self.lock.notify_all()

    def begin(self, do, **details):
        with self.lock:
            self.number += 1
            number = self.number
            self.process.stdin.write(json.dumps({"id": number, "do": do, **details}) + "\n")
            self.process.stdin.flush()
        return number

    def finished(self, number, seconds=30):
        with self.lock:
            need(self.lock.wait_for(lambda: number in self.answers, seconds), "the sender did not answer")
            answer = self.answers[number]
        need("error" not in answer, answer)
        return answer

    def do(self, do, **details):
        return self.finished(self.begin(do, **details))


def build(folder):
    """Builds the two .NET programs and the owner's helper with its stand-in for the owner."""
    for name in ("GuardHost", "SenderHost"):
        built = subprocess.run(["dotnet", "build", str(HERE / name), "--disable-build-servers", "-p:UseSharedCompilation=false", "-v", "quiet"],
                               capture_output=True, text=True, timeout=900)
        need(built.returncode == 0, built.stdout[-600:])
    shutil.copyfile(ROOT / "deploy/distribution/native/LocalIdentitySigner.swift", folder / "main.swift")
    subprocess.run(["/usr/bin/swiftc", "-O", "-target", "arm64-apple-macos14.0", "-warnings-as-errors", "-module-cache-path", str(folder / "cache"),
                    "-D", "CONFLUXOR_STAND_IN", str(folder / "main.swift"), str(ROOT / "tests/independent/owner-approval/StandIn.swift"), "-o", str(folder / "helper")],
                   check=True, timeout=600)
    return folder / "helper"


class World:
    def __init__(self, folder, helper):
        self.folder = folder
        for name in ("owner", "gate", "receiver", "signin", "proofkey", "senderhome", "ledger", "keys"):
            (folder / name).mkdir(0o700)
        for name in ("installer", "programs"):
            (folder / name).mkdir()
            (folder / name).chmod(0o755)
        self.certificates()
        self.openai = OpenAi(folder / "tls")
        self.program = self.programs(helper)
        self.limit = folder / "installer/network-limit"
        self.limit.write_text("made-up network limit\n")
        self.notes = folder / "notes"
        self.notes.touch()
        self.helper_settings = folder / "installer/guard.json"
        self.helper_settings.write_text(json.dumps({"version": 1, "ownerUserId": os.geteuid(), "senderUserId": 451, "guardUserId": 450,
                                                    "socketDirectory": str(folder / "owner"), "signInDirectory": str(folder / "signin")}))
        enrolled = self.touch("chatgpt-enroll", folder / "keys/chatgpt-approval-key")
        need(enrolled.returncode == 0, enrolled.stderr)
        self.approval_key = enrolled.stdout.strip()
        self.guard = self.sender = None
        self.sequence = 0

    def certificates(self):
        tls = self.folder / "tls"
        tls.mkdir(0o700)

        def run(*command):
            subprocess.run([OPENSSL, *command], check=True, capture_output=True, cwd=tls)
        names = {"leaf": "api.openai.com", "wrong-name": "auth.openai.com"}
        (tls / "ca.ini").write_text("""[req]
distinguished_name=name
[name]
[ca]
default_ca=local
[local]
database=index.txt
serial=serial
crlnumber=crlnumber
new_certs_dir=.
certificate=ca.pem
private_key=ca.key
default_md=sha256
default_days=2
default_crl_days=1
policy=policy
[policy]
commonName=supplied
""" + "".join(f"[{name}]\nsubjectAltName=DNS:{host}\nextendedKeyUsage=serverAuth\n" for name, host in names.items()))
        (tls / "index.txt").touch()
        (tls / "serial").write_text("1000\n")
        (tls / "crlnumber").write_text("1000\n")
        run("req", "-config", "ca.ini", "-x509", "-newkey", "rsa:2048", "-nodes", "-keyout", "ca.key", "-out", "ca.pem", "-subj", "/CN=whole path test root",
            "-days", "2", "-addext", "basicConstraints=critical,CA:TRUE", "-addext", "keyUsage=critical,keyCertSign,cRLSign")
        run("x509", "-in", "ca.pem", "-outform", "DER", "-out", "root.der")
        for name in names:
            run("req", "-config", "ca.ini", "-new", "-newkey", "rsa:2048", "-nodes", "-keyout", name + ".key", "-out", name + ".csr", "-subj", "/CN=" + name)
            run("ca", "-batch", "-notext", "-config", "ca.ini", "-extensions", name, "-in", name + ".csr", "-out", name + ".pem")
        run("ca", "-config", "ca.ini", "-gencrl", "-out", "revocations.pem")

    def programs(self, helper):
        # The programs that the guard measures. A copy, because one check changes the sender's.
        for name in ("GuardHost", "SenderHost"):
            shutil.copytree(HERE / name / "bin/Debug/net10.0", self.folder / "programs" / name)
        self.helper = helper
        return self.folder / "programs/SenderHost"

    # The installer's part

    def start_guard(self, route):
        file = self.folder / "guard-host.json"
        file.write_text(json.dumps({"ownerSocketDirectory": str(self.folder / "owner"), "senderSocketDirectory": str(self.folder / "gate"),
            "signInDirectory": str(self.folder / "signin"), "proofKeyDirectory": str(self.folder / "proofkey"), "ownerApprovalKey": self.approval_key,
            "providerPort": self.openai.port, "proof": {"deployment": DEPLOYMENT, "profile": PROFILE, "provider": "chatgpt-direct", "model": MODEL,
                "routeSha256": route, "destination": "https://api.openai.com/v1/responses", "senderDirectory": str(self.program),
                "tlsHelperFile": "/usr/bin/true", "networkLimitFile": str(self.limit)}}))
        self.guard = Program(["dotnet", str(self.folder / "programs/GuardHost/Confluxor.CredentialGuard.Checks.dll"), str(file)], self.folder / "guard.log")

    def install(self, facts):
        file = self.folder / "sender-host.json"
        settings = {"installer": str(self.folder / "installer"), "sender": str(self.folder / "senderhome"), "ledger": str(self.folder / "ledger"),
            "receiverSockets": str(self.folder / "receiver"), "guardSockets": str(self.folder / "gate"), "deployment": DEPLOYMENT, "profile": PROFILE,
            "model": MODEL, "proofKey": self.guard.first["proofKey"], "account": facts["accountSha256"], "guard": facts["guardSha256"],
            "program": facts["senderSha256"], "networkLimit": facts["networkLimitSha256"], "tlsHelper": "/usr/bin/true", "library": str(LIBRARY),
            "root": str(self.folder / "tls/root.der"), "revocations": str(self.folder / "tls/revocations.pem")}
        file.write_text(json.dumps(settings))
        self.sender_command = ["dotnet", str(self.program / "Confluxor.Workflows.Tests.dll")]
        done = subprocess.run([*self.sender_command, "install", str(file)], capture_output=True, text=True, timeout=60)
        need(done.returncode == 0, done.stderr[-600:])
        installed = json.loads(done.stdout)
        file.write_text(json.dumps({**settings, "pin": installed["pin"], "transportPin": installed["transportPin"]}))
        self.sender_command += ["serve", str(file)]
        return installed["routeSha256"]

    def start_sender(self):
        self.sender = Sender(self.sender_command, self.folder / "sender.log")

    # The owner, and what the Worker will ask later

    def ask(self, door, operation, details=None):
        message = json.dumps({"version": 1, "provider": "chatgpt", "operation": operation, **({"details": details} if details else {})}).encode()
        with socket.socket(socket.AF_UNIX) as connection:
            connection.settimeout(30)
            connection.connect(str(self.folder / door / "guard.sock"))
            connection.sendall(struct.pack(">I", len(message)) + message)
            length, = struct.unpack(">I", connection.recv(4, socket.MSG_WAITALL))
            return json.loads(connection.recv(length, socket.MSG_WAITALL))

    def owner(self, operation, details=None):
        answer = self.ask("owner", operation, details)
        need("refused" not in answer, f"{operation}: {answer}")
        return answer.get("details", {})

    def status(self):
        return self.owner("status")

    def touch(self, *arguments, **steer):
        """The owner's helper. The stand-in agrees to every question."""
        return subprocess.run([str(self.helper), *map(str, arguments)], stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=60,
                              env={"STAND_IN_NOTES": str(self.notes), "STAND_IN_PEER": "450", **steer})

    def approve(self, kind, **steer):
        operation = str(uuid.uuid4())
        self.owner(kind, {"operation": operation, "revision": self.status()["revision"]})
        self.notes.write_text("")
        return self.touch("chatgpt-approve", self.folder / "keys/chatgpt-approval-key", self.helper_settings, kind, operation, **steer)

    def sign_in(self):
        done = self.approve("sign-in")
        need((done.returncode, done.stdout) == (0, "approved\n"), done.stderr)
        link = next(line[8:] for line in self.notes.read_text().splitlines() if line.startswith("BROWSER "))
        host, path = self.guard.ask("follow " + link)["back"].removeprefix("http://").split("/", 1)
        browser = http.client.HTTPConnection(host, timeout=30)
        browser.request("GET", "/" + path)
        need(browser.getresponse().status == 200, "the browser's return")
        need(self.status()["state"] == "confirmation-needed", self.status())

    def confirm(self):
        done = self.approve("confirm")
        need((done.returncode, done.stdout) == (0, "approved\n"), done.stderr)
        need("owner+test@example.com" in self.notes.read_text(), "the question names the account")
        need(self.status()["state"] == "signed-in", self.status())

    def renew(self, dispatch=None):
        """A proof from the guard, or the reason why there is none."""
        answer = self.ask("owner", "renew", {"dispatch": dispatch} if dispatch else None)
        return base64.b64decode(answer["details"]["proof"]).decode() if "details" in answer else answer["refused"]

    @staticmethod
    def facts(proof):
        return json.loads(base64.b64decode(json.loads(proof)["payload"]))

    def prove(self):
        # After a new sign-in the guard waits until 15 seconds have passed since its last question to ChatGPT.
        proof = wait(lambda: (p := self.renew()) != "unavailable" and p, "no proof: " + self.log("guard")[-300:], 20)
        answer = self.sender.do("prove", proof=proof)
        need(answer["refusal"] == "None", answer)
        self.last = proof
        return proof

    def prepare(self, prompt, seconds=60, announce=True, **details):
        call = self.sender.do("prepare", prompt=prompt, seconds=seconds, **details)
        if announce:
            self.owner("announce", {name: call[name] for name in ("dispatch", "permitSha256", "permitDeadlineUnixMs")})
        return call

    def start(self, prompt, seconds=60):
        """A call that OpenAI has received and not yet answered."""
        call = self.prepare(prompt, seconds)
        call["number"] = self.sender.begin("send", dispatch=call["dispatch"])
        wait(lambda: self.openai.named(prompt), f"{prompt} did not arrive: " + self.logs())
        return call

    def outcome(self, call):
        answer = self.sender.do("outcome", dispatch=call["dispatch"])
        return json.loads(answer["body"])["receipt"] if answer["status"] == 200 else None

    def fenced(self, call):
        """The sender itself has used up the permit. Reading the outcome would do that too, so this looks first."""
        return (self.folder / "ledger" / (uuid.UUID(call["work"]).hex + ".inference-permit")).is_dir()

    def refused_unsent(self, prompt, reason, call=None, proof=None):
        """The sender refuses, OpenAI gets nothing, not even a connection, and the ledger says that it was not sent."""
        before = self.openai.connections
        call = call or self.prepare(prompt)
        already = len(self.log("sender"))
        if proof is None:
            answer = self.sender.do("send", dispatch=call["dispatch"])
            need(answer["status"] == "PolicyUnavailable" and answer["text"] is None, answer)
        else:
            answer = self.sender.do("raw", dispatch=call["dispatch"], proof=proof)
            need(answer["status"] == 200 and json.loads(answer["body"])["notSent"], answer)
        need(f"reason={reason}\n" in self.log("sender")[already:], f"expected {reason}: {self.log('sender')[already:]}")
        need(not self.openai.named(prompt) and self.openai.connections == before, "OpenAI was reached")
        need(self.fenced(call) and (self.outcome(call) or {}).get("notSent") is True, "the ledger does not say that it was not sent")

    def uncertain(self, call, prompt):
        """A call that was cut after it left. It counts as uncertain, never as unsent, and is not sent again."""
        answer = self.sender.finished(call["number"])
        need(answer["status"] not in ("Succeeded", "PolicyUnavailable") and answer["text"] is None, answer)
        need(not (self.outcome(call) or {}).get("notSent"), "recorded as not sent")
        need(len(self.openai.named(prompt)) == 1, "sent again")
        return answer

    def works(self, prompt):
        call = self.prepare(prompt)
        answer = self.sender.do("send", dispatch=call["dispatch"])
        need((answer["status"], answer["text"], answer["input"]) == ("Succeeded", "made-up answer", 13), f"{answer} {self.logs()}")
        need(len(self.openai.named(prompt)) == 1, "not exactly one request")
        return call

    def log(self, name):
        file = self.folder / (name + ".log")
        return file.read_text() if file.exists() else ""

    def logs(self):
        return "sender: " + self.log("sender")[-300:] + " guard: " + self.log("guard")[-200:]

    def close(self):
        self.openai.released.set()
        for program in (self.sender, self.guard):
            if program and program.process.poll() is None:
                program.stop(kill=True)


CHECKS = []


def check(function):
    CHECKS.append(function)
    return function


@check
def first_sign_in_and_the_first_route(world):
    """Before the first sign-in nobody knows the account, so the guard starts with a route of 64 zeros."""
    world.start_guard("0" * 64)
    need(world.status()["state"] == "signed-out" and world.renew() == "unavailable", "a proof without a sign-in")
    declined = world.approve("sign-in", STAND_IN_OWNER="dismisses")
    need(declined.returncode == 4 and world.status()["lastAttempt"]["result"] == "declined", world.status())
    world.sign_in()
    need(world.renew() == "unavailable", "a proof before the owner confirmed")
    world.confirm()
    world.zeros = world.renew()
    facts = world.facts(world.zeros)["binding"]
    need(facts["routeSha256"] == "0" * 64, facts)
    route = world.install(facts)
    world.guard.stop()
    world.start_guard(route)
    need(world.status()["state"] == "signed-in", "the sign-in did not survive the restart")
    world.start_sender()


@check
def no_proof(world):
    before = world.openai.connections
    call = world.sender.do("prepare", prompt="no proof", seconds=60)
    already = world.log("sender")
    answer = world.sender.do("send", dispatch=call["dispatch"])
    need(answer["status"] == "PolicyUnavailable" and answer["sent"] == 0 and world.log("sender") == already, "the Worker asked the sender without a proof")
    need(world.sender.do("raw", dispatch=call["dispatch"])["status"] == 403, "the sender took a call without a proof")
    need(world.openai.connections == before, "OpenAI was reached")


@check
def one_whole_call(world):
    world.prove()
    call = world.works("the first question")
    seen, = world.openai.named("the first question")
    need((seen["line"], seen["host"], seen["tls"]) == ("POST /v1/responses HTTP/1.1", "api.openai.com", "TLSv1.3"), seen)
    need(seen["bearer"] == "bearer " + TOKEN, "another token")
    outcome = world.outcome(call)
    need(outcome["text"] == "made-up answer" and not outcome.get("notSent"), outcome)
    world.used = call
    # The sender now holds a good proof. A request that brings none is still refused, before anything else happens.
    before, already, call = world.openai.connections, world.log("sender"), world.prepare("without the header")
    answer = world.sender.do("raw", dispatch=call["dispatch"])
    need(answer["status"] == 403 and not world.fenced(call) and world.log("sender") == already, answer)
    need(world.openai.connections == before, "OpenAI was reached")


@check
def used_permit(world):
    """Neither the same call nor a new permit for the same work is sent again."""
    before = world.openai.connections
    world.prove()
    answer = world.ask("owner", "announce", {name: world.used[name] for name in ("dispatch", "permitSha256", "permitDeadlineUnixMs")})
    need(answer.get("refused") == "not-permitted", answer)
    already = len(world.log("sender"))
    again = world.sender.do("send", dispatch=world.used["dispatch"])
    need(again["status"] == "PolicyUnavailable" and again["text"] is None and world.openai.connections == before, again)
    need("stage=guard reason=proof-not-usable\n" in world.log("sender")[already:], "another reason: " + world.log("sender")[already:])
    second = world.prepare("the same work again", dispatch=world.used["dispatch"])
    need(second["dispatch"] != world.used["dispatch"], "the same dispatch")
    already = len(world.log("sender"))
    answer = world.sender.do("send", dispatch=second["dispatch"])
    need(answer["status"] == "InvalidOutput" and answer["text"] is None, answer)
    need("reason=transport\n" in world.log("sender")[already:], "another reason: " + world.log("sender")[already:])
    # The guard opened a connection, so the ledger is what stopped it. No request went over it.
    need(not world.openai.named("the same work again") and len(world.openai.named("the first question")) == 1, "sent again")
    need(world.openai.connections == before + 1, "not exactly one connection")
    need(world.outcome(second) is None, "the second permit has a result")
    need(world.outcome(world.used)["text"] == "made-up answer", "the first result was lost")


@check
def call_that_the_worker_did_not_announce(world):
    world.prove()
    world.refused_unsent("not announced", "guard-not-permitted", world.prepare("not announced", announce=False))
    call = world.prepare("another permit", announce=False)
    world.owner("announce", {"dispatch": call["dispatch"], "permitSha256": "A" * 64, "permitDeadlineUnixMs": call["permitDeadlineUnixMs"]})
    world.refused_unsent("another permit", "guard-not-permitted", call)


@check
def each_door_has_its_own_requests(world):
    for operation in ("token", "connect"):
        need(world.ask("owner", operation).get("refused") == "not-permitted", "the owner may ask " + operation)
    for operation in ("announce", "renew", "sign-in", "confirm", "sign-out", "status", "challenge", "approve", "cancel", "decline"):
        need(world.ask("gate", operation).get("refused") == "not-permitted", "the sender may ask " + operation)


@check
def proof_for_another_route(world):
    """The proof from before the first route. Its signature is right."""
    need(world.sender.do("prove", proof=world.zeros)["refusal"] == "Binding", "the Worker took it")
    world.prove()
    world.refused_unsent("another route", "proof-binding", proof=world.zeros)


@check
def wrong_program_hash(world):
    """The guard measures the sender's program itself. A changed file stops every call."""
    changed = world.program / "Confluxor.Workflows.Tests.pdb"
    good = changed.read_bytes()
    known = world.facts(world.prove())["binding"]["senderSha256"]
    changed.write_bytes(good + b"changed")
    try:
        # The guard measures again with its next question to ChatGPT, at most 15 seconds later.
        proof = wait(lambda: (p := world.renew()).startswith("{") and world.facts(p)["binding"]["senderSha256"] != known and p, "not measured again", 30)
        need(world.sender.do("prove", proof=proof)["refusal"] == "Binding", "the Worker took it")
        world.refused_unsent("a changed program", "proof-binding", proof=proof)
    finally:
        changed.write_bytes(good)
    wait(lambda: (p := world.renew()).startswith("{") and world.facts(p)["binding"]["senderSha256"] == known, "not measured again", 30)
    world.prove()
    world.works("the right program again")


@check
def wrong_certificate_at_the_other_end(world):
    """The guard's connection leads to another server. The library sends it neither the token nor the question."""
    world.prove()
    before = world.openai.connections
    world.openai.leaf = "wrong-name"
    try:
        call = world.prepare("wrong server")
        answer = world.sender.do("send", dispatch=call["dispatch"])
    finally:
        world.openai.leaf = "leaf"
    need(world.openai.connections == before + 1, "the other server was never reached")
    need(answer["status"] == "UnknownProviderOutcome" and answer["text"] is None and not world.openai.named("wrong server"), answer)
    need(world.fenced(call) and not (world.outcome(call) or {}).get("notSent"), "recorded as not sent")


@check
def sign_out_during_a_call(world):
    world.prove()
    call, waiting = world.start("HOLD sign-out"), world.prepare("after the sign-out")
    began = time.monotonic()
    world.owner("sign-out", {"operation": str(uuid.uuid4()), "revision": world.status()["revision"]})
    wait(lambda: world.openai.named("HOLD sign-out")[0]["ended"], "the call stayed open", 3)
    need(world.openai.named("HOLD sign-out")[0]["ended"] - began < 2, "the call ended late")
    world.uncertain(call, "HOLD sign-out")
    wait(lambda: world.status()["state"] == "signed-out", "not signed out")
    need(any("refresh-new" in line for line in world.guard.ask("endings")["endings"]), "the session at OpenAI was not ended")
    # The Worker's last proof is still good for some seconds. The guard has no token any more.
    world.refused_unsent("after the sign-out", "guard-unavailable", waiting)
    need(world.renew() == "unavailable", "a proof after the sign-out")
    world.sign_in()
    # The guard asks ChatGPT at most once in 15 seconds and has no answer for this sign-in until then. Only after that does a refusal show the missing confirmation.
    asked = time.monotonic()
    while time.monotonic() - asked < 16:
        need(world.renew() == "unavailable", "a proof before the new confirmation")
        time.sleep(0.5)
    world.confirm()
    need(world.renew().startswith("{"), "something other than the confirmation was missing")
    world.prove()
    world.works("after a new sign-in")


@check
def withdrawal_during_a_call(world):
    """The administrator's stop: the file "withdrawn", which refuses new calls, and then the guard's end, which ends the open ones."""
    world.prove()
    call, waiting = world.start("HOLD withdrawal"), world.prepare("after the withdrawal")
    withdrawn = world.folder / "senderhome/withdrawn"
    withdrawn.touch(0o600)
    world.refused_unsent("after the withdrawal", "ended-before-claim", waiting)
    need(world.openai.named("HOLD withdrawal")[0]["ended"] is None, "the file alone ended the open call")
    world.guard.stop()
    wait(lambda: world.openai.named("HOLD withdrawal")[0]["ended"], "the call stayed open", 3)
    world.uncertain(call, "HOLD withdrawal")
    withdrawn.unlink()
    world.start_guard(world.facts(world.last)["binding"]["routeSha256"])
    world.prove()
    world.works("after the withdrawal ended")


@check
def guard_killed_during_a_call(world):
    world.prove()
    call, waiting = world.start("HOLD kill"), world.prepare("announced before the restart")
    world.guard.stop(kill=True)
    wait(lambda: world.openai.named("HOLD kill")[0]["ended"], "the call stayed open", 3)
    world.uncertain(call, "HOLD kill")
    world.refused_unsent("without a guard", "guard-unreachable", world.prepare("without a guard", announce=False))
    world.start_guard(world.facts(world.last)["binding"]["routeSha256"])
    need(world.status()["state"] == "signed-in", world.status())
    # The Worker's proof is still valid, but the new guard remembers neither the announcement nor its own last proof.
    world.refused_unsent("announced before the restart", "guard-not-permitted", waiting)
    world.refused_unsent("before a new proof", "guard-unavailable")
    before = world.facts(world.last)["sequence"]
    need(world.facts(world.prove())["sequence"] > before, "the numbers went back")
    world.works("after the restart")


@check
def call_over_60_seconds(world):
    """Two calls start with one proof. Only the first is renewed. Meanwhile that proof expires, with every other effect that has."""
    old = world.prove()
    renewed, left = world.start("HOLD renewed", 110), world.start("HOLD not renewed", 110)
    began, started = time.monotonic(), time.time()
    expires = world.facts(old)["expiresUnixMs"] / 1000
    numbers = []
    while time.monotonic() - began < 75:
        time.sleep(0.2)
        if len(numbers) < 3 and time.monotonic() - began > 20 * (len(numbers) + 1):
            proof = world.renew(renewed["dispatch"])
            need(proof.startswith("{"), proof)
            facts = world.facts(proof)
            need(facts["call"]["dispatch"] == renewed["dispatch"] and facts["expiresUnixMs"] - facts["observedUnixMs"] <= 60000, facts)
            need(world.sender.do("prove", proof=proof)["refusal"] == "Call", "a call's proof was taken for a new call")
            numbers.append(facts["sequence"])
        if time.time() < expires - 1:
            need(world.openai.named("HOLD not renewed")[0]["ended"] is None, "ended before its proof did")
    need(time.time() > expires, "too short")
    ended = world.openai.named("HOLD not renewed")[0]["ended"]
    need(ended and abs(ended - began - (expires - started)) < 2, "not ended with its proof")
    world.uncertain(left, "HOLD not renewed")
    need(world.renew(left["dispatch"]) == "not-permitted", "the ended call was renewed")
    need(len(numbers) == 3 and world.facts(old)["sequence"] < numbers[0] < numbers[1] < numbers[2], f"the numbers of the proofs: {numbers}")
    need(world.openai.named("HOLD renewed")[0]["ended"] is None, "the renewed call ended")
    # The expired proof, at the Worker, at the sender and at the guard's own exit
    before = world.openai.connections
    call, already = world.prepare("expired at the Worker"), world.log("sender")
    answer = world.sender.do("send", dispatch=call["dispatch"])
    need(answer["status"] == "PolicyUnavailable" and answer["sent"] == 0, "the Worker sent with an expired proof")
    need(not world.fenced(call) and world.log("sender") == already, "the sender was asked")
    call, already = world.prepare("expired at the sender"), len(world.log("sender"))
    answer = world.sender.do("raw", dispatch=call["dispatch"], proof=old)
    need(answer["status"] == 403 and not world.fenced(call), answer)
    need("stage=permit reason=gateway-qualification\n" in world.log("sender")[already:], "another reason: " + world.log("sender")[already:])
    need((world.outcome(call) or {}).get("notSent") is True, "the Worker's later question did not settle it as not sent")
    asked = world.prepare("expired at the guard")
    answer = world.ask("gate", "connect", {name: asked[name] for name in ("dispatch", "permitSha256")})
    need(answer.get("refused") == "unavailable" and world.openai.connections == before, answer)
    world.openai.released.set()
    answer = world.sender.finished(renewed["number"])
    need((answer["status"], answer["text"]) == ("Succeeded", "made-up answer"), answer)
    need(len(world.openai.named("HOLD renewed")) == 1, "sent again")
    world.prove()
    world.works("after a long call")
    world.refused_unsent("the old proof beside a new one", "proof-expired", proof=old)


@check
def secrets_stay_where_they_belong(world):
    """The access token reaches only OpenAI. The refresh token and the email stay with the guard, and the sign-in link goes only to the browser."""
    for secret, allowed in ((TOKEN, {"signin"}), ("refresh-new", {"signin"}), ("test@example.com", {"signin", "notes"}), ("the first question", set()),  # .NET writes the "+" of the address as an escape.
                            ("api/accounts/authorize", {"notes"})):  # The notes are the stand-in for the browser and the owner's screen.
        found = {str(file.relative_to(world.folder)).split("/")[0] for file in world.folder.rglob("*")
                 if file.is_file() and "programs" not in file.parts and secret.encode() in file.read_bytes()}
        need(found <= allowed, f"{secret} is also in {found - allowed}")
        need("signin" in found or "signin" not in allowed, f"{secret} was not found where it belongs, so this search shows nothing")


def run(folder, helper, checks, results):
    """Runs these checks in this order, with one guard, one sender and one stand-in for OpenAI."""
    world = None
    try:
        folder.mkdir()
        world = World(folder, helper)
        for function in checks:
            try:
                function(world)
                results.append(True)
                print("PASS " + function.__name__, flush=True)
            except Exception as error:
                results.append(False)
                where = [line.lineno for line in traceback.extract_tb(error.__traceback__) if line.filename == __file__]
                print(f"FAIL {function.__name__} (lines {where}): {type(error).__name__}: {error}", flush=True)
                if function is CHECKS[0]:
                    break
    except Exception as error:
        results.append(False)
        print(f"FAIL the fixture: {type(error).__name__}: {error}", flush=True)
    finally:
        if world:
            world.close()


def main():
    os.umask(0o022)
    folder = Path(tempfile.mkdtemp(prefix="wp-")).resolve()  # Private to this account.
    results = []
    try:
        (folder / "build").mkdir()
        helper = build(folder / "build")
        long = [first_sign_in_and_the_first_route, call_over_60_seconds]
        others = [function for function in CHECKS if function is not call_over_60_seconds]
        parts = [threading.Thread(target=run, args=(folder / name, helper, checks, results))
                 for name, checks in (("long", long), ("others", others)) if args.part in (None, name)]
        for part in parts:
            part.start()
        for part in parts:
            part.join()
    finally:
        shutil.rmtree(folder)
    print(f"Whole path: {results.count(True)} passed, {results.count(False)} failed, 0 skipped.")
    return 0 if results and all(results) else 1


if __name__ == "__main__":
    sys.exit(main())
