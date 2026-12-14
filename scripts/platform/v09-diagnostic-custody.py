#!/usr/bin/env python3
"""Check custody of the single disposable V09 source-transport reproduction."""
import argparse
from contextlib import closing
import hashlib
import ipaddress
import os
from pathlib import Path
import select
import signal
import stat
import subprocess

ASSEMBLY_SHA = "e333ff05a7d4bf68cc38b1c6ebc0ab73d453217c97200e80a293f85acbff8f08"
ASSEMBLY_INODE = 19721040
LOG_INODE = 19721221
LSOF = "/usr/sbin/lsof"


def private_file(path, inode, owner):
    info = path.lstat()
    if (path.resolve(strict=True) != path or not stat.S_ISREG(info.st_mode)
            or info.st_uid != owner or info.st_nlink != 1
            or info.st_mode & 0o022 or info.st_ino != inode):
        raise ValueError("historical diagnostic file custody differs")
    return (info.st_dev, info.st_ino, str(path))


def lsof(*args):
    result = subprocess.run([LSOF, "-nP", *args], capture_output=True, text=True, timeout=8)
    if result.stderr or result.returncode not in (0, 1) or bool(result.stdout) != (result.returncode == 0):
        raise ValueError("open-file inspection did not conclusively complete")
    return result.stdout


def parse(text):
    processes = {}
    for line in text.splitlines():
        key, value = line[0], line[1:]
        if key == "p":
            process = {"files": []}
            if int(value) in processes:
                raise ValueError("duplicate process in open-file inspection")
            processes[int(value)] = process
        elif key == "f":
            fields = {"f": value}
            process["files"].append(fields)
        elif key in ("c", "u"):
            process[key] = value
        elif key == "T":
            if value.startswith("ST="):
                fields["state"] = value[3:]
        elif key in ("D", "i", "n", "P"):
            fields[key] = value
    return processes


def matches(fields, identity):
    return (int(fields.get("D", "0"), 16), int(fields.get("i", "0")), fields.get("n")) == identity


def find(processes, assembly, log, owner):
    found = None
    for pid, process in processes.items():
        mapped = any(file["f"] == "txt" and matches(file, assembly) for file in process["files"])
        if not mapped:
            if process.get("c") == "dotnet" and any(matches(file, assembly) for file in process["files"]):
                raise ValueError("runtime holds the diagnostic assembly without its verified mapping")
            continue
        logs = {file["f"] for file in process["files"] if matches(file, log)}
        if process.get("c") != "dotnet" or process.get("u") != str(owner) or not {"1", "2"} <= logs or found is not None:
            raise ValueError("the exact diagnostic process is ambiguous or has changed custody")
        found = pid
    return found


def endpoint(text):
    address, port = text.rsplit(":", 1)
    value = ipaddress.ip_address(address.strip("[]"))
    if isinstance(value, ipaddress.IPv6Address):
        if value.ipv4_mapped is not None:
            value = value.ipv4_mapped
        elif int(value) >> 32 == 0 and not value.is_loopback:
            value = ipaddress.IPv4Address(int(value))
    return value.is_loopback, int(port)


def quiescent(sockets):
    for opened in sockets:
        local, remote = opened["n"].split("->")
        local_loopback, _ = endpoint(local)
        remote_loopback, remote_port = endpoint(remote)
        protocol = opened.get("P")
        if not (local_loopback and remote_loopback and
                (protocol == "TCP" and opened.get("state") == "CLOSED" or
                 protocol == "UDP" and remote_port == 42)):
            raise ValueError("diagnostic owns an unexpected network endpoint")


def inspect(root, owner):
    path = root / "bin/Debug/net10.0/Confluxor.Workflows.Tests.dll"
    assembly = private_file(path, ASSEMBLY_INODE, owner)
    log = private_file(root / "repro.log", LOG_INODE, owner)
    if hashlib.sha256(path.read_bytes()).hexdigest() != ASSEMBLY_SHA:
        raise ValueError("historical diagnostic assembly differs")
    files = parse(lsof("-F", "pcuDfin", assembly[2], log[2]))
    pid = find(files, assembly, log, owner)
    if pid is not None:
        sockets = parse(lsof("-a", "-p", str(pid), "-i", "-F", "pcufPnT"))
        quiescent(sockets.get(pid, {}).get("files", []))
    return pid


def terminate(root, owner, expected):
    with closing(select.kqueue()) as queue:
        try:
            queue.control([select.kevent(expected, filter=select.KQ_FILTER_PROC,
                                         flags=select.KQ_EV_ADD | select.KQ_EV_ONESHOT,
                                         fflags=select.KQ_NOTE_EXIT)], 0)
        except ProcessLookupError:
            if inspect(root, owner) is None:
                return
            raise
        current = inspect(root, owner)
        if current is None:
            return
        if current != expected or queue.control(None, 1, 0):
            raise ValueError("diagnostic identity changed before TERM")
        try:
            os.kill(current, signal.SIGTERM)
        except ProcessLookupError:
            if inspect(root, owner) is None:
                return
            raise
        if not queue.control(None, 1, 8) or inspect(root, owner) is not None:
            raise ValueError("the verified disposable diagnostic did not exit after TERM")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--witness", action="store_true")
    mode.add_argument("--terminate-expected", metavar="PID_OR_ABSENT")
    args = parser.parse_args()
    owner = os.geteuid()
    if owner == 0:
        parser.exit(1, "STOP. Run as the original ordinary graphical account.\n")
    try:
        pid = inspect(args.root, owner)
        if args.witness:
            print("absent" if pid is None else pid)
        elif pid is None:
            print("Diagnostic absent by exact assembly and log custody. No cleanup needed.")
        elif args.terminate_expected is None:
            print(f"Exact disposable diagnostic PID {pid} verified. No active TCP connection or listening socket.")
        elif args.terminate_expected != str(pid):
            raise ValueError("current diagnostic does not match the preflight witness")
        else:
            terminate(args.root, owner, pid)
            print("Exact disposable diagnostic exited. No cleanup remains.")
    except (OSError, KeyError, ValueError, subprocess.SubprocessError) as error:
        parser.exit(1, f"STOP. Diagnostic check: {error}\n")


if __name__ == "__main__":
    main()
