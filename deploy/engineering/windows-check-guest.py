#!/usr/bin/env python3
"""OpenSSH forced command for a dedicated rootless Docker engine in a Hyper-V Linux guest."""
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import signal
import stat
import subprocess
import sys
import tempfile
import uuid

LABEL = "org.orchestrix.windows-check."
HEX = r"[0-9a-f]{64}"
NONCE = r"[0-9a-f]{32}"
IMAGE = r"[a-z0-9][a-z0-9._:/-]{0,254}@sha256:" + HEX
MAX_INPUT = 20 * 1024 * 1024
BOOTSTRAP = 'umask 077; /bin/tar -xf - --no-same-owner --no-same-permissions || exit 125; exec "$@"'


class Refused(Exception):
    pass


def require(condition):
    if not condition:
        raise Refused()


def private(path, flags=0):
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | flags)
    info = os.fstat(fd)
    if (info.st_uid != os.getuid() or info.st_mode & 0o077 or
        not (stat.S_ISDIR(info.st_mode) if flags == os.O_DIRECTORY else
             stat.S_ISREG(info.st_mode) and info.st_nlink == 1)):
        os.close(fd)
        raise Refused()
    return fd


def matches(pattern, value):
    return isinstance(value, str) and re.fullmatch(pattern, value) is not None


def unique_json(data):
    def pairs(values):
        result = {}
        for key, value in values:
            require(key not in result)
            result[key] = value
        return result
    return json.loads(data, object_pairs_hook=pairs)


def exclusive(path, data):
    fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
    with os.fdopen(fd, "wb") as output:
        output.write(data)
        output.flush()
        os.fsync(output.fileno())


def durable_receipt(directory, filename, data, directory_fd):
    target = directory / filename
    require(not target.exists() and not target.is_symlink())
    pending = directory / (filename + ".pending")
    pending.unlink(missing_ok=True)
    exclusive(pending, data)
    pending.rename(target)
    os.fsync(directory_fd)


