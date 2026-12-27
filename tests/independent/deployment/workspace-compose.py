"""Exercise the shipped private workspace and ingress overlays in an empty rootless daemon."""
import argparse
from contextlib import ExitStack
import base64
import hashlib
import io
import json
import os
from pathlib import Path
import re
import secrets
import shutil
import subprocess
import sys
import tarfile
import tempfile
import time
import uuid

ROOT = Path(__file__).resolve().parents[3]
DEPLOY = ROOT / "deploy/management"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base", required=True)
    parser.add_argument("--postgres", required=True)
    parser.add_argument("--ingress", required=True)
    args = parser.parse_args()
    images = [(args.base, "mcr.microsoft.com/dotnet/aspnet"), (args.postgres, "postgres"),
              (args.ingress, "nginx/nginx-unprivileged")]
    if any(not re.fullmatch(re.escape(name) + r"@sha256:[0-9a-f]{64}", ref) for ref, name in images):
        raise RuntimeError("Approved digest-pinned native images are required.")
    if os.getuid() == 0 or not os.environ.get("DOCKER_HOST", "").startswith("unix://"):
        raise RuntimeError("A designated non-root Docker socket is required.")

    def docker(*argv, **options):
        return subprocess.run(["docker", *argv], check=True, **options)

    def out(*argv):
        return docker(*argv, text=True, stdout=subprocess.PIPE).stdout.strip()

    if "name=rootless" not in out("info", "--format", "{{range .SecurityOptions}}{{println .}}{{end}}").splitlines():
        raise RuntimeError("The designated daemon must be rootless.")
    if out("ps", "-aq"):
        raise RuntimeError("The designated daemon must be empty.")
    arch = {"aarch64": "arm64", "x86_64": "amd64"}[out("info", "--format", "{{.Architecture}}")]
    for ref, _ in images:
        docker("pull", ref, stdout=subprocess.DEVNULL)
        if out("image", "inspect", "--format", "{{.Architecture}}", ref) != arch:
            raise RuntimeError("The fixture requires native artifacts.")

    with tempfile.TemporaryDirectory(prefix="v06-workspace-") as tmp, ExitStack() as cleanup:
        work = Path(tmp).resolve()
        name = "v06-ws-" + uuid.uuid4().hex
        pg = name + "-postgres"
        image = "confluxor-v06-management:" + name
        docker("network", "create", "--internal", name, stdout=subprocess.DEVNULL)
        cleanup.callback(docker, "network", "rm", name, stdout=subprocess.DEVNULL)

        def staged(label, files, uid):
            volume = name + "-" + label
            docker("volume", "create", "--label", "confluxor.fixture=" + name, volume, stdout=subprocess.DEVNULL)
            cleanup.callback(docker, "volume", "rm", volume, stdout=subprocess.DEVNULL)
            payload = io.BytesIO()
            with tarfile.open(fileobj=payload, mode="w") as archive:
                for filename, data in files.items():
                    item = tarfile.TarInfo(filename)
                    item.size, item.mode = len(data), 0o600
                    archive.addfile(item, io.BytesIO(data))
            docker("run", "--rm", "-i", "--network=none", "--read-only", "--user=0:0",
                   "--cap-drop=ALL", "--cap-add=CHOWN", "--security-opt=no-new-privileges",
                   "-v", volume + ":/stage", "--entrypoint=/bin/sh", args.base, "-ec",
                   'tar -xf - --no-same-owner -C /stage; chmod 700 /stage; chown -R "$1:$1" /stage',
                   "stage", uid, input=payload.getvalue())
            return volume

        def openssl(*argv, **options):
            return subprocess.run(["openssl", *argv], check=True, stderr=subprocess.DEVNULL, **options)

        def certificate(label, san):
            cert, key = work / (label + ".pem"), work / (label + ".key")
            openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1", "-subj",
                    "/CN=" + label, "-addext", "subjectAltName=" + san, "-out", cert, "-keyout", key)
            return cert.read_bytes(), key.read_bytes()

        worker_cert, worker_key = certificate("worker", "IP:127.0.0.1,DNS:service.orchestrix.internal")
        ingress_cert, ingress_key = certificate("ingress", "DNS:management.workspace.internal")
        postgres_cert, postgres_key = certificate("postgres", "DNS:postgres.workspace.internal")
        openssl("genpkey", "-algorithm", "RSA", "-pkeyopt", "rsa_keygen_bits:2048", "-out", work / "issuer.key")
        issuer_key = openssl("pkey", "-in", work / "issuer.key", "-pubout", stdout=subprocess.PIPE).stdout.decode()
        workspace, owner, outsider = [str(uuid.uuid4()) for _ in range(3)]
        issuer, resource = "https://workspace-fixture.invalid/", "workspace-fixture"
        policy = json.dumps({
            "Resource": resource, "MaximumLifetimeSeconds": 300, "Transport": "Classical", "Signature": "Classical",
            "Issuers": [{"Issuer": issuer, "Provider": "auth0", "Clients": ["fixture-cli"],
                         "Keys": [{"Id": "fixture", "PublicKeyPem": issuer_key}]}],
            "Links": [{"Issuer": issuer, "Subject": subject, "PrincipalId": principal, "Kind": "User"}
                      for subject, principal in [("owner", owner), ("outsider", outsider)]],
        }).encode()

        def token(subject):
            now = int(time.time())
            def encode(data):
                return base64.urlsafe_b64encode(data).rstrip(b"=")
            payload = {"iss": issuer, "aud": resource, "sub": subject, "client_id": "fixture-cli",
                       "scope": "workspace:read", "iat": now, "exp": now + 120}
            signing = encode(b'{"alg":"RS256","typ":"at+jwt","kid":"fixture"}') + b"." + encode(json.dumps(payload).encode())
            signature = openssl("dgst", "-sha256", "-sign", work / "issuer.key",
                                input=signing, stdout=subprocess.PIPE).stdout
            return signing + b"." + encode(signature) + b"\n"

        worker_uid = out("run", "--rm", "--network=none", "--entrypoint=/bin/sh", args.base, "-c", 'printf %s "$APP_UID"')
        postgres_uid = out("run", "--rm", "--network=none", "--entrypoint=id", args.postgres, "-u", "postgres")
        bootstrap, migrator, runtime = [secrets.token_hex(32) for _ in range(3)]
        pg_config = staged("pg-config", {"server.pem": postgres_cert, "server.key": postgres_key,
            "bootstrap": bootstrap.encode(),
            "pg_hba.conf": b"local all postgres trust\nhostssl all all all scram-sha-256\n"}, postgres_uid)
        policy_volume = staged("policy", {"identity.json": policy, "postgres-ca.pem": postgres_cert}, worker_uid)
        db_runtime = staged("runtime", {"production-runtime": runtime.encode()}, worker_uid)
        credentials = staged("management", {"management.pem": worker_cert, "management-key.pem": worker_key,
            "ca.pem": worker_cert, "management.frames": (secrets.token_hex(32)+"\n"+secrets.token_hex(32)+"\n").encode()}, worker_uid)
        state = staged("state", {}, worker_uid)
        def ingress_volume(label, ca):
            return staged(label, {"listener.pem": ingress_cert, "listener-key.pem": ingress_key, "backend-ca.pem": ca,
                "nginx.conf": (DEPLOY / "private-ingress.conf").read_bytes()}, "101")
        ingress_tls, bad_ingress_tls = ingress_volume("ingress", worker_cert), ingress_volume("wrong-backend", postgres_cert)

        docker("run", "-d", "--name", pg, "--network", name, "--network-alias", "postgres.workspace.internal",
               "-v", pg_config + ":/fixture:ro", "-e", "POSTGRES_PASSWORD_FILE=/fixture/bootstrap", args.postgres,
               "-c", "ssl=on", "-c", "ssl_cert_file=/fixture/server.pem", "-c", "ssl_key_file=/fixture/server.key",
               "-c", "hba_file=/fixture/pg_hba.conf", stdout=subprocess.DEVNULL)
        cleanup.callback(docker, "rm", "-fv", pg, stdout=subprocess.DEVNULL)

        def wait_database():
            for _ in range(60):
                result = subprocess.run(["docker", "exec", pg, "pg_isready", "-q", "-h", "postgres.workspace.internal", "-U", "postgres"],
                                        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
                if result.returncode == 0:
                    return
                time.sleep(.5)
            raise RuntimeError("The isolated PostgreSQL instance did not become ready.")
        def sql(database, statement):
            docker("exec", "-i", pg, "psql", "-Xqw", "-U", "postgres", "-d", database, "-v", "ON_ERROR_STOP=1",
                   input=statement.encode(), stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
        wait_database()
        sql("postgres", f"""
CREATE ROLE orchestrix_owner NOLOGIN NOINHERIT;
CREATE ROLE orchestrix_migrator LOGIN NOINHERIT CONNECTION LIMIT 3 PASSWORD '{migrator}';
CREATE ROLE orchestrix_app LOGIN NOINHERIT CONNECTION LIMIT 20 PASSWORD '{runtime}';
GRANT orchestrix_owner TO orchestrix_migrator WITH INHERIT FALSE, SET TRUE;
CREATE DATABASE orchestrix OWNER orchestrix_owner;
SET ROLE orchestrix_owner;
REVOKE ALL ON DATABASE orchestrix FROM PUBLIC;
GRANT CONNECT ON DATABASE orchestrix TO orchestrix_migrator, orchestrix_app;
""")
        sql("orchestrix", "SET ROLE orchestrix_owner; REVOKE ALL ON SCHEMA public FROM PUBLIC;")

        def publish(project, dest):
            subprocess.run(["dotnet", "publish", project, "-c", "Release", "--no-self-contained",
                            "--disable-build-servers", "-m:1", "-o", dest], check=True)
        worker_dist, client_dist = work / "worker", work / "client"
        publish(ROOT / "src/Confluxor.Worker/Confluxor.Worker.csproj", worker_dist)
        publish(ROOT / "tests/independent/deployment/WorkspaceCompose/WorkspaceCompose.csproj", client_dist)
        for doc in ("LICENSE", "LICENSE-BASE.txt", "NOTICE", "COPYRIGHT", "THIRD-PARTY-NOTICES.md"):
            source = ROOT / (f"docs/legal/{doc}" if doc in ("LICENSE-BASE.txt", "COPYRIGHT") else doc)
            shutil.copyfile(source, worker_dist / doc)
        docker("build", "--network=none", "--build-arg", "ASPNET_BASE=" + args.base, "-f",
               DEPLOY / "Containerfile", "-t", image, worker_dist)
        cleanup.callback(docker, "image", "rm", image, stdout=subprocess.DEVNULL)
        client = staged("client", {**{f.name: f.read_bytes() for f in client_dist.iterdir() if f.is_file()},
                        "postgres.pem": postgres_cert, "ingress.pem": ingress_cert}, worker_uid)
        def probe(*arguments, data=b""):
            docker("run", "--rm", "-i", "--network", name, "--read-only", "--user", worker_uid + ":" + worker_uid, "--cap-drop=ALL",
                   "--security-opt=no-new-privileges", "-v", client + ":/fixture:ro", "--entrypoint=dotnet",
                   args.base, "/fixture/WorkspaceCompose.dll", *arguments, input=data)
        probe("migrate", data=(migrator + "\n").encode())
        env = {**os.environ, "CONFLUXOR_MANAGEMENT_IMAGE": image, "CONFLUXOR_MANAGEMENT_STATE_VOLUME": state,
               "CONFLUXOR_MANAGEMENT_CREDENTIAL_VOLUME": credentials, "CONFLUXOR_PRIVATE_NETWORK": name,
               "CONFLUXOR_POSTGRES_TLS_NAME": "postgres.workspace.internal", "CONFLUXOR_POSTGRES_TRANSPORT_POLICY": "tls13",
               "CONFLUXOR_POLICY_VOLUME": policy_volume, "CONFLUXOR_DB_RUNTIME_VOLUME": db_runtime,
               "CONFLUXOR_PRIVATE_INGRESS_IMAGE": args.ingress, "CONFLUXOR_PRIVATE_INGRESS_TLS_VOLUME": ingress_tls}
        bootstrap_overlay = work / "bootstrap.yaml"
        bootstrap_overlay.write_text("services:\n  management:\n    environment:\n"
            f"      CONFLUXOR_MANAGEMENT_BOOTSTRAP_WORKSPACE: {workspace}\n"
            f"      CONFLUXOR_MANAGEMENT_BOOTSTRAP_ADMIN: {owner}\n")
        def compose(*argv):
            files = [DEPLOY / f for f in ("compose.yaml", "compose.private-workspace.yaml", "compose.private-ingress.yaml")]
            docker("compose", *(item for path in [*files, bootstrap_overlay] for item in ("-f", path)),
                   "-p", name, "--profile", "management", *argv, env=env)
        cleanup.callback(compose, "down", "--timeout", "25")
        compose("config", "--quiet")
        compose("up", "-d", "--wait", "--wait-timeout", "60", "management")
        compose("run", "--rm", "--no-deps", "--entrypoint", "nginx", "ingress",
                "-t", "-c", "/run/confluxor-ingress/nginx.conf")
        compose("up", "-d", "--wait", "--wait-timeout", "60")
        if any(out("port", container) for container in out("ps", "-q").splitlines()):
            raise RuntimeError("A private fixture service published a host port.")
        probe("ready", workspace, data=token("owner") + token("outsider"))
        # The fixture supervisor alone can reach the database custodian UNIX socket and archive key.
        archive = ROOT / "scripts/postgresql/backup_archive.py"
        export = ROOT / "scripts/postgresql/export-governance.sql"
        snapshot = docker("exec", "-i", pg, "psql", "-Xqw", "-U", "postgres", "-d", "orchestrix", "-f", "-",
                          input=export.read_bytes(), stdout=subprocess.PIPE).stdout
        rows = [json.loads(line) for line in snapshot.splitlines()]
        decisions = {row.get("state") for row in rows if row.get("kind") == "security-decision"}
        if not {1, 2} <= decisions:
            raise RuntimeError("Independent export missed an authentication or privacy-preserving authorization denial.")
        if any(value in snapshot for value in (runtime.encode(), migrator.encode(), worker_key)):
            raise RuntimeError("Independent export disclosed credential material.")
        plain, encrypted, restored = (work / n for n in ("evidence.jsonl", "evidence.cms", "restored.jsonl"))
        plain.write_bytes(snapshot)
        certificate("custody", "DNS:custody.workspace.internal")
        custody_cert, custody_key = work / "custody.pem", work / "custody.key"
        for path in (plain, custody_cert, custody_key):
            path.chmod(0o600)

        def protect(action, source, dest, key, digest, expected=0):
            result = subprocess.run([sys.executable, "-I", "-B", archive, action,
                "--profile", "cms-rsa-oaep-sha256-aes256gcm-v1", "--input", source, "--output", dest,
                "--key-material", key, "--approved-sha256", digest], capture_output=True)
            if result.returncode != expected:
                raise RuntimeError(f"Independent custody {action} returned {result.returncode}.")

        protect("protect", plain, encrypted, custody_cert, hashlib.sha256(custody_cert.read_bytes()).hexdigest())
        approved = hashlib.sha256(encrypted.read_bytes()).hexdigest()
        protect("recover", encrypted, restored, custody_key, approved)
        if restored.read_bytes() != snapshot:
            raise RuntimeError("Recovered evidence differs from the typed export.")
        modified = work / "modified.cms"
        ciphertext = bytearray(encrypted.read_bytes())
        ciphertext[-1] ^= 1
        modified.write_bytes(ciphertext)
        modified.chmod(0o600)
        rejected = work / "rejected.jsonl"
        protect("recover", modified, rejected, custody_key, approved, expected=1)
        if rejected.exists():
            raise RuntimeError("Modified custody archive exposed recovered evidence.")
        docker("stop", pg, stdout=subprocess.DEVNULL)
        probe("outage", workspace)
        docker("start", pg, stdout=subprocess.DEVNULL)
        wait_database()
        probe("ready", workspace, data=token("owner") + token("outsider"))
        env["CONFLUXOR_PRIVATE_INGRESS_TLS_VOLUME"] = bad_ingress_tls
        compose("up", "-d", "--no-deps", "--force-recreate", "ingress")
        probe("bad-backend", workspace)
    if out("ps", "-aq"):
        raise RuntimeError("Private fixture container remains.")
    print("Private workspace Compose ingress: 1 passed, 0 failed, 0 skipped.")


if __name__ == "__main__":
    try:
        main()
    except subprocess.CalledProcessError as error:
        raise SystemExit(f"Private workspace fixture command failed: {Path(error.cmd[0]).name} exit {error.returncode}.")
