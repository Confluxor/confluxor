"""Operate a POSIX CMS archive set under a single independently provisioned writer epoch."""
import argparse
from datetime import datetime, timezone
import hashlib
import importlib.util
from pathlib import Path
import re
import secrets
import sys

spec = importlib.util.spec_from_file_location("orchestrix_rotation", Path(__file__).with_name("rotate-cms.py"))
rotation = importlib.util.module_from_spec(spec)
spec.loader.exec_module(rotation)
archive = rotation.archive
MAXIMUM = 2 * 1024 * 1024


def load(path, approved=None):
    with archive.private_input(path, single_link=True) as file:
        data = file.read(MAXIMUM + 1)
    if not 0 < len(data) <= MAXIMUM:
        raise ValueError("archive set document size is invalid")
    if approved is not None:
        archive.check_digest(hashlib.sha256(data).hexdigest(), approved)
    return rotation.decode(data)


def now():
    return int(datetime.now(timezone.utc).timestamp())


def ident(value):
    if not isinstance(value, str) or not re.fullmatch(r"[0-9a-f]{32}", value):
        raise ValueError("archive identity must use canonical UUID bytes")
    return value


def digest(value):
    if not isinstance(value, str) or not re.fullmatch(r"[0-9a-f]{64}", value):
        raise ValueError("invalid archive digest")
    return value


def epoch(value):
    if type(value) is not int or not 1 <= value <= 2147483647:
        raise ValueError("invalid archive epoch")
    return value


def recipient(value):
    if not isinstance(value, dict) or set(value) != {"epoch", "certificate", "reader"}:
        raise ValueError("invalid archive recipient")
    epoch(value["epoch"])
    digest(value["certificate"])
    digest(value["reader"])
    return value


def expect(value, fields):
    if not isinstance(value, dict) or set(value) != set(fields) or type(value.get("version")) is not int or value["version"] != 1:
        raise ValueError("unsupported archive-set document")


def snapshot(root, state):
    # Every state transition and writer uses the same private cross-process lock.
    if len(rotation.encoded(state)) > MAXIMUM:
        raise ValueError("archive set exceeds its inventory bound")
    rotation.write_json(root / "inventory-v1.json", state)


def ciphertext(root, archive_id, generation):
    return root / (ident(archive_id) + "." + str(epoch(generation)) + ".cms")


def authenticate_certificate(path, generation):
    if rotation.public_key_pin(path, certificate=True, approved=generation["certificate"]) != generation["reader"]:
        raise ValueError("archive writer certificate differs from its reader identity")


def authenticate_reader(path, generation):
    archive.check_digest(rotation.public_key_pin(path), generation["reader"])


