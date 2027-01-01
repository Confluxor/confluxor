"""One check by hand on your own Mac: the real Touch ID prompt and a real key of the Secure Enclave.

    python3 -I -B manual_check.py            shows four macOS prompts and opens one page of this Mac in your browser
    python3 -I -B manual_check.py --dry-run  the same steps with a stand-in: no prompt, no key, no page

It builds the helper in a temporary folder with three changes: your account stands in for root and for the guard, and
the browser opens a page of this Mac instead of OpenAI's. It needs no administrator rights, contacts nobody and touches
no installed Confluxor. The test key exists only as a file in that folder, which is removed at the end.
"""
import base64
import http.server
import importlib.util
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import threading
import time

HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("owner_approval", HERE / "test_owner_approval.py")
checks = importlib.util.module_from_spec(spec)
spec.loader.exec_module(checks)
REAL = sys.argv[1:] != ["--dry-run"]
if sys.argv[1:] not in ([], ["--dry-run"]):
    sys.exit(__doc__)


def changed(source):
    for old, new in (("static let administrator: uid_t = 0", "static let administrator: uid_t = geteuid()"),
                     ("static func account(_ user: uid_t) -> uid_t { user }", f"static func account(_ user: uid_t) -> uid_t {{ user == geteuid() ? {checks.GUARD} : 0 }}"),
                     ("LSOpenCFURLRef(link as CFURL, nil)", 'LSOpenCFURLRef(URL(string: ProcessInfo.processInfo.environment["CHECK_PAGE"]!)! as CFURL, nil)')):
        assert source.count(old) == 1, "The helper changed. Update this check."
        source = source.replace(old, new)
    return source


class Page(http.server.BaseHTTPRequestHandler):
    seen = threading.Event()

    def do_GET(self):
        if self.path == self.server.expected:
            Page.seen.set()
        self.send_response(200)
        self.send_header("Content-Type", "text/plain")
        self.end_headers()
        self.wfile.write(b"Confluxor check: the browser came back to this Mac. You can close this page.\n")

    def log_message(self, *_):
        pass


folder = Path(tempfile.mkdtemp(prefix="oa-")).resolve()
failed = []


def report(name, good):
    print(("PASS " if good else "FAIL ") + name, flush=True)
    failed.extend([] if good else [name])


try:
    main = folder / "main.swift"
    source = checks.SOURCE.read_text()
    main.write_text(changed(source) if REAL else source)
    extra = [] if REAL else ["-D", "CONFLUXOR_STAND_IN", str(HERE / "StandIn.swift")]
    subprocess.run(["/usr/bin/swiftc", "-O", "-target", "arm64-apple-macos14.0", "-module-cache-path", str(folder / "cache"),
                    str(main), *extra, "-o", str(folder / "helper")], check=True)
    key = folder / "keys" / checks.KEY
    key.parent.mkdir(0o700)
    (folder / "notes").touch()
    settings = folder / "guard.json"
    settings.write_text(checks.json.dumps({"version": 1, "ownerUserId": os.geteuid(), "guardUserId": checks.GUARD, "socketDirectory": str(folder)}))
    settings.chmod(0o644)
    guard = checks.Guard(folder)
    server = http.server.HTTPServer(("127.0.0.1", 0), Page)
    marker = checks.secrets.token_hex(16)
    server.expected = f"/check?state={marker}"
    threading.Thread(target=server.serve_forever, daemon=True).start()
    environment = {"CHECK_PAGE": f"http://127.0.0.1:{server.server_port}{server.expected}", "STAND_IN_NOTES": str(folder / "notes"), "STAND_IN_PEER": str(checks.GUARD)}

    def helper(what, *arguments, **more):
        print(f"\n{what}", flush=True)
        if REAL:
            input("Press Return when you are ready. ")
        return subprocess.run([str(folder / "helper"), *map(str, arguments)], env={**environment, **more}, stdin=subprocess.DEVNULL, capture_output=True, text=True)

    def signed(public):
        request = guard.requests[-1]
        return request["operation"] == "approve" and base64.b64decode(request["details"]["payload"]) == guard.payload and \
            checks.verified(public, guard.payload, base64.b64decode(request["details"]["signature"]))

    result = helper("1 of 4: make the test key. Approve the prompt.", "chatgpt-enroll", key)
    report("the key was made", result.returncode == 0)
    if result.returncode == 0:
        public = base64.urlsafe_b64decode(result.stdout.strip() + "=")
        ask = ("chatgpt-approve", key, settings)
        result = helper(f"2 of 4: the 30-day confirmation. The prompt must name the 10% limit, credits off and {checks.EMAIL}. Approve it.", *ask, "confirm", checks.OPERATION)
        report("the confirmation was approved and its signature is right", result.returncode == 0 and signed(public))
        result = helper("3 of 4: a new sign-in. Approve the prompt. A page of this Mac then opens in your browser.", *ask, "sign-in", checks.OPERATION)
        report("the sign-in was approved and its signature is right", result.returncode == 0 and signed(public))
        if REAL:
            report("the browser opened the page", Page.seen.wait(30))
            time.sleep(3)
            log = subprocess.run(["/usr/bin/log", "show", "--last", "2m", "--info", "--debug"], capture_output=True, text=True, errors="replace")
            report("the system log does not show the link", log.returncode == 0 and len(log.stdout) > 1000 and marker not in log.stdout)
        result = helper("4 of 4: another sign-in. This time choose Cancel.", *ask, "sign-in", checks.OPERATION, STAND_IN_OWNER="dismisses")
        report("a cancelled prompt signs nothing", result.returncode == 4 and guard.requests[-1]["operation"] == "decline")
finally:
    shutil.rmtree(folder)
print("\nThe test key and its folder are removed." if not folder.exists() else f"\nRemove this folder by hand: {folder}")
print("Result: " + ("all passed" if not failed else "failed: " + ", ".join(failed)))
sys.exit(bool(failed))
