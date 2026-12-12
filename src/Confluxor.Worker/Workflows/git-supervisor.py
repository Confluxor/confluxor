"""Execute exactly one journaled Git helper, holding scratch custody across exec."""
import fcntl
import json
import os
import resource
import signal
import stat
import subprocess
import sys


def checked_file(parent, name):
    fd = os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=parent)
    info = os.fstat(fd)
    if (info.st_uid != os.geteuid() or info.st_nlink != 1 or not stat.S_ISREG(info.st_mode)
            or stat.S_IMODE(info.st_mode) != 0o600 or not 0 < info.st_size <= 131072):
        os.close(fd)
        raise ValueError("invalid receipt")
    return fd


def execute():
    path, ticket, nonce, invocation = sys.argv[1:]
    directory = os.open(path, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    owner = os.fstat(directory)
    if owner.st_uid != os.geteuid() or stat.S_IMODE(owner.st_mode) != 0o700:
        return 125
    fcntl.flock(directory, fcntl.LOCK_EX | fcntl.LOCK_NB)
    # The lock belongs to this open description and is inherited by Git. A
    # restart must acquire it before replacing or removing this exact directory.
    ticket_fd = checked_file(None, ticket)
    with os.fdopen(ticket_fd, "r", encoding="utf-8") as ticket_file:
        try:
            fcntl.flock(ticket_file, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            kind, owned, _, _, _, _, executable, _ = json.load(ticket_file)
        else:
            return 125
    with os.fdopen(checked_file(directory, "ready"), "r", encoding="utf-8") as ready:
        if (kind != "git-scratch-v1" or owned != nonce or
                ready.read(80) != f"{nonce}:{owner.st_ino}" or os.path.lexists(path + ".retired")):
            return 125
    with os.fdopen(checked_file(directory, "launch-" + invocation), "r", encoding="utf-8") as launch:
        command = json.load(launch)
    if not isinstance(command, list) or not command or command[0] != executable:
        return 125
    current = os.stat(path, follow_symlinks=False)
    if (current.st_dev, current.st_ino) != (owner.st_dev, owner.st_ino):
        return 125
    pack_limit = os.environ.pop("CONFLUXOR_GIT_ACQUISITION_PACK_LIMIT", None)
    if pack_limit is not None:
        if not pack_limit.isascii() or not pack_limit.isdecimal() or not 0 < int(pack_limit) <= 128 * 1024 * 1024:
            return 125
        limit = int(pack_limit)
        soft, hard = resource.getrlimit(resource.RLIMIT_FSIZE)
        available = min(value for value in (limit, soft, hard) if value != resource.RLIM_INFINITY)
        resource.setrlimit(resource.RLIMIT_FSIZE, (available, available))
    with subprocess.Popen(command, cwd=os.path.join(path, "metadata"), start_new_session=True,
                          pass_fds=(directory,)) as git:
        try:
            return git.wait(timeout=45)
        except subprocess.TimeoutExpired:
            # The unreaped direct child pins this process group ID. No PID from a receipt is used.
            os.killpg(git.pid, signal.SIGKILL)
            git.wait()
            return 125


try:
    sys.exit(execute())
except (OSError, ValueError):
    sys.exit(125)