def accept(args, root, state, approval):
    action = args.action
    if action == "status":
        return state

    if action == "write":
        expect(approval, ("version", "set", "action", "epoch", "archive", "plaintext", "retainUntil"))
        generation = state["writer"]
        approved_epoch = epoch(approval["epoch"])
        archive_id = ident(approval["archive"])
        digest(approval["plaintext"])
        if type(approval["retainUntil"]) is not int or len(state["archives"]) >= 4096 and archive_id not in state["archives"]:
            raise ValueError("archive retention or inventory is invalid")
        if archive_id in state["archives"]:
            entry = state["archives"][archive_id]
            if entry["writeApproval"] != args.approval_sha256:
                raise ValueError("archive identity already has a different approval")
            version = entry["copies"][str(approved_epoch)]
            archive.check_digest(rotation.file_pin(ciphertext(root, archive_id, approved_epoch)), version)
            return {"state": "written", "ciphertext": version}
        if state["rotation"] or approved_epoch != generation["epoch"]:
            raise ValueError("archive writer epoch is fenced")
        if approval["retainUntil"] <= now():
            raise ValueError("archive retention expired before the write")
        if state["pending"] not in (None, args.approval_sha256):
            raise ValueError("another writer owns the pending archive")
        output = ciphertext(root, archive_id, generation["epoch"])
        if state["pending"] is None:
            if rotation.present(output):
                raise ValueError("archive exists without an acknowledged write intent")
            state["pending"] = args.approval_sha256
            snapshot(root, state)
        if rotation.present(output):
            # A crash may leave the publication durable while its inventory update is absent.
            verify_copy(args, root, output, generation, approval["plaintext"])
            sealed = digest(args.ciphertext_sha256)
        else:
            authenticate_certificate(args.certificate, generation)
            if not args.source:
                raise ValueError("archive source is required")
            archive.check_digest(rotation.file_pin(args.source), approval["plaintext"])
            sealed = archive.transform("protect", args.source, output, args.certificate, generation["certificate"])
            # Detect a source change while its private pathname was opened by the CMS adapter.
            archive.check_digest(rotation.file_pin(args.source), approval["plaintext"])
        state["archives"][archive_id] = {"plaintext": approval["plaintext"], "retainUntil": approval["retainUntil"],
                                         "writeApproval": args.approval_sha256,
                                         "copies": {str(generation["epoch"]): sealed}}
        state["pending"] = None
        snapshot(root, state)
        return {"state": "written", "ciphertext": sealed}

    if action == "begin":
        expect(approval, ("version", "set", "action", "priorEpoch", "replacement"))
        old = state["writer"]
        new = recipient(approval["replacement"])
        if state["rotation"]:
            if state["rotation"]["approval"] == args.approval_sha256:
                return {"state": "fenced"}
            raise ValueError("another archive rotation is active")
        if state["lastActions"].get("begin") == args.approval_sha256:
            return {"state": "applied"}
        if state["pending"] or approval["priorEpoch"] != old["epoch"] or new["epoch"] != old["epoch"] + 1 or new["reader"] == old["reader"]:
            raise ValueError("replacement epoch is stale or the archive writer has pending work")
        authenticate_certificate(args.certificate, new)
        state["rotation"] = {"approval": args.approval_sha256, "replacement": new, "staged": {}, "verified": {}}
        snapshot(root, state)
        return {"state": "fenced"}

    if action in ("stage", "confirm"):
        extra = ("ciphertext",) if action == "confirm" else ()
        expect(approval, ("version", "set", "action", "archive", "rotation", *extra))
        pending = state["rotation"]
        if not pending or pending["approval"] != approval["rotation"]:
            raise ValueError("archive operation has no current rotation approval")
        archive_id = ident(approval["archive"])
        entry = state["archives"][archive_id]
        old, new = state["writer"], pending["replacement"]
        original = ciphertext(root, archive_id, old["epoch"])
        output = ciphertext(root, archive_id, new["epoch"])
        archive.check_digest(rotation.file_pin(original), entry["copies"][str(old["epoch"])])
        prior = pending["staged"].get(archive_id)
        if action == "confirm":
            sealed = digest(approval["ciphertext"])
            if prior is not None:
                archive.check_digest(prior, sealed)
            verify_copy(args, root, output, new, entry["plaintext"], sealed)
            pending["staged"][archive_id] = sealed
            pending["verified"][archive_id] = {"ciphertext": sealed, "approval": args.approval_sha256}
        elif prior is not None:
            archive.check_digest(rotation.file_pin(output), prior)
            return {"state": "staged", "ciphertext": prior}
        else:
            if rotation.present(output):
                raise ValueError("replacement exists without a staging receipt and requires independent confirmation")
            authenticate_reader(args.key, old)
            authenticate_certificate(args.certificate, new)
            plain = root / ("scratch." + secrets.token_hex(16))
            try:
                value = archive.transform("recover", original, plain, args.key, entry["copies"][str(old["epoch"])])
                archive.check_digest(value, entry["plaintext"])
                sealed = archive.transform("protect", plain, output, args.certificate, new["certificate"])
            finally:
                plain.unlink(missing_ok=True)
            pending["staged"][archive_id] = sealed
        snapshot(root, state)
        return {"state": "verified" if action == "confirm" else "staged", "ciphertext": sealed}

    if action == "activate":
        expect(approval, ("version", "set", "action", "rotation", "inventory"))
        if state["lastActions"].get(action) == args.approval_sha256:
            return {"state": "applied"}
        pending = state["rotation"]
        if not pending or pending["approval"] != approval["rotation"] or set(pending["verified"]) != set(state["archives"]):
            raise ValueError("replacement writer requires independently verified copies of the entire archive set")
        archive.check_digest(hashlib.sha256(rotation.encoded(pending["verified"])).hexdigest(), digest(approval["inventory"]))
        new = pending["replacement"]
        for archive_id, confirmation in pending["verified"].items():
            sealed = confirmation["ciphertext"]
            archive.check_digest(rotation.file_pin(ciphertext(root, archive_id, new["epoch"])), sealed)
            state["archives"][archive_id]["copies"][str(new["epoch"])] = sealed
        state["readers"][str(new["epoch"])] = {"recipient": new, "state": "active"}
        state["lastActions"]["begin"] = pending["approval"]
        state["writer"], state["rotation"] = new, None
    elif action in ("withdraw", "retire"):
        expect(approval, ("version", "set", "action", "epoch", "reader"))
        if state["lastActions"].get(action) == args.approval_sha256:
            return {"state": "applied"}
        target = str(epoch(approval["epoch"]))
        reader = state["readers"][target]
        if state["rotation"] or target == str(state["writer"]["epoch"]) or reader["recipient"]["reader"] != digest(approval["reader"]):
            raise ValueError("the archive reader cannot change while it is a current writer")
        if action == "withdraw" and reader["state"] == "active":
            reader["state"] = "historical"
        elif action == "retire" and reader["state"] == "historical":
            if any(target in entry["copies"] and entry["retainUntil"] >= now() for entry in state["archives"].values()):
                raise ValueError("retention still requires the historical reader")
            reader["state"] = "retired"
        else:
            raise ValueError("archive reader transition is not current")
    elif action == "recover":
        expect(approval, ("version", "set", "action", "archive", "epoch", "ciphertext", "historical"))
        generation = str(epoch(approval["epoch"]))
        reader = state["readers"][generation]
        entry = state["archives"][ident(approval["archive"])]
        if type(approval["historical"]) is not bool or reader["state"] != ("historical" if approval["historical"] else "active"):
            raise ValueError("recovery requires current authority for the exact reader class")
        sealed = digest(approval["ciphertext"])
        archive.check_digest(sealed, entry["copies"][generation])
        authenticate_reader(args.key, reader["recipient"])
        archive.transform("recover", ciphertext(root, approval["archive"], approval["epoch"]), args.destination, args.key, sealed)
        return {"state": "recovered"}
    else:
        raise ValueError("unsupported archive set transition")
    state["lastActions"][action] = args.approval_sha256
    snapshot(root, state)
    return {"state": "applied"}


