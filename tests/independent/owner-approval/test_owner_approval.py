"""The native helper's ChatGPT approvals: the new key, the challenge, the signed answer and the link.

Compiles deploy/distribution/native/LocalIdentitySigner.swift twice: unchanged with the flags of the distribution build,
and with StandIn.swift in place of the owner, the Secure Enclave, the browser and the clocks. The guard is a small
stand-in on a private socket. No prompt appears, no key is made in the Secure Enclave, and no page is opened.
Usage: test_owner_approval.py
"""
import base64
import contextlib
import json
import os
from pathlib import Path
import secrets
import shutil
import socket
import struct
import subprocess
import sys
import tempfile
import threading
import time
import unittest

HERE = Path(__file__).resolve().parent
SOURCE = HERE.parents[2] / "deploy/distribution/native/LocalIdentitySigner.swift"
GUARD = 450  # The made-up hidden account of the guard.
KEY = "chatgpt-approval-key"
INSTALLATION = "0f8b5c1e-6f0a-4c53-9d2e-3b7a1c9e4d20"
OPERATION = "7c0e1f52-3f0f-4d0e-8a55-0d8f0f5a9b11"
ACCOUNT = "AB" * 32
EMAIL = "owner+test@example.com"
PURPOSE = "confluxor-chatgpt-owner-approval-v1"
LINK = ("https://auth.openai.com/api/accounts/authorize?client_id=dynamic_agent_client&response_type=code"
        "&redirect_uri=http%3A%2F%2F127.0.0.1%3A49160%2Fauth%2Fcallback&state=made-up-state&scope=openid%20profile")
SIGN_IN_TEXT = ("start a new ChatGPT sign-in for Confluxor. After you approve, the OpenAI page opens in your browser")
CONFIRM_TEXT = ("record that you checked your ChatGPT settings: the app limit for Confluxor is 10% and using credits is off. "
                f"ChatGPT account: {EMAIL}")
FIELDS = ("version", "purpose", "approval", "installation", "account", "email", "text", "nonce", "issuedUnixMs", "expiresUnixMs")


def url64(data):
    return base64.urlsafe_b64encode(data).decode().rstrip("=")


def verified(public, payload, signature):
    """Checks a signature with openssl, independently of the helper's own library."""
    def integer(part):
        part = part.lstrip(b"\0") or b"\0"
        part = b"\0" + part if part[0] & 0x80 else part
        return b"\x02" + bytes([len(part)]) + part
    assert len(public) == 65 and public[0] == 4 and len(signature) == 64
    body = integer(signature[:32]) + integer(signature[32:])
    with tempfile.TemporaryDirectory() as folder:
        key, sig = Path(folder, "key.der"), Path(folder, "sig.der")
        key.write_bytes(bytes.fromhex("3059301306072a8648ce3d020106082a8648ce3d030107034200") + public)
        sig.write_bytes(b"\x30" + bytes([len(body)]) + body)
        return subprocess.run(["/usr/bin/openssl", "dgst", "-sha256", "-keyform", "DER", "-verify", str(key), "-signature", str(sig)],
                              input=payload, capture_output=True).returncode == 0


