"""Disposable loopback-only stock GitHub acquisition and draft fixture."""
import argparse
import base64
import contextlib
import hashlib
import http.server
import json
import os
from pathlib import Path
import re
import shutil
import shlex
import signal
import socket
import ssl
import subprocess
import tempfile
import threading
import time
import urllib.parse
import uuid

parser = argparse.ArgumentParser()
parser.add_argument("--cleanup", action="store_true", help="Remove this run's disposable repository and credentials on exit.")
parser.add_argument("--git", required=True, type=Path)
parser.add_argument("--openssl", required=True, type=Path)
parser.add_argument("--repository", default="team/source")
parser.add_argument("--repository-id", default=9281, type=int)
args = parser.parse_args()
if not 0 < args.repository_id < 2**63 or not re.fullmatch(r"[a-z][a-z0-9-]{0,38}/[a-z][a-z0-9-]{0,38}", args.repository):
    parser.error("expected a bounded disposable repository identity")
for tool in (args.git, args.openssl):
    if not tool.is_absolute() or not tool.is_file() or not os.access(tool, os.X_OK):
        parser.error("fixture executables must be detected, absolute, and executable")
ROOT = Path(tempfile.mkdtemp(prefix="at03-draft-fixture-", dir=Path.cwd()))
GIT = str(args.git)
OPENSSL = str(args.openssl)
SAFE = {"GIT_CONFIG_NOSYSTEM": "1", "GIT_CONFIG_GLOBAL": "/dev/null", "GIT_ALLOW_PROTOCOL": "file"}
NAME = args.repository
ID = args.repository_id
CHECKOUT = ROOT / "checkout"
EXPORTS = ROOT / "exports"
BARE = EXPORTS / (NAME + ".git")
CUSTODY = ROOT / "custody"
CERT = ROOT / "leaf.pem"
KEY = ROOT / "leaf.key"
REQUESTS = ROOT / "requests.log"
PUBLICATION_REQUESTS = ROOT / "publication-requests.log"
WRITES = ROOT / "git-writes.jsonl"
OVERLAP = ROOT / "upload-overlap.jsonl"
HELD = ROOT / "upload-held"
PULLS = ROOT / "pulls.json"
STATE = ROOT / "git-api-state.json"
PUBLICATION_WITHDRAWN = ROOT / "publication-owner-withdrawn"
BRANCH_STORED = ROOT / "publication-branch-stored"
ENDPOINT = Path.cwd() / "endpoint-at03.json"
WORK_SOURCE = "disposable-at05-work-source-token"
READ_API = "disposable-at03-api-token"
READ_GIT = "disposable-loopback-fixture-token"
SECOND_API = "disposable-at03-second-api-token"
SECOND_GIT = "disposable-at03-second-git-token"
PUBLICATION_API = "disposable-at03-publication-api-token"
PUBLICATION_GIT = "disposable-at03-git-write-token"
DRAFT_BRANCH = re.compile(r"orchestrix/draft/[0-9a-f]{64}\Z")
OID = re.compile(r"[0-9a-f]{40}\Z")
MARKER = re.compile(r"<!-- orchestrix-draft:([0-9a-f]{64}|[0-9A-F]{64}) -->\Z")
# The open findings that an approval covers, quoted in a code block that their text cannot close.
FINDINGS = r"(?:(?:The independent review accepted this candidate with these open findings:|This candidate passed the required checks, but the independent review found errors that are still open. All open findings:)\n\n(~{3,})text\n(?:(?!\1).+\n)+\1\n\n)?"
LOCK = threading.RLock()
GATE = threading.Condition()
HOLD_USED = False
OVERLAP_RESULT = None
OVERLAP_STARTS = {}
MAX_REQUEST = 1024 * 1024


def private_file(path, text):
    with os.fdopen(os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "w") as file:
        file.write(text)


def write_json(path, value):
    with tempfile.NamedTemporaryFile(mode="w", dir=path.parent, prefix=".fixture-", delete=False) as value_file:
        json.dump(value, value_file, separators=(",", ":"))
        value_file.write("\n")
        value_file.flush()
        os.fsync(value_file.fileno())
    os.replace(value_file.name, path)


def basic(token):
    return "Basic " + base64.b64encode(("x-access-token:" + token).encode("ascii")).decode("ascii")


