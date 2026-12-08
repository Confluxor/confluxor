"""Exercise multi-archive custody with two disposable recipient keys."""
import fcntl
import hashlib
import json
import os
from pathlib import Path
import subprocess
import shutil
import sys
import tempfile
import time
import uuid

ROOT = Path(__file__).resolve().parents[4]
SCRIPT = ROOT / "deploy/recovery/archive-set.py"


def encoded(value):
    return (json.dumps(value, sort_keys=True) + "\n").encode()


def saved(path, value):
    path.write_bytes(encoded(value))
    return hashlib.sha256(path.read_bytes()).hexdigest()


def exercise(directory, openssl):
    root = directory / "archive"
    root.mkdir(mode=0o700)
    set_id = uuid.uuid4().hex
    approval = directory / "approval.json"
    env = {**os.environ, "PATH": str(openssl.parent) + os.pathsep + os.defpath}
    passes = 0

    def command(action, value=None, *, expected=0, **options):
        nonlocal passes
        arguments = [sys.executable, "-I", "-B", str(SCRIPT), action, "--root", str(root)]
        approved = None
        if value is not None:
            approved = saved(approval, {"version": 1, "set": set_id, "action": action, **value})
            arguments += ["--approval", str(approval), "--approval-sha256", approved]
        for key, item in options.items():
            arguments += ["--" + key.replace("_", "-"), str(item)]
        result = subprocess.run(arguments, env=env, capture_output=True, timeout=25)
        assert result.returncode == expected, (action, result.returncode, result.stderr.decode())
        passes += 1
        return (json.loads(result.stdout) if result.returncode == 0 else None), approved

    def keys(label, epoch):
        cert, key = directory / (label + ".crt"), directory / (label + ".key")
        subprocess.run([openssl, "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
                        "-subj", "/CN=synthetic", "-out", cert, "-keyout", key], capture_output=True,
                       check=True, timeout=20)
        spki = subprocess.check_output([openssl, "pkey", "-in", key, "-pubout", "-outform", "DER"], timeout=10)
        return cert, key, {"epoch": epoch, "certificate": hashlib.sha256(cert.read_bytes()).hexdigest(),
                           "reader": hashlib.sha256(spki).hexdigest()}

    cert_1, key_1, writer_1 = keys("first", 1)
    cert_2, key_2, writer_2 = keys("second", 2)
    command("init", {"writer": writer_1}, certificate=cert_1)
    retain = int(time.time()) + 600
    initial = {}
    for name in ("database", "governance"):
        identity = uuid.uuid4().hex
        source = directory / name
        source.write_text("disposable " + name)
        plan = {"epoch": 1, "archive": identity, "plaintext": hashlib.sha256(source.read_bytes()).hexdigest(),
                "retainUntil": retain}
        result, _ = command("write", plan, source=source, certificate=cert_1)
        initial[identity] = (source, plan, result["ciphertext"])
    _, plan = command("begin", {"priorEpoch": 1, "replacement": writer_2}, certificate=cert_2)
    source, original, _ = next(iter(initial.values()))
    command("write", {**original, "archive": uuid.uuid4().hex}, source=source, certificate=cert_1, expected=1)
    command("begin", {"priorEpoch": 1, "replacement": writer_2}, certificate=cert_2)
    command("activate", {"rotation": plan, "inventory": "0" * 64}, expected=1)
    verified = {}
    for identity, (source, write, old_cipher) in initial.items():
        step = {"archive": identity, "rotation": plan}
        staged, _ = command("stage", step, key=key_1, certificate=cert_2)
        assert command("stage", step, key=key_1, certificate=cert_2)[0] == staged
        command("confirm", {**step, "ciphertext": staged["ciphertext"]}, key=key_1, expected=1)
        confirmed, confirmation = command("confirm", {**step, "ciphertext": staged["ciphertext"]}, key=key_2)
        verified[identity] = {"ciphertext": confirmed["ciphertext"], "approval": confirmation}
    activation = {"rotation": plan, "inventory": hashlib.sha256(encoded(verified)).hexdigest()}
    command("activate", activation)
    command("activate", activation)
    identity, (source, original, old_cipher) = next(iter(initial.items()))
    command("write", original, source=source, certificate=cert_1)
    command("withdraw", {"epoch": 1, "reader": writer_1["reader"]})
    recover = {"archive": identity, "epoch": 1, "ciphertext": old_cipher, "historical": False}
    command("recover", recover, key=key_1, destination=directory / "denied", expected=1)
    restored = directory / "historic"
    command("recover", {**recover, "historical": True}, key=key_1, destination=restored)
    assert restored.read_bytes() == source.read_bytes()
    restored = directory / "replacement"
    command("recover", {**recover, "epoch": 2, "ciphertext": verified[identity]["ciphertext"]},
            key=key_2, destination=restored)
    assert restored.read_bytes() == source.read_bytes()
    command("retire", {"epoch": 1, "reader": writer_1["reader"]}, expected=1)
    with (root / "rotation.lock").open("rb+") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        command("status", expected=1)
    print(f"Archive set checks: {passes} passed, 0 failed, 0 skipped.")


if __name__ == "__main__":
    os.umask(0o077)
    with tempfile.TemporaryDirectory(prefix="ox-archive-set-") as private:
        openssl = sys.argv[1] if len(sys.argv) == 2 else shutil.which("openssl")
        if openssl is None:
            raise SystemExit("An OpenSSL executable is required.")
        exercise(Path(private).resolve(), Path(openssl).resolve(strict=True))
