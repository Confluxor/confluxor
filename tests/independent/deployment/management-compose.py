"""Rehearse the private management profile on an already approved rootless Docker host."""
import argparse
from contextlib import ExitStack
import io
import os
from pathlib import Path
import re
import secrets
import shutil
import subprocess
import sys
import tarfile
import tempfile
import uuid


ROOT = Path(__file__).resolve().parents[3]
DEPLOY = ROOT / "deploy/management"


def command(args, **kwargs):
    return subprocess.run(args, check=True, **kwargs)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base", required=True, help="approved native Microsoft ASP.NET 10 runtime image digest")
    args = parser.parse_args()
    if not re.fullmatch(r"mcr\.microsoft\.com/dotnet/aspnet@sha256:[0-9a-f]{64}", args.base):
        raise ValueError("supply the approved manifest digest")
    if not os.environ.get("DOCKER_HOST", "").startswith("unix://") or sys.platform != "linux" or os.getuid() == 0:
        raise ValueError("requires designated non-root Linux socket")
    def docker(*args_, **kwargs):
        return command(["docker", *args_], **kwargs)
    def out(*args_):
        return docker(*args_, text=True, stdout=subprocess.PIPE).stdout.strip()
    if "name=rootless" not in out("info", "--format", "{{range .SecurityOptions}}{{println .}}{{end}}").splitlines():
        raise ValueError("requires the designated rootless engine")
    if out("ps", "-aq"):
        raise RuntimeError("dedicated container environment busy")
    with tempfile.TemporaryDirectory(prefix="ox-compose-") as folder, ExitStack() as cleanup:
        work = Path(folder)
        project = "oxv06-" + uuid.uuid4().hex
        tag = "confluxor-v06-management:" + project
        state, grants = project + "-state", project + "-grants"
        for name in (state, grants):
            if name in out("volume", "ls", "--format", "{{.Name}}").splitlines():
                raise RuntimeError("volume name collision")
            docker("volume", "create", "--label", "confluxor.fixture=" + project, name,
                   stdout=subprocess.DEVNULL)
            cleanup.callback(docker, "volume", "rm", name, stdout=subprocess.DEVNULL)
        stage = work / "publish"
        command(["dotnet", "publish", ROOT / "src/Confluxor.Worker/Confluxor.Worker.csproj", "-c", "Release",
                 "--no-self-contained", "--disable-build-servers", "-m:1", "-o", stage])
        for document in ("LICENSE", "LICENSE-BASE.txt", "NOTICE", "COPYRIGHT", "THIRD-PARTY-NOTICES.md"):
            source = ROOT / (f"docs/legal/{document}" if document in ("LICENSE-BASE.txt", "COPYRIGHT") else document)
            shutil.copyfile(source, stage / document)
        docker("pull", args.base)
        docker("run", "--rm", "--network=none", "--read-only", "--cap-drop=ALL",
               "--security-opt=no-new-privileges", "--entrypoint=/bin/sh", args.base, "-ec",
               'for f in /usr/share/dotnet/LICENSE.txt /usr/share/dotnet/ThirdPartyNotices.txt; do '
               'test -s "$f" && sha256sum "$f" || exit 1; done; '
               'dpkg-query -W > /dev/null && dpkg-query -W | sha256sum')
        arch = out("info", "--format", "{{.Architecture}}")
        if out("image", "inspect", "--format", "{{.Architecture}}", args.base) != {"aarch64": "arm64", "x86_64": "amd64"}[arch]:
            raise RuntimeError("native image architecture required")
        docker("build", "--network=none", "--build-arg", "ASPNET_BASE=" + args.base, "-f",
               DEPLOY / "Containerfile", "-t", tag, stage)
        cleanup.callback(docker, "image", "rm", tag, stdout=subprocess.DEVNULL)
        # The private staging umask must not make public binaries unreadable to APP_UID.
        docker("run", "--rm", "--network=none", "--read-only", "--cap-drop=ALL", "--entrypoint=/bin/sh", tag,
               "-ec", 'test "$(id -u)" = "$APP_UID"; test -r Confluxor.Worker.runtimeconfig.json; '
               'test -r Confluxor.Worker.deps.json; test -r Confluxor.Worker.dll; test ! -w /app')
        image_id = out("image", "inspect", "--format", "{{.Id}}", tag)
        cert, key = work / "management.pem", work / "management-key.pem"
        command(["openssl", "req", "-x509", "-newkey", "rsa:3072", "-nodes", "-days", "1",
                 "-subj", "/CN=fixture", "-addext", "subjectAltName=IP:127.0.0.1", "-out", cert,
                 "-keyout", key], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        frames = (secrets.token_hex(32) + "\n" + secrets.token_hex(32) + "\n").encode()
        payload = io.BytesIO()
        with tarfile.open(mode="w", fileobj=payload) as tar:
            for name, data in (("management.pem", cert.read_bytes()), ("ca.pem", cert.read_bytes()),
                               ("management-key.pem", key.read_bytes()), ("management.frames", frames)):
                info = tarfile.TarInfo(name)
                info.mode, info.size = 0o600, len(data)
                tar.addfile(info, io.BytesIO(data))
        # UID 0 here is mapped to the disposable unprivileged host account.
        # No host directory, daemon socket or administrator privilege is mounted.
        docker("run", "--rm", "-i", "--network=none", "--read-only", "--user=0:0", "--cap-drop=ALL",
               "--cap-add=CHOWN", "--security-opt=no-new-privileges", "-v", state + ":/state",
               "-v", grants + ":/secrets", "--entrypoint=/bin/sh", args.base, "-ec",
               'umask 077; tar -xf - --no-same-owner -C /secrets; chmod 700 /secrets /state; '
               'chown -R "$APP_UID:$APP_UID" /secrets /state', input=payload.getvalue())
        environment = {**os.environ, "CONFLUXOR_MANAGEMENT_IMAGE": tag,
                       "CONFLUXOR_MANAGEMENT_STATE_VOLUME": state, "CONFLUXOR_MANAGEMENT_CREDENTIAL_VOLUME": grants}
        def compose(*args_):
            return subprocess.run(["docker", "compose", "-f", DEPLOY / "compose.yaml", "-p", project,
                                   "--profile", "management", *args_], env=environment, check=True,
                                  stdout=subprocess.PIPE, text=True).stdout.strip()
        compose("config", "--quiet")
        cleanup.callback(compose, "down", "--timeout", "25")
        compose("up", "-d", "--wait", "--wait-timeout", "60")
        cid = compose("ps", "-q", "management")
        if not re.fullmatch("[0-9a-f]{64}", cid):
            raise RuntimeError("expected exact service container ID")
        if out("inspect", "--format", "{{.Image}} {{.HostConfig.NetworkMode}} {{.HostConfig.ReadonlyRootfs}}", cid) != image_id + " none true":
            raise RuntimeError("runtime differs from expected image or isolation")
        docker("exec", cid, "dotnet", "/app/Confluxor.Worker.dll", "ready")
        denied = subprocess.run(["docker", "exec", "--env", "CONFLUXOR_MANAGEMENT_PROBE_CA_PEM=/missing.pem", cid,
                                 "dotnet", "/app/Confluxor.Worker.dll", "ready"])
        if denied.returncode != 1:
            raise RuntimeError("missing trust anchor accepted")
        compose("stop", "--timeout", "25", "management")
        compose("up", "-d", "--wait", "--wait-timeout", "60")
        docker("exec", cid, "dotnet", "/app/Confluxor.Worker.dll", "ready")
        print("Verified management image " + image_id)
    print("Management Compose: 1 passed, 0 failed, 0 skipped.")


if __name__ == "__main__":
    main()
