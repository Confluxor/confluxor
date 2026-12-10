"""Reconcile one stopped Linux launcher's private TMPDIR with its rootless Docker daemon."""
import argparse
import fcntl
import os
from pathlib import Path
import re
import stat
import subprocess
import sys


class Uncertain(Exception):
    pass


def private_directory(path):
    if not path.is_absolute() or path.resolve(strict=True) != path:
        raise Uncertain("redirected launcher directory")
    parent = os.open("/", os.O_RDONLY | os.O_DIRECTORY)
    try:
        for part in path.parts[1:]:
            child = os.open(part, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=parent)
            os.close(parent)
            parent = child
            info = os.fstat(parent)
            sticky_root = info.st_uid == 0 and info.st_mode & stat.S_ISVTX
            if info.st_uid not in (0, os.geteuid()) or (info.st_mode & 0o022 and not sticky_root):
                raise Uncertain("untrusted launcher ancestor")
        info = os.fstat(parent)
        if info.st_uid != os.geteuid() or stat.S_IMODE(info.st_mode) != 0o700:
            raise Uncertain("launcher directory ownership or permissions differ")
    finally:
        os.close(parent)


def private_file(path):
    fd = os.open(path, os.O_RDONLY | os.O_NONBLOCK | os.O_NOFOLLOW)
    file = os.fdopen(fd, "rb")
    info = os.fstat(fd)
    if not stat.S_ISREG(info.st_mode) or info.st_uid != os.geteuid() or info.st_nlink != 1 or stat.S_IMODE(info.st_mode) != 0o600:
        file.close()
        raise Uncertain("unsafe launcher receipt")
    return file


LABEL = "org.orchestrix.build.owner"
FILES = {"launcher.lock", "intent", "intent.pending", "container.id", "container.id.pending", "start", "start.pending", "attachment", "attachment.pending"}


def read_optional(directory, name):
    try:
        with private_file(directory / name) as file:
            result = file.read(257).decode("ascii")
            if not result or len(result) > 256:
                raise Uncertain("invalid launcher receipt")
            return result
    except FileNotFoundError:
        return None


def sync(directory):
    fd = os.open(directory, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)


def validate_contents(directory):
    for path in directory.iterdir():
        if path.name not in FILES:
            raise Uncertain("unexpected launcher files")
        with private_file(path):
            pass


def delete_retired(directory):
    private_directory(directory)
    validate_contents(directory)
    for item in directory.iterdir():
        item.unlink()
    directory.rmdir()
    sync(directory.parent)


