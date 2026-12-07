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
import shutil
import ssl
import socket
import subprocess
import sys
import tempfile
import uuid

ROOT = Path(__file__).resolve().parents[2]
SSH = ["ssh", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes", "-o", "ForwardAgent=no",
       "-o", "ConnectTimeout=10", "-o", "ServerAliveInterval=15", "-o", "ServerAliveCountMax=2"]
SCP = ["scp", "-q", "-3", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes", "-o", "ForwardAgent=no"]
PROJECTS = {"cli": "tools/OrchestrixCli", "pg": "tests/independent/persistence/V06Transport"}
LIBRARIES = {"cli": "OrchestrixCli.dll", "pg": "V06Transport.dll"}


class VerificationFailure(Exception):
    """Only fixed labels and numeric status codes may enter this exception."""


def require(value, message):
    if not value:
        raise VerificationFailure(message)


def verified(revision):
    head = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    require(head == revision and not subprocess.check_output(["git", "status", "--porcelain"], cwd=ROOT),
            "Source checkout does not match the clean required revision")


def listener_transport(case):
    openssl = shutil.which("openssl")
    require(openssl, "OpenSSL is unavailable")
    address = f"127.0.0.1:{case.web_port}"
    request = f"GET /health/live HTTP/1.1\r\nHost: {address}\r\nConnection: close\r\n\r\n"

    def handshake(tls, anchor, groups=None, identity="127.0.0.1"):
        cmd = [openssl, "s_client", "-connect", address, tls, "-CAfile", str(anchor),
               "-verify_return_error", "-verify_ip", identity, "-brief", "-ign_eof", "-ignore_unexpected_eof"]
        if groups:
            cmd += ["-groups", groups]
        return subprocess.run(cmd, input=request, capture_output=True, text=True, timeout=10)

    allowed = handshake("-tls1_3", case.tls_cert, "X25519")
    def observed(result, group):
        return bool(re.search(r"(?:Negotiated TLS1\.3 group|Server Temp Key|Peer Temp Key): "
                              + re.escape(group) + r"\b", result.stderr))

    require(allowed.returncode == 0 and "HTTP/1.1 200" in allowed.stdout
            and "Verification: OK" in allowed.stderr and observed(allowed, "X25519"),
            f"Classical TLS 1.3 failed (exit {allowed.returncode}, HTTP {bool(allowed.stdout)}, "
            f"verified {'Verification: OK' in allowed.stderr}, group {observed(allowed, 'X25519')})")
    for result in (handshake("-tls1_2", case.tls_cert), handshake("-tls1_3", case.wrong_ca),
                   handshake("-tls1_3", case.tls_cert, identity="127.0.0.2")):
        require(result.returncode != 0 and "HTTP/1.1 200" not in result.stdout,
                "Listener accepted a downgraded, untrusted or wrong-name session")
    listed = subprocess.run([openssl, "list", "-tls1_3", "-tls-groups"],
                            capture_output=True, text=True, timeout=5)
    hybrid = "client-unavailable"
    if listed.returncode == 0 and "X25519MLKEM768" in listed.stdout.split():
        # OpenSSL uses a colon-delimited line in some supported builds.
        hybrid = "peer-unavailable"
    elif listed.returncode == 0 and "X25519MLKEM768" in listed.stdout.strip().split(":"):
        hybrid = "peer-unavailable"
    if hybrid == "peer-unavailable":
        result = handshake("-tls1_3", case.tls_cert, "X25519MLKEM768")
        if result.returncode == 0:
            require("HTTP/1.1 200" in result.stdout and "Verification: OK" in result.stderr and
                    observed(result, "X25519MLKEM768"),
                    "Hybrid-only offer lacks verified negotiation evidence")
            hybrid = "X25519MLKEM768"
        else:
            require("HTTP/1.1 200" not in result.stdout, "Failed hybrid session returned application data")
    return {"classicalTls13": True, "tls12Denied": True, "wrongCaDenied": True,
            "wrongHostnameDenied": True, "hybrid": hybrid}


def serve(kind, prove_tls=False):
    sys.path[:0] = [str(ROOT / "tests/independent/engineering"), str(ROOT / "tests/independent/persistence")]
    from test_installed_runtime import InstalledEngineeringWorker, ISSUER, RESOURCE
    from test_v06_governance_postgresql import GovernanceRetention
    from test_v06_transport_postgresql import PostgreSqlTransport
    class ManagementWorkspace(InstalledEngineeringWorker):
        @classmethod
        def prepare_databases(cls):
            # Bootstrap a fresh workspace using the actual V06 migration and service entry points.
            # The separate engineering pilot retains its own task seed and migration acceptance.
            GovernanceRetention.prepare_databases.__func__(cls)
            cls.workspace, cls.source, cls.owner, outsider = (str(uuid.uuid4()) for _ in range(4))
            cls.tls_cert, cls.tls_key, cls.wrong_ca = (cls.root / n for n in ("tls.pem", "tls.key", "other.pem"))
            for name, cert, key in (("peer", cls.tls_cert, cls.tls_key), ("other", cls.wrong_ca, cls.root / "other.key")):
                cls.openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1", "-subj", "/CN=" + name,
                            "-addext", "subjectAltName=IP:127.0.0.1", "-keyout", str(key), "-out", str(cert))
                key.chmod(0o600)
            cls.signer = cls.root / "issuer.key"
            cls.openssl("genpkey", "-algorithm", "RSA", "-pkeyopt", "rsa_keygen_bits:2048", "-out", str(cls.signer))
            public = cls.openssl("pkey", "-pubout", "-in", str(cls.signer)).decode()
            identity = dict(Resource=RESOURCE, MaximumLifetimeSeconds=600, Transport="Classical", Signature="Classical",
                Issuers=[dict(Issuer=ISSUER, Keys=[dict(Id="local", PublicKeyPem=public)], Provider="auth0", Clients=["fixture-cli"])],
                Links=[dict(Issuer=ISSUER, Subject=label, PrincipalId=principal, Kind="User")
                       for label, principal in (("owner", cls.owner), ("outsider", outsider))])
            (cls.root / "identity.json").write_text(json.dumps(identity))
            for name in ("state", "outputs"):
                (cls.root / name).mkdir(mode=0o700)
            cls.git_env = {"HOME": str(cls.root), "PATH": os.defpath, "GIT_CONFIG_NOSYSTEM": "1", "GIT_CONFIG_GLOBAL": os.devnull}
            cls.git("init", "--bare", "--template=", "-q", str(cls.root / "source.git"))
            catalog = json.loads((ROOT / "deploy/engineering/catalog.example.json").read_text())
            catalog.update(workspace=cls.workspace, connection=cls.source, gitExecutable=shutil.which("git"),
                           bareRepository=str(cls.root / "source.git"), outputDirectory=str(cls.root / "outputs"))
            (cls.root / "engineering.json").write_text(json.dumps(catalog))
            cls.tls = ssl.create_default_context(cafile=str(cls.tls_cert))
            cls.worker = None
            with socket.socket() as sock:
                sock.bind(("127.0.0.1", 0))
                cls.web_port = sock.getsockname()[1]
            cls.command("dotnet", "publish", str(ROOT / "src/Orchestrix.Worker"), "--no-self-contained",
                        "--disable-build-servers", "-m:1", "-o", str(cls.root / "worker"))

        operation = classmethod(GovernanceRetention.operation.__func__)

    suite = ManagementWorkspace if kind == "cli" else PostgreSqlTransport
    suite.log_directory = "v06/cross-host-" + kind
    suite.setUpClass()
    case = suite()
    try:
        if kind == "cli":
            settings = {"ORCHESTRIX_MANAGEMENT_BOOTSTRAP_WORKSPACE": case.workspace,
                        "ORCHESTRIX_MANAGEMENT_BOOTSTRAP_ADMIN": case.owner}
            if prove_tls:
                settings["ORCHESTRIX_MANAGEMENT_MIN_TLS"] = "1.3"
            case.start_worker(engineering_env=settings)
            proof = listener_transport(case) if prove_tls else None
            def status(path):
                return case.api("GET", path, subject=None)[0]
            before = status("/health/ready")
            membership = case.api("GET", f"/api/v1/workspaces/{case.workspace}/membership")[0]
            require(before == 200 and membership == 200, f"Bootstrapped API unavailable (ready {before}, member {membership})")
            print("Configured readiness and authenticated membership returned 200.", file=sys.stderr, flush=True)
            case.stop_database()
            try:
                live = status("/health/live")
                print(f"PostgreSQL stopped; HTTPS liveness returned {live}.", file=sys.stderr, flush=True)
                down = status("/health/ready")
                require(live == 200 and down == 503, f"Database outage checks returned live {live}, ready {down}")
            finally:
                case.start()
            after = status("/health/ready")
            require(after == 200, f"Readiness after database restart was {after}")
            print("Verified management readiness 200, database stopped, liveness 200 and readiness 503, restarted readiness 200.",
                  file=sys.stderr, flush=True)
            port = case.web_port
            payload = dict(workspace=case.workspace, owner=case.jwt("owner"),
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
        print(json.dumps({"port": port, "file": str(grant), "listener": proof if kind == "cli" else None}), flush=True)
        # EOF on supervisor failure or timeout also tears down the dedicated fixture.
        if select.select([sys.stdin], [], [], 90)[0]:
            sys.stdin.readline()
    finally:
        stopped = case.doCleanups()
        suite.doClassCleanups()
        require(stopped and not suite.tearDown_exceptions and suite.root is None, "Disposable fixture cleanup was incomplete")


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
                "--workspace", p["workspace"], "--token-stdin", "--json", "workspace", p["workspace"]]
        report = json.loads(invoke(args, p["owner"], 0))
        require(report["httpStatus"] == 200 and p["workspace"] in json.dumps(report["data"]), "Different workspace returned")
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
    evidence = []
    for kind in (("pg", "cli") if args.suite == "all" else (args.suite,)):
        with tempfile.TemporaryDirectory(prefix="ox-tunnel-", dir="/tmp") as sockets:
            with master(args.server, Path(sockets) / "s") as server, master(args.client, Path(sockets) / "c") as client_ssh:
                target = subprocess.check_output([*client_ssh, args.client,
                    'umask 077; mktemp -d "$HOME/orchestrix-v06/tmp/cross-host-client.XXXXXXXX"'], text=True).strip()
                require(re.fullmatch(r"/[\w/-]+/cross-host-client\.[A-Za-z0-9]+", target), "Unexpected client directory")
                try:
                    subprocess.run([*client_ssh, args.client, remote_command(args.client_source, args.revision,
                        "prepare", kind, target)], check=True, timeout=240)
                    probe = ["--prove-tls"] if kind == "cli" and args.prove_tls else []
                    with subprocess.Popen([*server, args.server, remote_command(args.server_source, args.revision,
                            "serve", kind, *probe)], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True) as svc:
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
                            # Management validates its complete HTTPS authority, including the listener port.
                            # Preserve that authority over the two SSH hops.
                            if kind == "cli":
                                forwarded = remote_port
                                subprocess.run([*client_ssh, "-O", "forward", "-R",
                                    f"127.0.0.1:{forwarded}:127.0.0.1:{bridge}", args.client], check=True, timeout=10)
                            else:
                                forwarded = checked_port(subprocess.check_output([*client_ssh, "-O", "forward", "-R",
                                    f"127.0.0.1:0:127.0.0.1:{bridge}", args.client], text=True, timeout=10))
                            report = json.loads(subprocess.check_output([*client_ssh, args.client, remote_command(
                                args.client_source, args.revision, "client", kind, target, str(forwarded))], timeout=70))
                            require(report.get("suite") == kind and report.get("passed") == (4 if kind == "pg" else 3)
                                and re.fullmatch(r"[0-9a-f]{64}", report.get("binarySha256", "")), "Missing client evidence")
                            if probe:
                                listener = ready.get("listener")
                                require(isinstance(listener, dict) and listener.get("classicalTls13") is True
                                        and listener.get("tls12Denied") is True and listener.get("wrongCaDenied") is True
                                        and listener.get("wrongHostnameDenied") is True
                                        and listener.get("hybrid") in ("client-unavailable", "peer-unavailable", "X25519MLKEM768"),
                                        "Missing authenticated listener evidence")
                                report["listener"] = listener
                            evidence.append(report)
                        finally:
                            svc.stdin.close()
                            require(svc.wait(timeout=100) == 0, "Server fixture or cleanup failed")
                finally:
                    # Only the unique mktemp directory allocated by this invocation is eligible.
                    subprocess.run([*client_ssh, args.client, shlex.join(["rm", "-r", "--", target])], check=True, timeout=30)

    report = {"revision": args.revision, "results": evidence}
    if args.report is not None:
        with args.report.open("x", encoding="utf-8") as retained:
            json.dump(report, retained, sort_keys=True)
            retained.write("\n")
            retained.flush()
            os.fsync(retained.fileno())
    print(json.dumps(report, sort_keys=True), flush=True)


