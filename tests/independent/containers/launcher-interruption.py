"""Run only against the designated empty rootless Docker fixture; never pull a new image."""
import argparse
import os
from pathlib import Path
import shutil
import signal
import subprocess
import sys
import tempfile
import time

ROOT = Path(__file__).resolve().parents[3]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--socket", type=Path, required=True)
parser.add_argument("--config", type=Path, required=True)
parser.add_argument("--image", required=True)
args = parser.parse_args()
docker_path = Path(shutil.which("docker")).resolve()
dotnet = Path(shutil.which("dotnet")).resolve()


def docker(*args_):
    return subprocess.check_output([docker_path, "--config", args.config, "--host", "unix://" + str(args.socket),
                                    *args_], text=True).strip()


if "name=rootless" not in docker("info", "--format", "{{range .SecurityOptions}}{{println .}}{{end}}").splitlines():
    raise RuntimeError("requires the designated rootless fixture")
if docker("ps", "-aq"):
    raise RuntimeError("requires an unused designated daemon")
engine_id = docker("info", "--format", "{{.ID}}")
project = ROOT / "tests/independent/containers/interruption/Interruption.csproj"
subprocess.run([dotnet, "build", project, "-m:1", "--disable-build-servers"], check=True)
dll = project.parent / "bin/Debug/net10.0/Interruption.dll"
with tempfile.TemporaryDirectory(prefix="ox-interrupt-") as root:
    directory = Path(root).resolve()
    command = [sys.executable, "-I", "-B", ROOT / "scripts/recover-container-launcher.py",
               "--tmpdir", directory, "--docker", docker_path, "--socket", args.socket,
               "--config", args.config, "--daemon-id", engine_id]
    def recover(expected):
        if subprocess.run(command, check=False).returncode != expected:
            raise RuntimeError("unexpected launcher recovery result")

    with subprocess.Popen([dotnet, dll, docker_path, args.socket, args.config, args.image],
                          env={**os.environ, "TMPDIR": str(directory)}, start_new_session=True) as launcher:
        try:
            deadline = time.monotonic() + 20
            while launcher.poll() is None and time.monotonic() < deadline:
                ids = list(directory.glob("orchestrix-build-*/container.id"))
                if len(ids) == 1 and len(ids[0].read_text().strip()) == 64:
                    identity = ids[0].read_text().strip()
                    if docker("inspect", "--format", "{{.State.Running}}", identity) == "true":
                        break
                time.sleep(0.1)
            else:
                raise RuntimeError("launcher did not start the acknowledged container")
            recover(1)
            if docker("inspect", "--format", "{{.State.Running}}", identity) != "true":
                raise RuntimeError("active workload lost its container")
        finally:
            if launcher.poll() is None:
                os.killpg(launcher.pid, signal.SIGKILL)
                launcher.wait(timeout=10)
        if launcher.returncode != -signal.SIGKILL:
            raise RuntimeError("launcher was not forcibly interrupted")
    recover(0)
    if docker("ps", "-aq") or list(directory.glob("orchestrix-build-*")):
        raise RuntimeError("interruption left a daemon object or private launcher receipt")
    recover(0)
    uncertain = directory / "orchestrix-build-synthetic"
    uncertain.mkdir(mode=0o700)
    (uncertain / "launcher.lock").touch(mode=0o600)
    recover(1)
    if not uncertain.exists():
        raise RuntimeError("unacknowledged intent lost")
print("Container interruption: 1 passed, 0 failed, 0 skipped.")