def write(directory, name, value):
    path = directory / name
    pending = path.with_name(name + ".pending")
    try:
        with private_file(pending):
            pass
        pending.unlink()
    except FileNotFoundError:
        pass
    fd = os.open(pending, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
    with os.fdopen(fd, "wb") as output:
        output.write(value.encode("ascii"))
        output.flush()
        os.fsync(output.fileno())
    pending.rename(path)
    sync(directory)


def reconcile_owned(directory, docker, nonce, engine):
    validate_contents(directory)
    intent = read_optional(directory, "intent")
    if intent is not None:
        original_engine, run, operation = intent.split("\n")
        if (original_engine != engine or not re.fullmatch(r"[0-9a-f]{32}", run) or
                not re.fullmatch(r"[0-9a-f]{64}", operation) or
                docker(["info", "--format", "{{.ID}} {{.OSType}}"]).strip() != engine + " linux"):
            raise Uncertain("launcher intent differs from engine")
        identity = read_optional(directory, "container.id")
        start = read_optional(directory, "start")
        attachment = read_optional(directory, "attachment")
        attached_exit = None
        if attachment is not None:
            attached_id, attached_exit = attachment.split("\n")
            if attached_id != start or not re.fullmatch(r"[0-9]{1,3}", attached_exit) or int(attached_exit) >= 124:
                raise Uncertain("invalid attachment receipt")
        if (identity is not None and not re.fullmatch(r"[0-9a-f]{64}", identity) or
                start is not None and start != identity):
            raise Uncertain("invalid launcher acknowledgement")
        owner = "-".join((nonce, run, operation))
        result = "docker-result-" + operation
        prior = read_optional(directory.parent, result)
        if prior is not None and prior != "unknown" and (
                not re.fullmatch(r"[0-9]{1,3}", prior) or not 0 <= int(prior) < 124):
            raise Uncertain("invalid launcher result")

        def select(predicate):
            return docker(["container", "ls", "--all", "--no-trunc",
                           "--filter", predicate, "--format", "{{.ID}}"]).strip()

        found = select("label=" + LABEL + "=" + owner)
        if found:
            if not re.fullmatch(r"[0-9a-f]{64}", found) or identity not in (None, found):
                raise Uncertain("container identity differs")
            template = ('{{.Id}} {{index .Config.Labels "org.orchestrix.build.owner"}} '
                        '{{.State.Status}} {{.State.ExitCode}} {{.State.OOMKilled}} {{json .State.Error}}')
            actual, label, state, exit_code, oom, error = docker(
                ["container", "inspect", "--format", template, found]).strip().split(" ", 5)
            if actual != found or label != owner or start is None and state != "created":
                raise Uncertain("container ownership differs")
            if identity is None:
                write(directory, "container.id", found)
                identity = found
            if attached_exit is not None and attached_exit == exit_code and prior is None:
                status = exit_code if state == "exited" and oom == "false" and error == '""' and (
                    re.fullmatch(r"[0-9]{1,3}", exit_code) and int(exit_code) < 124) else "unknown"
                if status != "unknown":
                    write(directory.parent, result, status)
            docker(["container", "rm", "--force", identity], require_success=False)
            if select("label=" + LABEL + "=" + owner):
                raise Uncertain("owned container still present")
        if identity is None or select("id=" + identity):
            raise Uncertain("container absence could not be established")
        if start is not None and read_optional(directory.parent, result) is None:
            write(directory.parent, result, "unknown")
    elif {p.name for p in directory.iterdir()} - {"launcher.lock", "intent.pending"}:
        raise Uncertain("incomplete launcher receipt")
    retired = directory.with_name(".orchestrix-docker-retired-" + nonce)
    directory.rename(retired)
    sync(directory.parent)
    delete_retired(retired)


def reconcile(directory, docker, engine=None):
    private_directory(directory)
    name = "orchestrix-check-" + directory.name.removeprefix("orchestrix-build-")
    with private_file(directory / "launcher.lock") as activity:
        # .NET FileShare.None takes a native flock on this supported Linux target.
        # If it is still held, the launcher's normal cleanup remains authoritative.
        fcntl.flock(activity, fcntl.LOCK_EX | fcntl.LOCK_NB)
        nonce = directory.name.removeprefix("orchestrix-build-")
        if engine is not None and re.fullmatch(r"[0-9a-f]{32}", nonce):
            reconcile_owned(directory, docker, nonce, engine)
            return
        if {p.name for p in directory.iterdir()} != {"launcher.lock", "container.id"}:
            raise Uncertain("incomplete launcher receipt")
        with private_file(directory / "container.id") as receipt:
            raw = receipt.read(66)
        if not re.fullmatch(rb"[0-9a-f]{64}\n?", raw):
            raise Uncertain("invalid full container identity")
        identity = raw.rstrip(b"\n").decode("ascii")
        query = ["container", "ls", "--all", "--no-trunc", "--filter", "id=" + identity,
                 "--format", "{{.ID}} {{.Names}}"]
        existing = docker(query).strip()
        if existing:
            if existing != f"{identity} {name}":
                raise Uncertain("daemon object differs from launcher evidence")
            # The engine can auto-remove between observation and rm. Only a fresh
            # successful lookup can establish absence after a concurrent exit.
            docker(["container", "rm", "--force", identity], require_success=False)
            if docker(query).strip():
                raise Uncertain("daemon still has the acknowledged container")
        (directory / "container.id").unlink()
        (directory / "launcher.lock").unlink()
        directory.rmdir()


def reconcile_receipts(root, docker, engine=None):
    unresolved = 0
    if engine is not None:
        for directory in sorted(root.glob(".orchestrix-docker-retired-*")):
            try:
                if not re.fullmatch(r"[0-9a-f]{32}", directory.name.removeprefix(".orchestrix-docker-retired-")):
                    raise Uncertain("invalid retired launcher identity")
                delete_retired(directory)
            except (OSError, Uncertain):
                unresolved += 1
    for directory in sorted(root.glob("orchestrix-build-*")):
        try:
            reconcile(directory, docker, engine)
        except (OSError, ValueError, subprocess.SubprocessError, Uncertain):
            # Keep this receipt and continue reconciling independently acknowledged attempts.
            unresolved += 1
    return unresolved


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ("tmpdir", "config", "socket", "docker"):
        parser.add_argument("--" + arg, required=True, type=Path)
    parser.add_argument("--daemon-id", required=True, help="previously approved identity for this receipt root")
    args = parser.parse_args()
    try:
        if sys.platform != "linux" or os.getuid() == 0 or os.getuid() != os.geteuid():
            raise Uncertain("requires a designated non-root Linux launcher identity")
        private_directory(args.tmpdir)
        private_directory(args.config)
        if not args.docker.is_absolute() or not args.socket.is_absolute() or not args.socket.is_socket():
            raise Uncertain("requires a local Docker executable and socket")

        def docker(command, require_success=True):
            result = subprocess.run([args.docker, "--config", args.config, "--host", "unix://" + str(args.socket),
                                     *command], env={}, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                                    stderr=subprocess.DEVNULL, text=True, timeout=10)
            if require_success and result.returncode:
                raise Uncertain("daemon could not verify container state")
            return result.stdout

        if not args.daemon_id or docker(["info", "--format", "{{.ID}}"]).strip() != args.daemon_id:
            raise Uncertain("daemon differs from the designated recovery authority")
        if "name=rootless" not in docker(["info", "--format", "{{range .SecurityOptions}}{{println .}}{{end}}"]).splitlines():
            raise Uncertain("daemon lacks confirmed rootless mode")
        path = args.tmpdir / ".orchestrix-docker.lock"
        fd = os.open(path, os.O_CREAT | os.O_RDWR | os.O_NOFOLLOW | os.O_NONBLOCK, 0o600)
        with os.fdopen(fd, "rb+") as lock:
            info = os.fstat(lock.fileno())
            if not stat.S_ISREG(info.st_mode) or info.st_uid != os.getuid() or info.st_nlink != 1 or info.st_mode & 0o077:
                raise Uncertain("unsafe launcher lock")
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            unresolved = reconcile_receipts(args.tmpdir, docker, args.daemon_id)
            if docker(["container", "ls", "--all", "--no-trunc", "--filter", "label=" + LABEL,
                       "--format", "{{.ID}}"]).strip():
                unresolved += 1
        if unresolved:
            raise Uncertain("one or more launcher attempts require reconciliation")
    except (OSError, ValueError, subprocess.SubprocessError, Uncertain):
        print("Launcher recovery incomplete. Preserve receipts and hold admission.", file=sys.stderr)
        return 1
    print("Launcher receipts reconciled.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