def upload_allowed(actor, body):
    global HOLD_USED, OVERLAP_RESULT
    with LOCK:
        state = json.loads(STATE.read_text())
    with GATE:
        hold = state.get("holdUpload") is True and not HOLD_USED
        HOLD_USED |= hold
    if hold:
        HELD.write_text(str(actor), encoding="ascii")
        expires = time.monotonic() + 45
        while time.monotonic() < expires:
            try:
                if json.loads(STATE.read_text()).get("holdUpload") is not True:
                    break
            except ValueError:
                pass
            time.sleep(.05)
        else:
            return False

    # Ignore protocol-v2 ls-refs requests. Gate on the requests that
    # negotiate/download the objects so the evidence is about a real fetch.
    if state.get("overlapUploads") is not True or (b"command=fetch" not in body and b"want " not in body):
        return True
    with GATE:
        if OVERLAP_RESULT is not None:
            return OVERLAP_RESULT
        if actor in OVERLAP_STARTS:
            return False
        OVERLAP_STARTS[actor] = time.monotonic()
        if len(OVERLAP_STARTS) == 2:
            with OVERLAP.open("a") as log:
                log.write(json.dumps({"actors": sorted(OVERLAP_STARTS), "bothInFlight": True}) + "\n")
            OVERLAP_RESULT = True
            GATE.notify_all()
            return True
        if not GATE.wait_for(lambda: OVERLAP_RESULT is not None, timeout=15):
            OVERLAP_RESULT = False
            GATE.notify_all()
        return OVERLAP_RESULT


def run(*arguments, cwd=CHECKOUT, check=True):
    return subprocess.run([GIT, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                           *arguments], cwd=cwd, check=check, env=SAFE, capture_output=True, timeout=15)


def git_ref(branch):
    value = run("--git-dir", str(BARE), "rev-parse", "--verify", f"refs/heads/{branch}", check=False)
    if value.returncode:
        return None
    oid = value.stdout.decode("ascii").strip()
    if not OID.fullmatch(oid):
        raise ValueError("Unexpected fixture object identity.")
    return oid


def git_parents(commit):
    return run("--git-dir", str(BARE), "rev-list", "--parents", "-1", commit).stdout.decode("ascii").strip().split(" ")


def draft_refs():
    listing = run("--git-dir", str(BARE), "for-each-ref", "--format=%(refname:short) %(objectname)",
                  "refs/heads/orchestrix/draft/").stdout.decode("ascii")
    return dict(line.split(" ", 1) for line in listing.splitlines())


def issue(state):
    return {"id": 3107, "number": 7, "repository_url": f"https://api.github.com/repos/{NAME}",
            "title": state.get("issueTitle", "Include the lower endpoint"),
            "body": state.get("issueBody") or json.dumps({"operation": "include-lower-bound", "path": "src/range.py",
                                                          "function": "in_range"}, separators=(",", ":")),
            "state": "open", "created_at": "2026-01-01T11:59:59Z", "updated_at": "2026-01-01T12:00:00Z",
            "assignees": [{"id": 42}], "labels": [{"id": state.get("issueLabel", 5302), "name": "confluxor-run"}]}