class Guard:
    """Answers one request for each connection, as the real guard does."""

    def __init__(self, folder, change=None, reply=None, link=LINK):
        self.change, self.reply, self.link = change or {}, reply or {}, link
        self.requests, self.payload = [], None
        self.listener = socket.socket(socket.AF_UNIX)
        self.listener.bind(str(folder / "guard.sock"))
        self.listener.listen(8)
        self.thread = threading.Thread(target=self.serve, daemon=True)
        self.thread.start()

    def challenge(self, details):
        now = int(time.time() * 1000)
        fields = dict(zip(FIELDS, (1, PURPOSE, details["approval"], INSTALLATION, *((None, None) if details["approval"] == "sign-in" else (ACCOUNT, EMAIL)),
                                   1, url64(secrets.token_bytes(32)), now, now + 120000)))
        change = self.change(fields) if callable(self.change) else self.change
        if isinstance(change, bytes):
            return change
        return json.dumps({**fields, **change}, separators=(",", ":")).encode()

    def answer(self, request):
        operation = request["operation"]
        if operation in self.reply:
            reply = self.reply[operation]
            return reply(self, request) if callable(reply) else reply
        if operation == "challenge":
            self.payload = self.challenge(request["details"])
            return {"version": 1, "details": {"payload": base64.b64encode(self.payload).decode()}}
        if operation == "approve" and json.loads(self.payload)["approval"] == "sign-in":
            return {"version": 1, "details": {"link": self.link}}
        return {"version": 1}

    def serve(self):
        while True:
            try:
                connection, _ = self.listener.accept()
            except OSError:
                return
            with connection:
                def fill(count):
                    data = b""
                    while len(data) < count:
                        part = connection.recv(count - len(data))
                        if not part:
                            return None
                        data += part
                    return data
                header = fill(4)
                message = header and fill(struct.unpack(">I", header)[0])
                if not message:
                    self.requests.append(None)
                    continue
                request = json.loads(message)
                self.requests.append(request)
                answer = self.answer(request)
                if answer is None:
                    connection.recv(1)  # Until the helper leaves.
                    continue
                data = answer if isinstance(answer, bytes) else json.dumps(answer).encode()
                with contextlib.suppress(OSError):
                    connection.sendall(struct.pack(">I", len(data)) + data)

    def close(self):
        self.listener.close()

    @property
    def operations(self):
        return [request and request["operation"] for request in self.requests]


