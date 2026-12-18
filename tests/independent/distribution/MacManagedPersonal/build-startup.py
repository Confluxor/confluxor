"""Exercise native macOS Build startup and verifier storage with closed effect fences."""
import http.client
import json
import os
from pathlib import Path
import runpy
import ssl
import subprocess
import sys
import uuid


def main():
    if sys.platform != "darwin" or len(sys.argv) != 5:
        raise SystemExit("Usage: build-startup.py RUNTIME_DIR CLI PRIVATE_EVIDENCE POSTGRES_BIN")
    os.umask(0o077)
    runtime, cli, evidence, postgres = (Path(arg).resolve(strict=True) for arg in sys.argv[1:])
    assert evidence.stat().st_uid == os.getuid() and evidence.stat().st_mode & 0o077 == 0
    helpers = runpy.run_path(str(Path(__file__).with_name("native-journey.py")))
    run, sha = helpers["run"], helpers["sha"]
    name = "v121-build-start-" + uuid.uuid4().hex[:8]
    profile = Path.home() / ".confluxor-local-profiles" / name / "profile"
    host = [str(runtime / "host/ConfluxorHost"), "local", "--profile", name]
    version = run(str(cli), "--version").strip()
    manifest = json.loads((runtime / "distribution.json").read_bytes())
    assert version.endswith("+" + manifest["sourceRevision"])
    for item in manifest["files"]:
        payload = runtime / item["path"]
        assert payload.resolve() == payload and payload.is_relative_to(runtime)
        assert payload.stat().st_size == item["size"] and sha(payload) == item["sha256"]
    assert not profile.parent.exists()

    def write(file, data):
        file.write_text(json.dumps(data))
        return sha(file)

    def command(*args, owner=False):
        flags = ["--owner", "bootstrap"] if owner else []
        return json.loads(run(str(cli), "local", "--profile", name, *flags, "--json", *args))["data"]

    run(*host, "prepare", "--postgres-bin", str(postgres), "--rehearsal")
    try:
        run(*host, "start", "--engineering-setup")
        owner = command("bootstrap", "status", owner=True)["owner"]
        command("bootstrap", "personal-workspace", str(uuid.uuid4()), owner, "Build startup fixture", owner=True)
        workspace = command("workspace", "list")["defaultPersonalWorkspace"]
        project = command("project", "create", "personal", "Build startup fixture", str(uuid.uuid4()))["id"]
        run(*host, "stop")
        engineering = profile / "engineering"
        for directory in ("artifacts", "docker-config", "ownership", "outputs", "sources"):
            (engineering / directory).mkdir(parents=True)
        repo = engineering / "repository"
        run("/usr/bin/git", "init", "-q", "-b", "main", str(repo))
        (repo / "src").mkdir()
        (repo / "src/Op.cs").write_text("// synthetic source for startup\n")
        run("/usr/bin/git", "-C", str(repo), "add", "src/Op.cs")
        run("/usr/bin/git", "-C", str(repo), "-c", "user.name=fixture", "-c",
            "user.email=fixture@example.invalid", "commit", "-qm", "Fixture")
        bare = engineering / "source.git"
        run("/usr/bin/git", "clone", "--bare", "--no-local", str(repo), str(bare))
        base = run("/usr/bin/git", "--git-dir", str(bare), "rev-parse", "HEAD").strip()
        connection = str(uuid.uuid4())
        catalog = write(engineering / "catalog.json", dict(version=1, profile="offline-rehearsal",
            workspace=workspace, connection=connection, container="fixture", repository="fixture",
            bareRepository=str(bare), gitExecutable="/usr/bin/git", baseRevision=base,
            readPaths=["src/Op.cs"], writablePaths=[], checks=[], outputDirectory=str(engineering / "outputs")))
        profiles = write(engineering / "profiles.json", dict(version=1, policies=[
            dict(id=str(uuid.uuid4()), workspace=workspace, project=project, repository=str(uuid.uuid4()),
                 sourceKind="local-git", sourcePolicy=catalog, executionPolicy=catalog,
                 principals=[owner], workSourceConnection=connection, workSourceContainer="fixture")]))
        docker = engineering / "fixture-docker"
        docker.write_text("""#!/bin/sh
shift 4
case "$1" in
  info) echo fixture-engine-linux linux ;;
  container) test "$2" = ls ;;
  *) exit 91 ;;
esac
""")
        docker.chmod(0o700)
        external = evidence / "verifier-ownership"
        external.mkdir(mode=0o700)
        alias = engineering / "aliased-ownership"
        alias.symlink_to(external, target_is_directory=True)
        management_log = profile / f"org.confluxor.local.named.{name}.management.log"

        def start(ownership, config, allowed):
            build = write(engineering / "build.json", dict(version=1, catalog=catalog,
                recipient="offline-rehearsal", model="deterministic-rehearsal-v1", funding="local",
                maximumUsd=0, writablePath="src/Op.cs",
                verification=dict(backend="docker", dockerExecutable=str(docker),
                    dockerConfigDirectory=str(config), dockerSocket=str(engineering / "unused.sock"),
                    ownershipDirectory=str(ownership), engineId="fixture-engine-linux",
                    image="fixture@sha256:" + "a" * 64, checks={"fixture": ["/bin/true"]},
                    containmentApproved=True)))
            selection = engineering / "selection.json"
            pin = write(selection, dict(version=1, installation=owner, catalogSha256=catalog,
                profilePolicySha256=profiles, localBuildSha256=build, admission=False,
                dispatch=False, guardedApply=False))
            offset = management_log.stat().st_size
            result = subprocess.run([*host, "start", "--engineering-profile", str(selection), "--sha256", pin],
                                    capture_output=True, text=True, timeout=45)
            if allowed:
                assert result.returncode == 0, result.stderr
                assert (ownership / ".orchestrix-docker.lock").is_file()
            else:
                assert result.returncode > 0
                log = management_log.read_bytes()[offset:]
                assert b"Management startup stage [engineering-build-policy]" in log
                assert b"Reconciling the configured Build verifier" not in log
                assert not any(external.iterdir())

        start(external, engineering / "docker-config", allowed=False)
        start(engineering / "ownership", external, allowed=False)
        start(alias, engineering / "docker-config", allowed=False)
        print("PASS external configuration, external ownership and a symlink refused before verifier recovery")
        start(engineering / "ownership", engineering / "docker-config", allowed=True)
        _, _, port, _ = json.loads((profile / "local-settings").read_bytes())
        context = ssl.create_default_context(cafile=str(profile / "management-ca.pem"))
        tls = http.client.HTTPSConnection("127.0.0.1", int(port), context=context, timeout=5)
        try:
            tls.request("GET", "/health/ready")
            assert tls.getresponse().status == 200
        finally:
            tls.close()
        assert command("workspace", "list")["defaultPersonalWorkspace"] == workspace
        assert "profiles" in command("project", "profiles", project)
        print("PASS profile-local verifier recovery, pinned TLS and scoped native CLI reads")
        print("Native personal Build startup: 4 passed, 0 failed, 0 skipped.")
    finally:
        run(*host, "stop")


if __name__ == "__main__":
    main()