def setup():
    for directory in [CHECKOUT, BARE.parent, CUSTODY]:
        directory.mkdir(mode=0o700, parents=True)
    for filename, value in [
        ("work-source-credential", WORK_SOURCE), ("api-credential", READ_API), ("git-credential", READ_GIT),
        ("second-api-credential", SECOND_API), ("second-git-credential", SECOND_GIT),
        ("publication-api-credential", PUBLICATION_API), ("publication-git-credential", PUBLICATION_GIT)
    ]:
        private_file(ROOT / filename, value + "\n")
    for file in [REQUESTS, WRITES, OVERLAP]:
        private_file(file, "")
    run("init", "--initial-branch=main")
    (CHECKOUT / "src").mkdir()
    source = CHECKOUT / "src/range.py"
    source.write_text("def in_range(value, lower, upper):\n    return lower < value <= upper\n")
    run("add", "src/range.py")
    run("commit", "-m", "initial fixture")
    older = run("rev-parse", "HEAD").stdout.decode("ascii").strip()
    source.write_text("def in_range(value, lower, upper):\n    return lower < value < upper\n")
    run("add", "src/range.py")
    run("commit", "-m", "authorized fixture")
    commit = run("rev-parse", "HEAD").stdout.decode("ascii").strip()
    tree = run("rev-parse", "HEAD^{tree}").stdout.decode("ascii").strip()
    run("clone", "--bare", str(CHECKOUT), str(BARE))
    run("--git-dir", str(BARE), "config", "http.receivepack", "true")
    run("--git-dir", str(BARE), "config", "receive.fsckObjects", "true")
    hook = BARE / "hooks/pre-receive"
    private_file(hook, f"""#!/bin/sh
set -eu
IFS=' ' read -r old new ref
if IFS= read -r unexpected; then exit 1; fi
[ "$old" = "0000000000000000000000000000000000000000" ]
case "$ref" in refs/heads/orchestrix/draft/*) ;; *) exit 1 ;; esac
digest=${{ref#refs/heads/orchestrix/draft/}}
[ "${{#digest}}" -eq 64 ]
case "$digest" in *[!0-9a-f]*) exit 1 ;; esac
[ "${{#new}}" -eq 40 ]
case "$new" in *[!0-9a-f]*) exit 1 ;; esac
base=$({shlex.quote(GIT)} rev-parse --verify refs/heads/main)
[ "$({shlex.quote(GIT)} rev-list --parents -1 "$new")" = "$new $base" ]
""")
    hook.chmod(0o700)
    subprocess.run([OPENSSL, "req", "-newkey", "rsa:2048", "-x509", "-nodes", "-days", "1",
                    "-subj", "/CN=127.0.0.1", "-addext", "subjectAltName=IP:127.0.0.1,DNS:api.github.com",
                    "-addext", "basicConstraints=critical,CA:FALSE", "-addext", "extendedKeyUsage=serverAuth",
                    "-keyout", str(KEY), "-out", str(CERT)], capture_output=True, check=True, timeout=15)
    CERT.chmod(0o600)
    KEY.chmod(0o600)
    der = ssl.PEM_cert_to_DER_cert(CERT.read_text())
    pem_key = subprocess.run([OPENSSL, "x509", "-in", str(CERT), "-pubkey", "-noout"],
                             capture_output=True, check=True, timeout=10).stdout
    der_key = subprocess.run([OPENSSL, "pkey", "-pubin", "-outform", "DER"], input=pem_key,
                             capture_output=True, check=True, timeout=10).stdout
    spki = "sha256//" + base64.b64encode(hashlib.sha256(der_key).digest()).decode("ascii")
    write_json(STATE, {"id": ID, "sha": commit})
    write_json(PULLS, [])
    return {"cert": str(CERT), "pin": hashlib.sha256(der).hexdigest(), "custody": str(CUSTODY),
            "commit": commit, "tree": tree, "older": older, "requests": str(REQUESTS), "repositoryId": ID,
            "repository": NAME, "branch": "main", "gitPublicKeyPin": spki,
            "apiCredential": str(ROOT / "api-credential"), "gitCredential": str(ROOT / "git-credential"),
            "secondApiCredential": str(ROOT / "second-api-credential"), "secondGitCredential": str(ROOT / "second-git-credential"),
            "uploadOverlap": str(OVERLAP), "uploadHeld": str(HELD), "publicationApiCredential": str(ROOT / "publication-api-credential"),
            "publicationGitCredential": str(ROOT / "publication-git-credential"),
            "bareRepository": str(BARE), "state": str(STATE), "pulls": str(PULLS), "gitWrites": str(WRITES),
            "publicationWithdrawn": str(PUBLICATION_WITHDRAWN), "publicationRequests": str(PUBLICATION_REQUESTS),
            "branchStored": str(BRANCH_STORED),
            "workSourceCredential": str(ROOT / "work-source-credential"), "workSourceIssue": issue({}),
            "files": ["src/range.py"]}


