"""Exercise the published CLI and real Npgsql transport between two designated Linux SSH hosts.

Both checkouts must contain the same committed revision. SSH forwards bind loopback only.
No personal credential, host trust setting or infrastructure provisioning is involved.
"""
import argparse
import contextlib
import hashlib
import json
import os
from pathlib import Path
import re
import select
import shlex
import socket
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[2]
SSH = ["ssh", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes", "-o", "ForwardAgent=no",
       "-o", "ConnectTimeout=10", "-o", "ServerAliveInterval=15", "-o", "ServerAliveCountMax=2"]
SCP = ["scp", "-q", "-3", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes", "-o", "ForwardAgent=no"]
PROJECTS = {"cli": "tools/OrchestrixCli", "pg": "tests/independent/persistence/V06Transport"}
LIBRARIES = {"cli": "OrchestrixCli.dll", "pg": "V06Transport.dll"}


def require(value, message):
    if not value:
        raise RuntimeError(message)


def verified(revision):
    head = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    require(head == revision and not subprocess.check_output(["git", "status", "--porcelain"], cwd=ROOT),
            "Source checkout does not match the clean required revision")


def serve(kind):
    sys.path[:0] = [str(ROOT / "tests/independent/engineering"), str(ROOT / "tests/independent/persistence")]
    from test_installed_runtime import InstalledEngineeringWorker
    from test_v06_transport_postgresql import PostgreSqlTransport
    suite = InstalledEngineeringWorker if kind == "cli" else PostgreSqlTransport
    suite.log_directory = "v06/cross-host-" + kind
    suite.setUpClass()
    case = suite()
    try:
        if kind == "cli":
            case.start_worker()
            port = case.web_port
            payload = dict(workspace=case.workspace, task=case.task, owner=case.jwt("owner"),
                           outsider=case.jwt("outsider"), trust=case.tls_cert.read_text(),
                           unrelated=case.wrong_ca.read_text())
        else:
            case.serve("server.pem")
            port = case.port
            payload = dict(password=case.password, trust=(case.root / "root.pem").read_text(),
                           unrelated=(case.root / "unrelated.pem").read_text())
        # The supervisor transfers this short-lived synthetic grant via SFTP. stdout contains only its path.
        grant = case.root / "remote-client-input.json"
        with grant.open("x") as output:
            json.dump(payload, output)
        grant.chmod(0o600)
        print(json.dumps({"port": port, "file": str(grant)}), flush=True)
        # EOF on supervisor failure or timeout also tears down the dedicated fixture.
        if select.select([sys.stdin], [], [], 90)[0]:
            sys.stdin.readline()
    finally:
        case.doCleanups()
        suite.doClassCleanups()
        require(suite.root is None, "Disposable fixture cleanup was incomplete")


def prepare(kind, directory):
    subprocess.run(["dotnet", "build", str(ROOT / PROJECTS[kind]), "--artifacts-path", str(directory / "build"),
                    "--disable-build-servers", "-m:1", "--nologo"], cwd=ROOT, check=True, stdout=subprocess.DEVNULL,
                   timeout=180)


def client(kind, port, directory):
    path = directory / "input.json"
    require(path.is_file() and not path.is_symlink() and path.stat().st_mode & 0o077 == 0, "Unsafe grant file")
    p = json.loads(path.read_bytes())
    path.unlink()
    dll, = (directory / "build/bin").rglob(LIBRARIES[kind])
    for name in ("trust", "unrelated"):
        (directory / name).write_text(p[name])
    def invoke(args, secret, expected):
        result = subprocess.run(["dotnet", str(dll), *args], input=secret + "\n", capture_output=True, text=True,
                                timeout=20)
        require(result.returncode == expected, f"{kind} probe expected exit {expected}, observed {result.returncode}")
        return result.stdout
    if kind == "pg":
        args = [str(port), "127.0.0.1", str(directory / "trust"), "tls13"]
        require(invoke(args, p["password"], 0).strip() == "TLSv1.3", "Server did not confirm TLS 1.3")
        invoke([*args[:2], str(directory / "unrelated"), "tls13"], p["password"], 5)
        invoke([str(port), "localhost", *args[2:]], p["password"], 5)
        invoke(args, "0" * 64, 4)
        checks = 4
    else:
        args = ["--loopback-ca", str(directory / "trust"), "--origin", f"https://127.0.0.1:{port}",
                "--workspace", p["workspace"], "--token-stdin", "--json", "task", "show", p["task"]]
        report = json.loads(invoke(args, p["owner"], 0))
        require(report["httpStatus"] == 200 and p["task"] in json.dumps(report["data"]), "Different task returned")
        invoke(args, p["outsider"], 5)
        args[1] = str(directory / "unrelated")
        require(int(json.loads(invoke(args, p["owner"], 2))["httpStatus"]) == 0, "TLS rejection expected")
        checks = 3
    print(json.dumps(dict(suite=kind, passed=checks, binarySha256=hashlib.sha256(dll.read_bytes()).hexdigest())))


def checked_port(value):
    port = int(value)
    require(1024 <= port <= 65535, "Unexpected port")
    return port


def remote_command(source, revision, *args):
    return ('set -eu; umask 077; base="$HOME/orchestrix-v06"; export DOTNET_ROOT="$base/dotnet" '
            'PATH="$base/dotnet:$base/node/bin:/usr/lib/postgresql/17/bin:$PATH" DOTNET_CLI_HOME="$base/cli-home" '
            'NUGET_PACKAGES="$base/cache/nuget" TMPDIR="$base/tmp" DOTNET_GENERATE_ASPNET_CERTIFICATE=false '
            'DOTNET_CLI_TELEMETRY_OPTOUT=1; cd ' + shlex.quote(source) + '; exec ' +
            shlex.join(["python3", "-I", "-B", "scripts/platform/v06-cross-host.py", "--revision", revision, *args]))


@contextlib.contextmanager
def master(host, control):
    options = [*SSH, "-S", str(control)]
    subprocess.run([*options, "-M", "-N", "-f", "-o", "ExitOnForwardFailure=yes", host], check=True, timeout=20)
    try:
        yield options
    finally:
        subprocess.run([*options, "-O", "exit", host], check=True, stdout=subprocess.DEVNULL, timeout=10)


def coordinate(args):
    require(args.server != args.client and all(re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9.-]*", h) for h in
            (args.server, args.client)), "Distinct designated SSH aliases are required")
    for source in (args.server_source, args.client_source):
        require(re.fullmatch(r"/[a-zA-Z0-9_./-]+", source) and ".." not in Path(source).parts, "Invalid source path")
    for kind in ("pg", "cli"):
        with tempfile.TemporaryDirectory(prefix="ox-tunnel-", dir="/tmp") as sockets:
            with master(args.server, Path(sockets) / "s") as server, master(args.client, Path(sockets) / "c") as client_ssh:
                target = subprocess.check_output([*client_ssh, args.client,
                    'umask 077; mktemp -d "$HOME/orchestrix-v06/tmp/cross-host-client.XXXXXXXX"'], text=True).strip()
                require(re.fullmatch(r"/[\w/-]+/cross-host-client\.[A-Za-z0-9]+", target), "Unexpected client directory")
                try:
                    subprocess.run([*client_ssh, args.client, remote_command(args.client_source, args.revision,
                        "prepare", kind, target)], check=True, timeout=240)
                    with subprocess.Popen([*server, args.server, remote_command(args.server_source, args.revision,
                            "serve", kind)], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True) as svc:
                        try:
                            require(select.select([svc.stdout], [], [], 240)[0], "Server fixture timed out")
                            ready = json.loads(svc.stdout.readline(8192))
                            require(re.fullmatch(r"/[\w./-]+/ox-pg-[\w-]+/remote-client-input.json", ready["file"]),
                                    "Unexpected server grant path")
                            remote_port = checked_port(ready["port"])
                            subprocess.run([*SCP, args.server + ":" + ready["file"], args.client + ":" + target + "/input.json"],
                                           check=True, timeout=30)
                            with socket.socket() as sock:
                                sock.bind(("127.0.0.1", 0))
                                bridge = sock.getsockname()[1]
                            subprocess.run([*server, "-O", "forward", "-L", f"127.0.0.1:{bridge}:127.0.0.1:{remote_port}",
                                            args.server], check=True, timeout=10)
                            forwarded = checked_port(subprocess.check_output([*client_ssh, "-O", "forward", "-R",
                                f"127.0.0.1:0:127.0.0.1:{bridge}", args.client], text=True, timeout=10))
                            subprocess.run([*client_ssh, args.client, remote_command(args.client_source, args.revision,
                                "client", kind, target, str(forwarded))], check=True, timeout=70)
                        finally:
                            svc.stdin.close()
                            require(svc.wait(timeout=100) == 0, "Server fixture or cleanup failed")
                finally:
                    # Only the unique mktemp directory allocated by this invocation is eligible.
                    subprocess.run([*client_ssh, args.client, shlex.join(["rm", "-r", "--", target])], check=True, timeout=30)


def main():
    os.umask(0o077)
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--revision", required=True)
    subs = parser.add_subparsers(dest="action", required=True)
    run = subs.add_parser("run")
    for name in ("server", "client", "server-source", "client-source"):
        run.add_argument("--" + name, required=True)
    for name in ("serve", "prepare", "client"):
        sub = subs.add_parser(name)
        sub.add_argument("kind", choices=tuple(PROJECTS))
        if name != "serve":
            sub.add_argument("directory", type=Path)
        if name == "client":
            sub.add_argument("port", type=checked_port)
    args = parser.parse_args()
    verified(args.revision)
    if args.action == "run":
        coordinate(args)
    elif args.action == "serve":
        serve(args.kind)
    elif args.action == "prepare":
        prepare(args.kind, args.directory)
    else:
        client(args.kind, args.port, args.directory)


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        # Unexpected fixture or protocol data must stay out of diagnostics.
        print("Cross-host verification failed (" + type(error).__name__ + ").", file=sys.stderr)
        sys.exit(1)
