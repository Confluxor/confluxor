"""Apply one exact POSIX PostgreSQL 17 runtime login transition while the deployment epoch is fenced."""
import argparse
import hashlib
import importlib.util
import os
import pwd
from pathlib import Path
import re
import stat
import subprocess
import sys

spec = importlib.util.spec_from_file_location("credential_epoch", Path(__file__).with_name("credential-epoch.py"))
epoch = importlib.util.module_from_spec(spec)
spec.loader.exec_module(epoch)
storage, rotation = epoch.storage, epoch.rotation

# Stock Runtime roles only. Owners, migrators and arbitrary cluster roles cannot be selected.
RUNTIME = {"orchestrix": "orchestrix_app", "orchestrix_test": "orchestrix_test",
           "engineering_orchestrator": "orchestrator_app", "engineering_orchestrator_test": "orchestrator_test"}
PHASES = ("withdraw", "replace", "admit")


class ReplacementPending(ValueError):
    """The pinned replacement has not yet been observed on the fenced runtime identity."""


def reference(database, role, version):
    if not isinstance(version, str) or not re.fullmatch(r"[0-9a-f]{32}", version):
        raise ValueError("invalid public credential version")
    return f"orchestrix-postgres-login-v1\n{database}\n{role}\n{version}\n".encode("ascii")


def validate(plan, state):
    storage.expect(plan, ("version", "operation", "direction", "epoch", "cluster", "database", "databaseOid",
                          "role", "roleOid", "priorVersion", "nextVersion", "priorStageOid", "nextStageOid",
                          "admin", "operatorOsUser", "peer", "socket", "port", "psql", "psqlSha256"))
    if (state.get("phase") != "fenced" or plan["epoch"] != epoch.seal(state) or
            plan["operation"] != "postgres-login-cutover" or plan["direction"] not in ("activate", "rollback") or
            not isinstance(plan["database"], str) or RUNTIME.get(plan["database"]) != plan["role"] or
            not isinstance(plan["role"], str) or not re.fullmatch(r"[1-9][0-9]{0,19}", plan["cluster"]) or
            plan["operatorOsUser"] != pwd.getpwuid(os.geteuid()).pw_name or
            not re.fullmatch(r"[a-z_][a-z0-9_-]{0,62}", plan["peer"]) or
            not re.fullmatch(r"[a-z][a-z0-9_]{0,62}", plan["admin"]) or plan["admin"] in RUNTIME.values()):
        raise ValueError("cutover identity mismatch")
    for key in ("databaseOid", "roleOid", "priorStageOid", "nextStageOid"):
        if type(plan[key]) is not int or not 0 < plan[key] <= 4294967295:
            raise ValueError("invalid PostgreSQL catalog identity")
    if len({plan["roleOid"], plan["priorStageOid"], plan["nextStageOid"]}) != 3:
        raise ValueError("role identities overlap")
    if type(plan["port"]) is not int or not 1 <= plan["port"] <= 65535:
        raise ValueError("invalid PostgreSQL socket port")
    for key in ("socket", "psql"):
        path = Path(plan[key])
        if not path.is_absolute() or str(path) != str(path.resolve(strict=False)) or "," in str(path) or any(
                ord(c) < 32 for c in str(path)):
            raise ValueError("expected canonical absolute local path")
    storage.digest(plan["psqlSha256"])
    if plan["priorVersion"] == plan["nextVersion"]:
        raise ValueError("a new login version is required")
    for key, field in (("priorVersion", "priorArtifacts"), ("nextVersion", "artifacts")):
        pin = hashlib.sha256(reference(plan["database"], plan["role"], plan[key])).hexdigest()
        if state[field].get("postgres-login") != pin:
            raise ValueError("login version is outside the fenced transition")