class Handler(http.server.BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    timeout = 20

    def log_message(self, *_):
        pass

    def end_headers(self):
        self.send_header("Connection", "close")
        self.close_connection = True
        super().end_headers()

    def do_GET(self):
        self.dispatch()

    def do_POST(self):
        self.dispatch()

    def dispatch(self):
        parsed = urllib.parse.urlsplit(self.path)
        path = urllib.parse.unquote(parsed.path, errors="strict")
        if len(path) > 1024 or any(ord(character) < 32 or ord(character) > 126 for character in path):
            self.send_error(400)
            return
        with LOCK, REQUESTS.open("a") as output:
            output.write(f"{self.command} {path}\n")
            if self.headers.get("Authorization") in (f"Bearer {PUBLICATION_API}", basic(PUBLICATION_GIT)):
                with PUBLICATION_REQUESTS.open("a") as publication:
                    publication.write(f"{self.command} {path}\n")
        try:
            if path.startswith("/repos/") or path == "/user":
                self.api(path, parsed.query)
            else:
                self.smart_git(path, parsed.query)
        except (ValueError, UnicodeError):
            self.send_error(400)
        except (OSError, subprocess.SubprocessError):
            self.close_connection = True

    def receive(self):
        raw = self.headers.get("Content-Length")
        if self.headers.get("Transfer-Encoding") is not None or raw is None or not raw.isascii() or not raw.isdecimal() or len(raw) > 7:
            self.send_error(411)
            return None
        size = int(raw)
        if not 0 < size <= MAX_REQUEST:
            self.send_error(413)
            return None
        data = self.rfile.read(size)
        if len(data) != size:
            self.close_connection = True
            return None
        return data

    def publication_redirect(self):
        self.send_response(307)
        self.send_header("Location", "/publication-redirect-target")
        self.send_header("Content-Length", "0")
        self.end_headers()

    def json_response(self, number, value, drop_body=False):
        content = json.dumps(value, separators=(",", ":")).encode("utf-8")
        short_source = (self.headers.get("Authorization") == f"Bearer {WORK_SOURCE}" and
                        json.loads(STATE.read_text()).get("shortWorkSourceResponse") is True)
        self.send_response(number)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(content) + (1 if short_source else 0)))
        self.end_headers()
        if self.headers.get("Authorization") == f"Bearer {WORK_SOURCE}" and json.loads(STATE.read_text()).get("delayWorkSource") is True:
            time.sleep(0.05)
        if drop_body:
            self.wfile.flush()
            self.close_connection = True
            self.connection.shutdown(socket.SHUT_RDWR)
        else:
            self.wfile.write(content)
            if short_source:
                self.wfile.flush()
                self.close_connection = True
                self.connection.shutdown(socket.SHUT_WR)

    def api(self, path, query):
        token = self.headers.get("Authorization")
        if path == "/user" and self.command == "GET" and token in {
            f"Bearer {READ_API}", f"Bearer {READ_GIT}", f"Bearer {SECOND_API}", f"Bearer {SECOND_GIT}",
            f"Bearer {PUBLICATION_API}", f"Bearer {PUBLICATION_GIT}"
        }:
            with LOCK:
                state = json.loads(STATE.read_text())
            if state.get("delayAuthority") is True and token in {f"Bearer {READ_API}", f"Bearer {SECOND_API}"}:
                time.sleep(0.25)
            if state.get("expireSourceAuthorityCall") is True and token == f"Bearer {READ_API}":
                time.sleep(8)
            actor = 43 if token in {f"Bearer {SECOND_API}", f"Bearer {SECOND_GIT}"} else 42
            self.json_response(200, {"id": state.get("gitActor", 42) if token == f"Bearer {READ_GIT}" else actor})
            return

        if token == f"Bearer {WORK_SOURCE}":
            root = f"/repos/{NAME}"
            with LOCK:
                state = json.loads(STATE.read_text())
                if state.get("delayWorkSource") is True:
                    time.sleep(0.05)
                if self.command == "GET" and path == root and not query:
                    self.json_response(200, {"id": state["id"], "full_name": NAME})
                elif self.command == "GET" and path == root + "/issues/7" and not query:
                    self.json_response(200, issue(state))
                elif self.command == "GET" and path == root + "/issues" and query:
                    self.json_response(200, [issue(state)])
                elif self.command == "GET" and path == root + "/collaborators/fixture-owner/permission" and not query:
                    self.json_response(200, {"permission": state.get("issuePermission", "write"),
                                             "user": {"id": 42, "login": "fixture-owner"}})
                else:
                    self.send_error(404)
            return

        if token not in {f"Bearer {READ_API}", f"Bearer {SECOND_API}", f"Bearer {PUBLICATION_API}"}:
            self.send_error(403)
            return
        root = f"/repos/{NAME}"
        with LOCK:
            state = json.loads(STATE.read_text())
            if token == f"Bearer {PUBLICATION_API}" and state.get("redirectPublicationApi") is True:
                self.publication_redirect()
                return
            if path == root and self.command == "GET" and not query:
                self.json_response(200, {"id": state["id"], "full_name": NAME})
                return
            refs = root + "/git/ref/heads/"
            if path.startswith(refs) and self.command == "GET" and not query:
                branch = path[len(refs):]
                if branch == "main":
                    oid = state["sha"]
                elif DRAFT_BRANCH.fullmatch(branch) and token == f"Bearer {PUBLICATION_API}":
                    oid = git_ref(branch)
                else:
                    oid = None
                if oid is None:
                    self.send_error(404)
                    return
                self.json_response(200, {"ref": f"refs/heads/{branch}", "object": {"type": "commit", "sha": oid}})
                return
        if path != root + "/pulls" or token != f"Bearer {PUBLICATION_API}":
            self.send_error(403 if path == root + "/pulls" else 404)
            return
        if self.command == "GET":
            filters = urllib.parse.parse_qs(query, strict_parsing=True)
            head = filters.get("head", [""])
            if filters != {"state": ["all"], "per_page": ["2"], "head": head} or len(head) != 1 or not head[0].startswith("team:") or not DRAFT_BRANCH.fullmatch(head[0][5:]):
                self.send_error(400)
                return
            with LOCK:
                rows = json.loads(PULLS.read_text())
            self.json_response(200, [row for row in rows if row["head"]["ref"] == head[0][5:]][:2])
        elif not query:
            value = self.receive()
            if value is not None:
                self.create_draft(json.loads(value))
        else:
            self.send_error(400)

    def create_draft(self, draft):
        if not isinstance(draft, dict) or set(draft) != {"title", "head", "base", "body", "draft", "maintainer_can_modify"}:
            self.send_error(422)
            return
        title, head, base, body = (draft[key] for key in ("title", "head", "base", "body"))
        if not all(isinstance(value, str) for value in (title, head, base, body)) or not DRAFT_BRANCH.fullmatch(head) or \
                base != "main" or draft["draft"] is not True or draft["maintainer_can_modify"] is not False or \
                not title.startswith("Confluxor draft for run "):
            self.send_error(422)
            return
        run_id = str(uuid.UUID(title.removeprefix("Confluxor draft for run ")))
        marker = MARKER.fullmatch(body.split("\n")[-1])
        if title != f"Confluxor draft for run {run_id}" or marker is None or marker[1].lower() != head.rsplit("/", 1)[-1] or \
                not re.fullmatch(re.escape(f"Approved draft for run {run_id}.\n\n") + r"(?:Refs #[1-9][0-9]*\n\n)?" + FINDINGS + re.escape(marker[0]), body):
            self.send_error(422)
            return
        with LOCK:
            state = json.loads(STATE.read_text())
            rows = json.loads(PULLS.read_text())
            actual_base = git_ref("main")
            actual_head = git_ref(head)
            if state["id"] != ID or state["sha"] != actual_base or actual_head is None or \
                    git_parents(actual_head) != [actual_head, actual_base] or any(row["head"]["ref"] == head for row in rows):
                self.send_error(422)
                return
            number = len(rows) + 1
            receipt = {
                "id": 21000 + number, "number": number, "state": "open", "draft": True, "body": body,
                "head": {"repo": {"id": ID}, "ref": head, "sha": actual_head},
                "base": {"repo": {"id": ID}, "ref": base, "sha": actual_base},
            }
            rows.append(receipt)
            write_json(PULLS, rows)
            drop_body = state.get("loseNextDraftReply") is True
            if drop_body:
                state["loseNextDraftReply"] = False
                write_json(STATE, state)
        self.json_response(201, receipt, drop_body)

    def smart_git(self, path, query):
        header = self.headers.get("Authorization")
        base = f"/{NAME}.git"
        if path == "/team/redirect.git/info/refs" and header == basic(READ_GIT):
            self.send_response(302)
            self.send_header("Location", "/trap")
            self.send_header("Content-Length", "0")
            self.end_headers()
            return
        if self.command == "GET" and path == base + "/info/refs":
            service = {"service=git-upload-pack": "git-upload-pack", "service=git-receive-pack": "git-receive-pack"}.get(query)
            body = b""
        elif self.command == "POST" and not query and path in {base + "/git-upload-pack", base + "/git-receive-pack"}:
            service = path.rsplit("/", 1)[-1]
            body = None
        else:
            self.send_error(404)
            return
        read_actor = {basic(READ_GIT): 42, basic(SECOND_GIT): 43}.get(header)
        if not (service == "git-upload-pack" and read_actor is not None or
                service == "git-receive-pack" and header == basic(PUBLICATION_GIT)):
            self.send_error(403)
            return
        if service == "git-receive-pack" and json.loads(STATE.read_text()).get("redirectPublicationGit") is True:
            self.publication_redirect()
            return
        if body is None:
            if self.headers.get("Content-Type") != f"application/x-{service}-request":
                self.send_error(415)
                return
            body = self.receive()
            if body is None:
                return
            if service == "git-upload-pack" and not upload_allowed(read_actor, body):
                self.send_error(503)
                return
        env = {
            **SAFE, "GIT_PROJECT_ROOT": str(EXPORTS), "GIT_HTTP_EXPORT_ALL": "1",
            "PATH_INFO": path, "QUERY_STRING": query, "REQUEST_METHOD": self.command,
            "CONTENT_TYPE": self.headers.get("Content-Type", ""), "CONTENT_LENGTH": str(len(body)),
            "HTTP_GIT_PROTOCOL": self.headers.get("Git-Protocol", ""),
        }
        if service == "git-receive-pack":
            env["REMOTE_USER"] = "fixture-publication-writer"
        writing = service == "git-receive-pack" and self.command == "POST"
        with LOCK if writing else contextlib.nullcontext():
            if writing:
                state = json.loads(STATE.read_text())
                if state.get("refuseNextBranchWrite") is True:
                    state["refuseNextBranchWrite"] = False
                    write_json(STATE, state)
                    self.send_error(503)
                    return
            previous = draft_refs() if writing else {}
            result = subprocess.run([GIT, "http-backend"], cwd=ROOT, env=env, input=body, capture_output=True, timeout=20)
            if result.returncode:
                self.send_error(500)
                return
            if writing:
                after = draft_refs()
                with WRITES.open("a") as log:
                    for ref, commit in after.items():
                        if ref not in previous:
                            observed_tree = run("--git-dir", str(BARE), "rev-parse", f"{commit}^{{tree}}").stdout.decode("ascii").strip()
                            log.write(json.dumps({"ref": "refs/heads/" + ref, "commit": commit, "tree": observed_tree}) + "\n")
                if state.get("withdrawPublicationAfterBranch") is True and after.keys() - previous.keys():
                    private_file(PUBLICATION_WITHDRAWN, "withdrawn\n")
                if state.get("holdBranchAcknowledgement") is True and after.keys() - previous.keys():
                    private_file(BRANCH_STORED, "stored\n")
                    expires = time.monotonic() + 20
                    while time.monotonic() < expires and json.loads(STATE.read_text()).get("holdBranchAcknowledgement") is True:
                        time.sleep(0.05)
                if state.get("advanceTargetAfterBranch") is True and after.keys() - previous.keys():
                    base = git_ref("main")
                    tree = run("--git-dir", str(BARE), "rev-parse", f"{base}^{{tree}}").stdout.decode("ascii").strip()
                    next_base = run("--git-dir", str(BARE), "commit-tree", tree, "-p", base,
                                    "-m", "Advance the synthetic target").stdout.decode("ascii").strip()
                    run("--git-dir", str(BARE), "update-ref", "refs/heads/main", next_base, base)
                    state.update(advanceTargetAfterBranch=False, sha=next_base)
                    write_json(STATE, state)
        raw_header, payload = result.stdout.split(b"\r\n\r\n", 1)
        headers = [line.decode("ascii").split(": ", 1) for line in raw_header.split(b"\r\n")]
        status = next((int(value.split(" ", 1)[0]) for key, value in headers if key.lower() == "status"), 200)
        self.send_response(status)
        for key, value in headers:
            if key.lower() not in {"status", "content-length"}:
                self.send_header(key, value)
        self.send_header("Content-Length", str(len(payload)))
        self.end_headers()
        self.wfile.write(payload)


def stop(*_):
    raise KeyboardInterrupt


try:
    metadata = setup()
    with http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.minimum_version = ssl.TLSVersion.TLSv1_2
        context.load_cert_chain(CERT, KEY)
        server.socket = context.wrap_socket(server.socket, server_side=True)
        metadata["uri"] = f"https://127.0.0.1:{server.server_port}/"
        write_json(ENDPOINT, metadata)
        signal.signal(signal.SIGTERM, stop)
        server.serve_forever()
except KeyboardInterrupt:
    pass
finally:
    if args.cleanup:
        if ENDPOINT.exists() and json.loads(ENDPOINT.read_text()).get("bareRepository") == str(BARE):
            ENDPOINT.unlink()
        shutil.rmtree(ROOT)