class Guest:
    def __init__(self, policy, digest, directory, socket):
        self.policy = policy
        self.digest = digest
        self.directory = directory
        self.socket = socket

    def docker(self, *arguments, source=subprocess.DEVNULL, timeout=4, capture=True):
        result = subprocess.run(
            ["/usr/bin/docker", "--config", str(self.directory), "--host", "unix://" + str(self.socket), *arguments],
            stdin=source, stdout=subprocess.PIPE if capture else subprocess.DEVNULL, stderr=subprocess.DEVNULL,
            env={"PATH": "/usr/bin:/bin", "LANG": "C"}, timeout=timeout)
        if capture:
            require(result.returncode == 0 and len(result.stdout) <= 65536)
            return result.stdout
        return result.returncode

    def validate_engine(self):
        engine = unique_json(self.docker("info", "--format", "{{json .}}"))
        require(engine["ID"] == self.policy["engineId"] and engine["OSType"] == "linux" and
                engine["CgroupVersion"] == "2" and
                all(engine.get(capability) is True for capability in (
                    "MemoryLimit", "SwapLimit", "PidsLimit", "CpuCfsQuota")))
        security = engine["SecurityOptions"]
        require("name=rootless" in security and "name=seccomp,profile=builtin" in security)

    def reconcile(self, directory_fd):
        try:
            fd = private(self.directory / "attempt.json")
        except FileNotFoundError:
            # Only an acknowledged removal can retire the intent before the ID.
            # A remaining ID may be retired after a fresh read proves exact absence.
            try:
                acknowledged = self.read_id()
            except FileNotFoundError:
                return
            require(self.absent(acknowledged))
            (self.directory / "container.id").unlink()
            os.fsync(directory_fd)
            return
        with os.fdopen(fd, "rb") as stream:
            record = unique_json(stream.read(4097))
        legacy = record.keys() == {"engine", "nonce", "run", "policy"}
        operation = record.get("operation")
        require((legacy or record.keys() == {"engine", "nonce", "run", "policy", "operation"} and matches(HEX, operation)) and
                record["engine"] == self.policy["engineId"] and matches(NONCE, record["nonce"]) and
                matches(NONCE, record["run"]) and matches(HEX, record["policy"]))
        name = "orchestrix-win-" + record["nonce"]
        try:
            acknowledged = self.read_id()
        except FileNotFoundError:
            acknowledged = None

        try:
            with os.fdopen(private(self.directory / "start.id"), "rb") as stream:
                started = stream.read(65).decode("ascii")
            require(not legacy and matches(HEX, started) and started == acknowledged)
        except FileNotFoundError:
            started = None

        def existing():
            return self.docker("container", "ls", "--all", "--no-trunc",
                               "--filter", "name=^/" + name + "$", "--format", "{{.ID}}").decode("ascii").splitlines()

        found = existing()
        if found:
            require(len(found) == 1 and matches(HEX, found[0]) and acknowledged in (None, found[0]))
            identity = found[0]
            inspection, = unique_json(self.docker("container", "inspect", identity))
            labels = inspection["Config"]["Labels"]
            require(inspection["Id"] == identity and inspection["Name"] == "/" + name and
                    all(labels.get(LABEL + key) == record[key] for key in ("nonce", "run", "policy")) and
                    (legacy or labels.get(LABEL + "operation") == operation))
            # Record the ID before removing an object found after a lost create acknowledgement.
            if acknowledged is None:
                durable_receipt(self.directory, "container.id", identity.encode("ascii"), directory_fd)
                acknowledged = identity
            if not legacy:
                state = inspection["State"]
                if started is None:
                    require(state["Status"] == "created")
                else:
                    self.record_result(operation, state, directory_fd, allow_unknown=False)
            self.docker("container", "rm", "--force", identity, capture=False)
            require(not existing())
        # A name alone grants no deletion authority. With no acknowledged ID, absence can race
        # a create the daemon accepted before the original caller disappeared.
        require(acknowledged is not None)
        require(self.absent(acknowledged))
        if started is not None:
            self.record_result(operation, {}, directory_fd)
            (self.directory / "start.id").unlink()
            os.fsync(directory_fd)
        # The outcome precedes ownership retirement. A remaining ID still requires exact absence.
        (self.directory / "attempt.json").unlink()
        os.fsync(directory_fd)
        (self.directory / "container.id").unlink()
        os.fsync(directory_fd)

    def read_result(self, operation):
        try:
            with os.fdopen(private(self.directory / ("result-" + operation)), "rb") as stream:
                result = stream.read(8)
            require(result in (b"passed", b"failed", b"unknown"))
            return result.decode("ascii")
        except FileNotFoundError:
            return None

    def record_result(self, operation, state, directory_fd, allow_unknown=True):
        if self.read_result(operation) is not None:
            return
        code = state.get("ExitCode")
        result = "unknown"
        if (state.get("Status") == "exited" and state.get("OOMKilled") is False and state.get("Error") == "" and
                type(code) is int and 0 <= code < 124):
            result = "passed" if code == 0 else "failed"
        if allow_unknown or result != "unknown":
            durable_receipt(self.directory, "result-" + operation, result.encode("ascii"), directory_fd)

    def read_id(self):
        with os.fdopen(private(self.directory / "container.id"), "rb") as stream:
            identity = stream.read(65).decode("ascii")
        require(matches(HEX, identity))
        return identity

    def absent(self, identity):
        return not self.docker("container", "ls", "--all", "--no-trunc", "--filter",
                               "id=" + identity, "--format", "{{.ID}}").strip()

    def validate_image(self):
        metadata = unique_json(self.docker("image", "inspect", "--format", "{{json .Config.Volumes}}", self.policy["image"]))
        require(metadata in (None, {}))

    def check(self, run, seconds, directory_fd, operation=None):
        image, command = self.policy["image"], self.policy["command"]
        # The archive is unlinked and never exposed to the workload as a host path.
        with tempfile.TemporaryFile(dir=self.directory) as source:
            header = sys.stdin.buffer.readline(16)
            require(re.fullmatch(rb"[1-9][0-9]{0,7}\n", header) is not None)
            remaining = int(header)
            require(1024 <= remaining <= MAX_INPUT)
            while remaining:
                block = sys.stdin.buffer.read(min(remaining, 65536))
                require(block)
                remaining -= len(block)
                source.write(block)
            require(sys.stdin.buffer.read(7) == b"launch\n" and not sys.stdin.buffer.read(1))
            source.seek(0)
            require(matches(HEX, operation))
            prior = self.read_result(operation)
            if prior is not None:
                return prior
            nonce = uuid.uuid4().hex
            name = "orchestrix-win-" + nonce
            record = {"engine": self.policy["engineId"], "nonce": nonce, "run": run, "policy": self.digest,
                      "operation": operation}
            durable_receipt(self.directory, "attempt.json", json.dumps(record).encode("ascii"), directory_fd)

            args = ["container", "create", "--name", name, "--interactive", "--pull=never",
                    "--network=none", "--read-only", "--cap-drop=ALL", "--security-opt=no-new-privileges",
                    "--user=65532:65532", "--pids-limit=64", "--memory=512m", "--memory-swap=512m",
                    "--cpus=1", "--no-healthcheck", "--log-driver=none", "--ipc=none", "--ulimit=core=0",
                    "--restart=no", "--env=HOME=/workspace", "--env=TMPDIR=/workspace",
                    "--tmpfs=/workspace:rw,nosuid,nodev,size=64m,mode=0700,uid=65532,gid=65532",
                    "--workdir=/workspace", "--entrypoint=/usr/bin/timeout"]
            args += ["--label=" + LABEL + key + "=" + record[key] for key in ("nonce", "run", "policy", "operation")]
            try:
                identity = self.docker(*args, image, "--signal=KILL", f"{seconds}s", "/bin/sh", "-ec",
                                       BOOTSTRAP, "orchestrix-check", *command).strip().decode("ascii")
                require(matches(HEX, identity))
                inspection, = unique_json(self.docker("container", "inspect", identity))
                labels = inspection["Config"]["Labels"]
                require(inspection["Id"] == identity and inspection["Name"] == "/" + name and
                        inspection["State"]["Status"] == "created" and
                        all(labels.get(LABEL + key) == record[key] for key in ("nonce", "run", "policy", "operation")))
                durable_receipt(self.directory, "container.id", identity.encode("ascii"), directory_fd)
                self.validate_engine()
                durable_receipt(self.directory, "start.id", identity.encode("ascii"), directory_fd)
                # A detached or interrupted SSH/CLI connection cannot grant a replacement launch.
                # The guest timeout bounds the started workload independently of the Windows job.
                self.docker("container", "start", "--attach", "--interactive", identity, source=source,
                            timeout=seconds + 3, capture=False)
            except subprocess.SubprocessError:
                # SSH or Docker response loss may follow a successful exact execution.
                pass
            finally:
                self.validate_engine()
                self.reconcile(directory_fd)
            return self.read_result(operation) or "unknown"