@unittest.skipUnless(sys.platform == "darwin", "The helper is a macOS program.")
class OwnerApproval(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.build = Path(tempfile.mkdtemp(prefix="oa-build-")).resolve()
        cls.addClassCleanup(shutil.rmtree, cls.build)
        flags = ["/usr/bin/swiftc", "-O", "-target", "arm64-apple-macos14.0", "-warnings-as-errors", "-module-cache-path", str(cls.build / "cache")]
        cls.product = cls.build / "product"
        subprocess.run([*flags, str(SOURCE), "-o", str(cls.product)], check=True, timeout=600)
        main = cls.build / "main.swift"  # The only name that may hold the program's start next to a second file.
        shutil.copyfile(SOURCE, main)
        cls.helper = cls.build / "helper"
        subprocess.run([*flags, "-D", "CONFLUXOR_STAND_IN", str(main), str(HERE / "StandIn.swift"), "-o", str(cls.helper)], check=True, timeout=600)

    def setUp(self):
        self.folder = Path(tempfile.mkdtemp(prefix="oa-")).resolve()
        self.addCleanup(shutil.rmtree, self.folder)
        self.key = self.folder / "keys" / KEY
        self.key.parent.mkdir(0o700)
        self.notes = self.folder / "notes"
        self.notes.touch()
        self.settings = self.folder / "guard.json"
        self.configure()

    def configure(self, **change):
        self.settings.write_text(json.dumps({"version": 1, "ownerUserId": os.geteuid(), "senderUserId": 451, "guardUserId": GUARD,
                                             "socketDirectory": str(self.folder), "signInDirectory": "/private/elsewhere", "addedLater": [1], **change}))
        self.settings.chmod(0o644)

    def run_helper(self, *arguments, program=None, **steer):
        environment = {} if program else {"STAND_IN_NOTES": str(self.notes), "STAND_IN_PEER": str(GUARD), **{f"STAND_IN_{k}": str(v) for k, v in steer.items()}}
        return subprocess.run([str(program or self.helper), *map(str, arguments)], env=environment, stdin=subprocess.DEVNULL,
                              capture_output=True, text=True, timeout=60)

    def enroll(self):
        result = self.run_helper("chatgpt-enroll", self.key)
        self.assertEqual((result.returncode, result.stderr), (0, ""))
        self.notes.write_text("")
        return base64.urlsafe_b64decode(result.stdout.strip() + "=")

    def guard(self, **options):
        guard = Guard(self.folder, **options)
        self.addCleanup(guard.close)
        self.addCleanup((self.folder / "guard.sock").unlink, missing_ok=True)
        return guard

    def approve(self, kind="sign-in", operation=OPERATION, **steer):
        return self.run_helper("chatgpt-approve", self.key, self.settings, kind, operation, **steer)

    def refused(self, result, code):
        self.assertEqual((result.returncode, result.stdout), (code, ""), result.stderr)
        self.assertNotIn("auth.openai.com", result.stderr)
        self.assertEqual(result.stderr.count("\n"), 1)

    @contextlib.contextmanager
    def fresh_guard(self, **options):
        guard = Guard(self.folder, **options)
        self.notes.write_text("")
        try:
            yield guard
        finally:
            guard.close()
            (self.folder / "guard.sock").unlink()

    # The new key

    def test_enrollment_keeps_a_separate_private_key(self):
        result = self.run_helper("chatgpt-enroll", self.key)
        self.assertEqual((result.returncode, result.stderr), (0, ""))
        public = base64.urlsafe_b64decode(result.stdout.strip() + "=")
        self.assertEqual((len(public), public[0]), (65, 4))
        self.assertEqual(self.key.stat().st_mode & 0o7777, 0o600)
        self.assertEqual([entry.name for entry in self.key.parent.iterdir()], [KEY])
        self.assertIn("ChatGPT approvals", self.notes.read_text())
        kept = self.key.read_bytes()
        self.notes.write_text("")
        self.refused(self.run_helper("chatgpt-enroll", self.key), 3)
        self.assertEqual((self.key.read_bytes(), self.notes.read_text()), (kept, ""))

    def test_enrollment_refuses_unsafe_places_and_a_dismissed_prompt(self):
        self.refused(self.run_helper("chatgpt-enroll", self.key.parent / "identity-key"), 3)
        self.refused(self.run_helper("chatgpt-enroll", self.key, OWNER="dismisses"), 4)
        self.key.parent.chmod(0o755)
        self.refused(self.run_helper("chatgpt-enroll", self.key), 3)
        self.assertEqual(list(self.key.parent.iterdir()), [])

    # An approval

    def test_sign_in_is_approved_and_the_link_goes_only_to_the_browser(self):
        public = self.enroll()
        guard = self.guard()
        result = self.approve()
        self.assertEqual((result.returncode, result.stdout, result.stderr), (0, "approved\n", ""))
        ask, answer = guard.requests
        self.assertEqual(ask, {"version": 1, "provider": "chatgpt", "operation": "challenge", "details": {"approval": "sign-in", "operation": OPERATION}})
        self.assertEqual({k: answer[k] for k in ("version", "provider", "operation")}, {"version": 1, "provider": "chatgpt", "operation": "approve"})
        approval = answer["details"]
        self.assertEqual((sorted(approval), approval["version"], approval["algorithm"]), (["algorithm", "payload", "signature", "version"], 1, "ES256"))
        self.assertEqual(base64.b64decode(approval["payload"]), guard.payload)
        signature = base64.b64decode(approval["signature"])
        self.assertTrue(verified(public, guard.payload, signature))
        self.assertFalse(verified(public, guard.payload.replace(b"sign-in", b"confirm"), signature))
        self.assertEqual(self.notes.read_text(), f"prompt {SIGN_IN_TEXT}\nBROWSER {LINK}\n")

    def test_confirm_is_approved_and_opens_nothing(self):
        public = self.enroll()
        guard = self.guard()
        result = self.approve("confirm")
        self.assertEqual((result.returncode, result.stdout, result.stderr), (0, "approved\n", ""))
        self.assertEqual(guard.operations, ["challenge", "approve"])
        self.assertTrue(verified(public, guard.payload, base64.b64decode(guard.requests[1]["details"]["signature"])))
        self.assertEqual(self.notes.read_text(), f"prompt {CONFIRM_TEXT}\n")

    def test_a_later_sign_in_names_the_known_account(self):
        self.enroll()
        self.guard(change={"account": ACCOUNT})
        self.assertEqual(self.approve().returncode, 0)

    def test_a_dismissed_prompt_is_reported_and_signs_nothing(self):
        self.enroll()
        guard = self.guard()
        self.refused(self.approve(OWNER="dismisses"), 4)
        self.assertEqual(guard.operations, ["challenge", "decline"])
        self.assertEqual(guard.requests[1]["details"], {"nonce": json.loads(guard.payload)["nonce"]})
        self.assertNotIn("BROWSER", self.notes.read_text())

    def test_a_missing_browser_has_its_own_answer(self):
        self.enroll()
        self.guard()
        self.refused(self.approve(BROWSER="missing"), 6)

    # The challenge

    def test_a_wrong_challenge_never_reaches_the_owner(self):
        self.enroll()
        now = int(time.time() * 1000)
        exact = lambda change: lambda fields: json.dumps({**fields, **change}, separators=(",", ":")).encode()
        cases = {
            "version": {"version": 2}, "true as version": {"version": True}, "purpose": {"purpose": "confluxor-personal-sender-proof-v1"},
            "other approval": {"approval": "confirm", "account": ACCOUNT, "email": EMAIL}, "email in a sign-in": {"account": ACCOUNT, "email": EMAIL}, "unknown approval": {"approval": "session"},
            "installation": {"installation": INSTALLATION.upper()}, "empty installation": {"installation": "0" * 8 + "-0000-0000-0000-" + "0" * 12},
            "account in lowercase": {"account": ACCOUNT.lower()}, "short account": {"account": "AB"}, "unknown text": {"text": 2},
            "short nonce": {"nonce": "abc"}, "loose nonce": {"nonce": "A" * 42 + "B"}, "expired": {"issuedUnixMs": now - 120000, "expiresUnixMs": now - 1},
            "from the future": {"issuedUnixMs": now + 60000, "expiresUnixMs": now + 120000}, "too long": {"issuedUnixMs": now - 1000, "expiresUnixMs": now + 119001},
            "backwards": {"issuedUnixMs": now, "expiresUnixMs": now - 5}, "fraction": {"expiresUnixMs": now + 60000.5},
            "extra field": {"note": "x"},
            "spaces": lambda fields: json.dumps(fields).encode(),
            "other order": lambda fields: json.dumps(dict(reversed(fields.items())), separators=(",", ":")).encode(),
            "missing account": lambda fields: json.dumps({k: v for k, v in fields.items() if k != "account"}, separators=(",", ":")).encode(),
            "repeated field": lambda fields: exact({})(fields)[:-1] + b',"text":1}',
            "written differently": lambda fields: exact({})(fields).replace(b"confluxor", b"\\u0063onfluxor"),
            "extra line": lambda fields: exact({})(fields) + b"\n", "too large": lambda fields: exact({})(fields) + b" " * 1024,
            "nothing": lambda fields: b"", "not JSON": lambda fields: b"A" * 43, "list": lambda fields: b"[]",
        }
        for name, change in cases.items():
            with self.subTest(name), self.fresh_guard(change=change) as guard:
                self.refused(self.approve(), 5)
                self.assertEqual((guard.operations, self.notes.read_text()), (["challenge"], ""))
        for name, change in {"no account": {"account": None}, "no email": {"email": None}, "empty email": {"email": ""}, "long email": {"email": "a" * 255},
                             "space": {"email": "a b@example.com"}, "line": {"email": "a\nb@example.com"}, "quote": {"email": 'a"b@example.com'},
                             "backslash": {"email": "a\\b@example.com"}, "delete": {"email": "a\x7f@example.com"}, "number": {"email": 1},
                             "other alphabet": lambda fields: json.dumps({**fields, "email": "\u043ewner@example.com"}, separators=(",", ":"), ensure_ascii=False).encode(),
                             "escaped plus": lambda fields: json.dumps(fields, separators=(",", ":")).replace("+", "\\u002B").encode()}.items():
            with self.subTest("confirm: " + name), self.fresh_guard(change=change) as guard:
                self.refused(self.approve("confirm"), 5)
                self.assertEqual((guard.operations, self.notes.read_text()), (["challenge"], ""))
        with self.subTest("longest email"), self.fresh_guard(change={"email": "a" * 254}):
            self.assertEqual(self.approve("confirm").returncode, 0)

    def test_a_late_approval_is_not_sent(self):
        self.enroll()
        cases = {
            "both move": {"CLOCK_MOVES": 121000, "TIME_PASSES": 121000},
            "clock set back during a long sleep": {"CLOCK_MOVES": 0, "TIME_PASSES": 121000},
            "clock ahead": {"CLOCK_MOVES": 121000}, "clock before the challenge": {"CLOCK_MOVES": -60000},
        }
        for name, steer in cases.items():
            with self.subTest(name), self.fresh_guard() as guard:
                self.refused(self.approve(**steer), 4)
                self.assertEqual(guard.operations, ["challenge", "decline"])
        with self.subTest("in time"), self.fresh_guard() as guard:
            self.assertEqual(self.approve(CLOCK_MOVES=60000, TIME_PASSES=60000).returncode, 0)

    # The guard

    def test_only_the_real_guard_is_asked(self):
        self.enroll()
        for name, peer in {"the owner": os.geteuid(), "the sender": 451, "root": 0}.items():
            with self.subTest(name), self.fresh_guard() as guard:
                self.refused(self.approve(PEER=peer), 5)
                time.sleep(0.1)
                self.assertEqual((guard.operations, self.notes.read_text()), ([None], ""))
        self.refused(self.approve(), 5)  # Nobody listens.

    def test_only_installed_settings_are_used(self):
        self.enroll()
        guard = self.guard()
        self.refused(self.approve(ADMINISTRATOR=0), 3)
        for name, change in {"another owner": {"ownerUserId": 502}, "guard is the owner": {"guardUserId": os.geteuid()}, "guard is root": {"guardUserId": 0},
                             "no guard": {"guardUserId": None}, "version": {"version": 2}, "true as version": {"version": True}, "true as guard": {"guardUserId": True},
                             "fraction as version": {"version": 1.0}, "relative folder": {"socketDirectory": "guard"},
                             "long folder": {"socketDirectory": "/" + "a" * 120}, "large": {"signInDirectory": "/" + "a" * 5000}}.items():
            with self.subTest(name):
                self.configure(**change)
                self.refused(self.approve(PEER=int(change.get("guardUserId") or 0)), 3)
        self.configure()
        self.settings.chmod(0o664)
        self.refused(self.approve(), 3)
        self.settings.chmod(0o644)
        link = self.folder / "link.json"
        link.symlink_to(self.settings)
        self.refused(self.run_helper("chatgpt-approve", self.key, link, "sign-in", OPERATION), 3)
        shared = self.folder / "shared"
        shared.mkdir()
        shutil.copy(self.settings, shared / "guard.json")
        shared.chmod(0o777)
        self.refused(self.run_helper("chatgpt-approve", self.key, shared / "guard.json", "sign-in", OPERATION), 3)
        self.assertEqual((guard.requests, self.notes.read_text()), ([], ""))

    def test_settings_in_an_unusual_place_are_refused(self):
        self.enroll()
        guard = self.guard()
        def ask(path):
            return self.run_helper("chatgpt-approve", self.key, path, "sign-in", OPERATION)
        inner = self.folder / "inner"
        inner.mkdir(0o755)
        file = inner / "guard.json"
        shutil.copy(self.settings, file)
        self.assertEqual(ask(file).returncode, 0)
        guard.requests.clear()
        self.notes.write_text("")
        with self.subTest("folder through a link"):
            (self.folder / "way").symlink_to(inner)
            self.refused(ask(self.folder / "way/guard.json"), 3)
        with self.subTest("second name for the file"):
            os.link(file, self.folder / "second")
            self.refused(ask(file), 3)
            (self.folder / "second").unlink()
        with self.subTest("pipe"):
            os.mkfifo(inner / "pipe", 0o644)
            self.refused(ask(inner / "pipe"), 3)
        for place in (file, inner):
            with self.subTest("extra access rule", place=place.name):
                subprocess.run(["/bin/chmod", "+a", "everyone allow write", str(place)], check=True)
                self.refused(ask(file), 3)
                subprocess.run(["/bin/chmod", "-N", str(place)], check=True)
        self.assertEqual((guard.requests, self.notes.read_text()), ([], ""))
        self.assertEqual(ask(file).returncode, 0)

    def test_settings_on_a_volume_without_reliable_owners_are_refused(self):
        self.enroll()
        self.guard()
        for name, kind, owners, code in (("owners kept", "APFS", "on", 0), ("owners ignored", "APFS", "off", 3), ("other file system", "HFS+", "on", 3)):
            with self.subTest(name):
                image, mount = self.folder / f"{code}{owners}.dmg", self.folder / f"mount{code}{owners}"
                mount.mkdir()
                subprocess.run(["/usr/bin/hdiutil", "create", "-quiet", "-size", "8m", "-fs", kind, "-volname", "oa-check", str(image)], check=True, timeout=120)
                subprocess.run(["/usr/bin/hdiutil", "attach", "-quiet", "-nobrowse", "-owners", owners, "-mountpoint", str(mount), str(image)], check=True, timeout=120)
                try:
                    mount.chmod(0o755)
                    shutil.copy(self.settings, mount / "guard.json")
                    result = self.run_helper("chatgpt-approve", self.key, mount / "guard.json", "sign-in", OPERATION)
                    self.assertEqual(result.returncode, code, result.stderr)
                finally:
                    subprocess.run(["/usr/bin/hdiutil", "detach", "-quiet", "-force", str(mount)], check=True, timeout=120)

    def test_refusals_and_broken_answers_stop_the_helper(self):
        self.enroll()
        def good(guard, request):
            return {"version": 1, "details": {"payload": base64.b64encode(guard.challenge(request["details"])).decode()}}
        cases = {
            "busy": {"version": 1, "refused": "busy"}, "no payload": {"version": 1}, "not base64": {"version": 1, "details": {"payload": "*"}},
            "other version": lambda *ask: {**good(*ask), "version": 2}, "true as version": lambda *ask: {**good(*ask), "version": True}, "also refused": lambda *ask: {**good(*ask), "refused": "busy"},
            "extra detail": lambda *ask: {"version": 1, "details": {**good(*ask)["details"], "x": 1}},
            "too large": lambda *ask: json.dumps(good(*ask)).encode().ljust(32769), "not JSON": b"x", "empty": b"",
        }
        for name, answer in cases.items():
            with self.subTest(name), self.fresh_guard(reply={"challenge": answer}):
                self.refused(self.approve(), 5)
                self.assertEqual(self.notes.read_text(), "")
        with self.subTest("silent"), self.fresh_guard(reply={"challenge": None}):
            self.refused(self.approve(), 5)  # The helper gives up after 10 seconds.
        for name, answer in {"refused": {"version": 1, "refused": "unavailable"}, "no link": {"version": 1}}.items():
            with self.subTest(name), self.fresh_guard(reply={"approve": answer}):
                self.refused(self.approve(), 5)
                self.assertNotIn("BROWSER", self.notes.read_text())
        with self.subTest("confirmation refused"), self.fresh_guard(reply={"approve": {"version": 1, "refused": "unavailable"}}):
            self.refused(self.approve("confirm"), 5)
        with self.subTest("link for a confirmation"), self.fresh_guard(reply={"approve": {"version": 1, "details": {"link": LINK}}}):
            self.refused(self.approve("confirm"), 5)
            self.assertNotIn("BROWSER", self.notes.read_text())

    def test_only_the_openai_sign_in_page_is_opened(self):
        self.enroll()
        back = "redirect_uri=http%3A%2F%2F127.0.0.1%3A49160%2Fauth%2Fcallback"
        cases = {
            "http": LINK.replace("https:", "http:"), "host": LINK.replace("auth.openai.com", "auth.openai.com.example"),
            "user": LINK.replace("auth.openai.com", "auth.openai.com@example.com"), "port": LINK.replace("openai.com/", "openai.com:444/"),
            "path": LINK.replace("authorize", "authorize/../logout"), "file": "file:///etc/hosts", "fragment": LINK + "#x", "space": LINK + " x",
            "line": LINK + "\n", "no return": LINK.replace(back, "x=1"), "two returns": LINK + "&" + back,
            "return elsewhere": LINK.replace("127.0.0.1", "192.0.2.1"), "return by name": LINK.replace("127.0.0.1", "localhost"),
            "return path": LINK.replace("callback", "other"), "return without port": LINK.replace("%3A49160", ""),
            "return to port 0": LINK.replace("49160", "0"), "return to a large port": LINK.replace("49160", "65536"),
            "return named differently": LINK + "&redirect%5Furi=" + back[13:].replace("127.0.0.1", "192.0.2.1"),
            "return in capitals": LINK + "&REDIRECT_URI=" + back[13:].replace("127.0.0.1", "192.0.2.1"),
            "repeated name": LINK + "&state=other", "name without value": LINK + "&prompt", "empty name": LINK + "&=x", "empty part": LINK + "&",
            "port with a sign": LINK.replace("%3A49160", "%3A+49160"), "port with an encoded sign": LINK.replace("%3A49160", "%3A%2B49160"),
            "port with a zero in front": LINK.replace("%3A49160", "%3A049160"), "bad escape": LINK + "&x=%ZZ", "cut escape": LINK + "&x=%4", "escape in small letters": LINK + "&x=%3a",
            "raw plus": LINK + "&x=a+b", "raw equals": LINK + "&x=a=b",
            "long": LINK + "&x=" + "a" * 8192,
        }
        for name, link in cases.items():
            with self.subTest(name), self.fresh_guard(link=link):
                self.assertNotEqual(link, LINK)
                self.refused(self.approve(), 5)
                self.assertNotIn("BROWSER", self.notes.read_text())

    def test_wrong_arguments_and_keys(self):
        self.refused(self.approve(), 3)  # No key yet.
        self.enroll()
        guard = self.guard()
        for arguments in (("session", OPERATION), ("sign-in", OPERATION.upper()), ("sign-in", "x"), ("sign-in", "0" * 8 + "-0000-0000-0000-" + "0" * 12)):
            with self.subTest(arguments):
                self.refused(self.approve(*arguments), 2)
        self.refused(self.run_helper("chatgpt-approve", self.key, self.settings, "sign-in"), 2)
        self.refused(self.run_helper("chatgpt-approve", self.key, self.settings, "sign-in", OPERATION, "x"), 2)
        self.key.chmod(0o644)
        self.refused(self.approve(), 3)
        self.assertEqual((guard.requests, self.notes.read_text()), ([], ""))

    # The product build. No case here may come near a real prompt or key: each is stopped by more than one rule.

    def test_the_product_build_has_no_stand_in_and_trusts_only_root(self):
        self.assertNotIn(b"STAND_IN", self.product.read_bytes())
        self.enroll()
        guard = self.guard()
        self.refused(self.run_helper("chatgpt-approve", self.key, self.settings, "sign-in", OPERATION, program=self.product), 3)
        self.refused(self.run_helper("chatgpt-enroll", "identity-key", program=self.product), 3)
        self.refused(self.run_helper("chatgpt-approve", self.key, self.settings, "session", OPERATION, program=self.product), 2)
        self.assertEqual(guard.requests, [])

    def test_the_existing_commands_are_kept_apart(self):
        self.enroll()
        message = "Confluxor local identity operation refused.\n"
        for arguments, code in {(): 2, ("enroll",): 2, ("sign", "x", "chatgpt", "x"): 2, ("sign", self.key, "sign-in"): 2, ("sign", self.key, "session"): 2,
                                ("enroll", "/tmp/identity-key"): 3, ("enroll", "identity-key"): 3}.items():
            with self.subTest(arguments):
                result = self.run_helper(*arguments, program=self.product)
                self.assertEqual((result.returncode, result.stdout, result.stderr), (code, "", message))

    def test_the_signed_example(self):
        example = json.loads((HERE / "example-v1.json").read_text())
        public = base64.urlsafe_b64decode(example["publicKey"] + "=")
        for kind in ("signIn", "confirm"):
            approval = example[kind]["approval"]
            payload = base64.b64decode(approval["payload"])
            self.assertEqual(payload.decode(), example[kind]["payloadText"])
            self.assertEqual(tuple(json.loads(payload)), FIELDS)
            self.assertTrue(verified(public, payload, base64.b64decode(approval["signature"])))
            self.assertFalse(verified(public, payload + b" ", base64.b64decode(approval["signature"])))


if __name__ == "__main__":
    unittest.main()