def execute(plan, phase):
    # No password or verifier crosses the PostgreSQL connection. psql accepts only the fixed script.
    tool = Path(plan["psql"])
    for path in (tool, *tool.parents):
        info = path.lstat()
        mac_admin_directory = (sys.platform == "darwin" and stat.S_ISDIR(info.st_mode) and info.st_gid == 80
                               and not info.st_mode & 0o002)
        root_sticky_directory = stat.S_ISDIR(info.st_mode) and info.st_uid == 0 and info.st_mode & stat.S_ISVTX
        if (stat.S_ISLNK(info.st_mode) or info.st_uid not in (0, os.geteuid()) or
                info.st_mode & 0o022 and not (mac_admin_directory or root_sticky_directory)):
            raise ValueError("client path permits another writer")
    if not stat.S_ISREG(tool.stat().st_mode) or tool.name != "psql":
        raise ValueError("expected a regular PostgreSQL client")
    with tool.open("rb") as executable:
        digest = hashlib.file_digest(executable, "sha256").hexdigest()
    if digest != plan["psqlSha256"]:
        raise ValueError("PostgreSQL client identity differs")
    # Explicit libpq options in conninfo are mandatory even on an older client:
    # an unknown option fails the connection instead of being silently ignored.
    connection = f"dbname={plan['database']} requirepeer={plan['peer']} require_auth=none"
    args = [str(tool), "-X", "-w", "-qAt", "--set=ON_ERROR_STOP=1", "--host", plan["socket"],
            "--port", str(plan["port"]), "--dbname", connection, "--username", plan["admin"]]
    reverse = plan["direction"] == "rollback"
    previous, replacement = ("next", "prior") if reverse else ("prior", "next")
    values = {key: plan[key] for key in ("database", "databaseOid", "cluster", "role", "roleOid", "admin")}
    values.update(operator="peer:" + plan["operatorOsUser"], before="orx_cred_" + plan[previous + "Version"], after="orx_cred_" + plan[replacement + "Version"],
                  beforeOid=plan[previous + "StageOid"], afterOid=plan[replacement + "StageOid"],
                  withdraw=phase == "withdraw", replace=phase == "replace", admit=phase == "admit")
    for key, value in values.items():
        args += ["--set", f"{key}={value}"]
    sql = Path(__file__).with_name("postgres-login-cutover.psql").read_bytes()
    result = subprocess.run(args, input=sql, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=150,
                            env={"LC_ALL": "C", "PGPASSFILE": os.devnull, "PGREQUIREAUTH": "none",
                                 "PGREQUIREPEER": plan["peer"], "PGCONNECT_TIMEOUT": "5", "PGOPTIONS": "-c search_path=pg_catalog"})
    marker = result.stdout.splitlines()[-1:]
    if phase == "replace" and result.returncode == 0 and marker == [b"ORCHESTRIX_LOGIN_REPLACEMENT_PENDING"]:
        raise ReplacementPending()
    if result.returncode != 0 or marker != [b"ORCHESTRIX_LOGIN_PHASE_CONFIRMED"]:
        raise ValueError("PostgreSQL transition uncertain; reconcile from the retained intent")


def operate(root, approval, pin, *, apply=execute):
    with rotation.rotation_lock(root):
        plan = storage.load(approval, storage.digest(pin))
        state = storage.load(root / "credential-epoch.json")
        validate(plan, state)
        generation = storage.epoch(state["generation"])
        prefix = f"credential-{generation}-postgres-login-"
        direction = plan["direction"]
        if direction == "activate" and rotation.present(root / (prefix + "rollback.json")):
            raise ValueError("rollback has superseded this cutover")
        target = epoch.seal({key: plan[key] for key in (
            "socket", "port", "peer", "cluster", "database", "databaseOid", "role", "roleOid",
            "priorVersion", "nextVersion", "priorStageOid", "nextStageOid")})
        if direction == "rollback" and rotation.present(root / (prefix + "activate.json")):
            forward = storage.load(root / (prefix + "activate.json"))
            if forward.get("target") != target or forward.get("epoch") != plan["epoch"]:
                raise ValueError("rollback must address the same database and staged roles")
        journal = root / (prefix + direction + ".json")
        expected = {"version": 1, "approval": pin, "epoch": plan["epoch"], "direction": direction, "target": target,
                    "observation": epoch.LOGIN_OBSERVATION, "confirmed": 0}
        if rotation.present(journal):
            saved = storage.load(journal)
            done = saved.get("confirmed")
            if type(done) is not int or done not in range(len(PHASES) + 1) or saved != dict(expected, confirmed=done):
                raise ValueError("another transition owns this journal")
            expected = saved
        else:
            rotation.write_json(journal, expected)
        for index in range(expected["confirmed"], len(PHASES)):
            apply(plan, PHASES[index])
            expected["confirmed"] = index + 1
            rotation.write_json(journal, expected)
        return expected


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, required=True)
    parser.add_argument("--approval", type=Path, required=True)
    parser.add_argument("--approval-sha256", required=True)
    args = parser.parse_args()
    try:
        operate(args.root, args.approval, args.approval_sha256)
        print("PostgreSQL backend phases confirmed. Independent login and checkout proof is required for the epoch.")
    except ReplacementPending:
        print("PostgreSQL login remains fenced. Independently authorize and stage the pinned replacement, then retry.", file=sys.stderr)
        raise SystemExit(1)
    except (OSError, TypeError, ValueError, KeyError, RuntimeError, subprocess.SubprocessError):
        print("PostgreSQL cutover held. Preserve the fence and the exact transition journal.", file=sys.stderr)
        raise SystemExit(1)