def verify_copy(args, root, source, generation, expected, sealed=None):
    exact = sealed if sealed is not None else digest(args.ciphertext_sha256)
    authenticate_reader(args.key, generation)
    safe = root / ("scratch." + secrets.token_hex(16))
    try:
        result = archive.transform("recover", source, safe, args.key, exact)
        archive.check_digest(result, expected)
    finally:
        safe.unlink(missing_ok=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("init", "write", "begin", "stage", "confirm", "activate", "withdraw", "recover", "retire", "status"))
    parser.add_argument("--root", required=True, type=Path)
    parser.add_argument("--approval", type=Path)
    parser.add_argument("--approval-sha256")
    parser.add_argument("--source", type=Path)
    parser.add_argument("--certificate", type=Path)
    parser.add_argument("--key", type=Path)
    parser.add_argument("--destination", type=Path)
    parser.add_argument("--ciphertext-sha256")
    args = parser.parse_args()
    root = args.root
    inventory = root / "inventory-v1.json"
    try:
        with rotation.rotation_lock(root):
            approval = None if args.action == "status" else load(args.approval, digest(args.approval_sha256))
            if args.action == "init":
                expect(approval, ("version", "set", "action", "writer"))
                if approval["action"] != "init":
                    raise ValueError("wrong archive set approval")
                ident(approval["set"])
                writer = recipient(approval["writer"])
                authenticate_certificate(args.certificate, writer)
                initial = {"version": 1, "set": approval["set"], "writer": writer, "archives": {}, "pending": None,
                           "rotation": None, "lastActions": {"init": args.approval_sha256},
                           "readers": {str(writer["epoch"]): {"recipient": writer, "state": "active"}}}
                if rotation.present(inventory):
                    if load(inventory)["lastActions"].get("init") != args.approval_sha256:
                        raise ValueError("archive set already exists")
                else:
                    snapshot(root, initial)
                result = {"state": "initialized"}
            else:
                state = load(inventory)
                expect(state, ("version", "set", "writer", "archives", "rotation", "pending", "readers", "lastActions"))
                if approval is not None and (approval.get("set"), approval.get("action")) != (state["set"], args.action):
                    raise ValueError("archive action differs from independent approval")
                result = accept(args, root, state, approval)
            sys.stdout.buffer.write(rotation.encoded(result))
    except (OSError, TypeError, AttributeError, ValueError, KeyError, RuntimeError):
        print("Archive-set operation refused or could not be confirmed.", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