def main():
    os.umask(0o077)
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--revision", required=True)
    subs = parser.add_subparsers(dest="action", required=True)
    run = subs.add_parser("run")
    run.add_argument("--suite", choices=("all", "pg", "cli"), default="all")
    run.add_argument("--prove-tls", action="store_true", help="prove the actual management listener handshake")
    run.add_argument("--report", type=Path, help="create an explicit client evidence file after remote cleanup")
    for name in ("server", "client", "server-source", "client-source"):
        run.add_argument("--" + name, required=True)
    for name in ("serve", "prepare", "client"):
        sub = subs.add_parser(name)
        sub.add_argument("kind", choices=tuple(PROJECTS))
        if name == "serve":
            sub.add_argument("--prove-tls", action="store_true")
        if name != "serve":
            sub.add_argument("directory", type=Path)
        if name == "client":
            sub.add_argument("port", type=checked_port)
    args = parser.parse_args()
    verified(args.revision)
    if args.action == "run":
        coordinate(args)
    elif args.action == "serve":
        serve(args.kind, args.prove_tls)
    elif args.action == "prepare":
        prepare(args.kind, args.directory)
    else:
        client(args.kind, args.port, args.directory)


if __name__ == "__main__":
    try:
        main()
    except VerificationFailure as error:
        print("Cross-host verification failed: " + str(error), file=sys.stderr)
        sys.exit(1)
    except Exception as error:
        # Unexpected fixture or protocol data must stay out of diagnostics.
        print("Cross-host verification failed (" + type(error).__name__ + ").", file=sys.stderr)
        sys.exit(1)