def main():
    try:
        require(sys.platform == "linux" and os.getuid() != 0 and len(sys.argv) == 2)
        os.umask(0o077)

        def expired(*_):
            # Exit and let the next independent lock holder reconcile durable evidence.
            raise SystemExit(1)

        signal.signal(signal.SIGALRM, expired)
        signal.alarm(625)
        request = os.environ.get("SSH_ORIGINAL_COMMAND", "")
        match = re.fullmatch(rf"({HEX}) (probe|check ({NONCE}) ([1-9][0-9]{{0,2}}) ({HEX}))", request)
        require(match is not None)
        digest, operation, run, duration, check_id = match.groups()
        policy_file = Path(sys.argv[1])
        require(policy_file.is_absolute() and policy_file.resolve(strict=True) == policy_file)
        with os.fdopen(private(policy_file), "rb") as stream:
            data = stream.read(8193)
        require(len(data) <= 8192 and hashlib.sha256(data).hexdigest() == digest)
        policy = unique_json(data)
        require(policy.keys() == {"version", "stateDirectory", "engineId", "image", "command"} and
                type(policy["version"]) is int and policy["version"] == 1)
        require(matches(r"[A-Za-z0-9:_-]{8,128}", policy["engineId"]) and matches(IMAGE, policy["image"]))
        command = policy["command"]
        require(isinstance(command, list) and 1 <= len(command) <= 64 and
                all(isinstance(arg, str) and len(arg) <= 1024 and arg.isascii() and
                    not any(ord(c) < 32 or ord(c) == 127 for c in arg) for arg in command))
        require(matches(r"/(?:usr/(?:local/)?(?:bin|libexec)|bin)/[A-Za-z0-9_.-]+", command[0]))
        require(Path(command[0]).name not in (".", ".."))
        home = Path(policy["stateDirectory"])
        require(home.is_absolute() and home.resolve(strict=True) == home)
        socket = Path(f"/run/user/{os.getuid()}/docker.sock")
        info = socket.lstat()
        require(stat.S_ISSOCK(info.st_mode) and info.st_uid == os.getuid())
        guest = Guest(policy, digest, home, socket)
        directory_fd = private(home, os.O_DIRECTORY)
        try:
            # Lock the opened private directory itself so recovery never depends on a replaceable lock leaf.
            fcntl.flock(directory_fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            guest.validate_engine()
            guest.reconcile(directory_fd)
            require(not guest.docker("container", "ls", "--all", "--no-trunc", "--filter",
                                     "label=" + LABEL + "nonce", "--format", "{{.ID}}").strip())
            guest.validate_image()
            if operation == "probe":
                outcome = "ready"
            else:
                seconds = int(duration)
                require(2 <= seconds <= 600)
                signal.alarm(seconds + 20)
                outcome = guest.check(run, seconds, directory_fd, check_id)
        finally:
            os.close(directory_fd)
        print("orchestrix-check-v1 " + outcome)
        return 0
    except (Refused, OSError, ValueError, TypeError, AttributeError, KeyError, subprocess.SubprocessError):
        return 1


if __name__ == "__main__":
    sys.exit(main())
