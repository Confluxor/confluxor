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
    info = path.stat()
    if not stat.S_ISDIR(info.st_mode) or info.st_uid != os.getuid() or info.st_mode & 0o077:
        raise Uncertain("launcher directory ownership or permissions differ")


def private_file(path):
    fd = os.open(path, os.O_RDONLY | os.O_NONBLOCK | os.O_NOFOLLOW)
    file = os.fdopen(fd, "rb")
    info = os.fstat(fd)
    if not stat.S_ISREG(info.st_mode) or info.st_uid != os.getuid() or info.st_nlink != 1 or info.st_mode & 0o022:
        file.close()
        raise Uncertain("unsafe launcher receipt")
    return file


def reconcile(directory, docker):
    private_directory(directory)
    name = "orchestrix-check-" + directory.name.removeprefix("orchestrix-build-")
    with private_file(directory / "launcher.lock") as activity:
        # .NET FileShare.None takes a native flock on this supported Linux target.
        # If it is still held, the launcher's normal cleanup remains authoritative.
        fcntl.flock(activity, fcntl.LOCK_EX | fcntl.LOCK_NB)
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


def reconcile_receipts(root, docker):
    unresolved = 0
    for directory in sorted(root.glob("orchestrix-build-*")):
        try:
            reconcile(directory, docker)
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
        if sys.platform != "linux" or os.getuid() == 0:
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
        if reconcile_receipts(args.tmpdir, docker):
            raise Uncertain("one or more launcher attempts require reconciliation")
    except (OSError, ValueError, subprocess.SubprocessError, Uncertain):
        print("Launcher recovery incomplete. Preserve receipts and hold admission.", file=sys.stderr)
        return 1
    print("Launcher receipts reconciled.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
