"""Use the packaged Mac entry points and a fresh private profile without provider or GitHub effects."""
import hashlib
import http.client
import json
import os
from pathlib import Path
import ssl
import subprocess
import sys
import uuid


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def write(path, data):
    with path.open("x") as handle:
        json.dump(data, handle)


def run(*args, expected_exit=0):
    result = subprocess.run(args, capture_output=True, text=True, timeout=180)
    if result.returncode != expected_exit:
        raise RuntimeError(f"{Path(args[0]).name} {args[1]} failed with exit {result.returncode}: {result.stderr.strip()}")
    return result.stdout


def new_id():
    return str(uuid.uuid4())


def main():
    if sys.platform != "darwin" or len(sys.argv) != 5:
        raise SystemExit("Usage: native-journey.py RUNTIME_DIR CLI PRIVATE_EVIDENCE POSTGRES_BIN")
    os.umask(0o077)
    runtime, cli, evidence, postgres = (Path(x).resolve(strict=True) for x in sys.argv[1:])
    assert runtime != Path("/Applications/Confluxor") and cli != Path("/usr/local/lib/confluxor/cli/confluxor")
    assert evidence.stat().st_uid == os.getuid() and evidence.stat().st_mode & 0o077 == 0
    name = "v121-managed-test-" + uuid.uuid4().hex[:8]
    profile = Path.home() / ".confluxor-local-profiles" / name / "profile"
    host = [str(runtime / "host/ConfluxorHost"), "local", "--profile", name]
    worker = str(runtime / "Confluxor.Worker")
    proof_file = profile / ".confluxor-account-proof"
    checkout = Path(__file__).resolve().parents[4]
    expected = run("/usr/bin/git", "-C", str(checkout), "rev-parse", "HEAD").strip()
    version = run(str(cli), "--version").strip()
    assert version.endswith("+" + expected)
    for product, directory in (("runtime", runtime), ("cli", cli.parent)):
        manifest = json.loads((directory / "distribution.json").read_bytes())
        assert manifest["sourceRevision"] == expected and manifest["product"] == product
        for item in manifest["files"]:
            path = directory / item["path"]
            assert path.resolve() == path and path.is_relative_to(directory)
            assert path.stat().st_size == item["size"] and sha(path) == item["sha256"]
    write(evidence / "run.json", {"profile": name, "version": version,
                                  "scope": "fresh production schema, synthetic issue source, no inference or publication"})
    assert not profile.parent.exists()
    live = False

    def command(*args, owner=False, expected_exit=0):
        flags = ["--owner", "bootstrap"] if owner else []
        return json.loads(run(str(cli), "local", "--profile", name, *flags, "--json", *args, expected_exit=expected_exit))

    try:
        run(*host, "prepare", "--postgres-bin", str(postgres))
        run(*host, "start", "--engineering-setup")
        live = True
        owner = command("bootstrap", "status", owner=True)["data"]["owner"]
        assert command("bootstrap", "personal-workspace", new_id(), owner, "Managed journey fixture", owner=True)["httpStatus"] == 200
        workspace = command("workspace", "list")["data"]["defaultPersonalWorkspace"]
        project = command("project", "create", "personal", "Managed journey fixture", new_id())["data"]["id"]
        assert command("platform", "finance", expected_exit=5)["httpStatus"] == 401
        print("PASS new local owner claims an isolated production-schema workspace with financial administration closed")

        run(*host, "stop")
        live = False
        engineering = profile / "engineering"
        engineering.mkdir(mode=0o700)
        (engineering / "issue-credentials").mkdir(mode=0o700)
        repo = evidence / "repository"
        run("/usr/bin/git", "init", "-q", "-b", "main", str(repo))
        (repo / "src").mkdir()
        (repo / "src/settings.json").write_text('{"mode":"old"}\n')
        run("/usr/bin/git", "-C", str(repo), "add", "src/settings.json")
        run("/usr/bin/git", "-C", str(repo), "-c", "user.name=fixture", "-c",
            "user.email=fixture@example.invalid", "commit", "-qm", "Fixture")
        bare = engineering / "fixture.git"
        run("/usr/bin/git", "clone", "--bare", "--no-local", str(repo), str(bare))
        base = run("/usr/bin/git", "--git-dir", str(bare), "rev-parse", "HEAD").strip()
        outputs = engineering / "outputs"
        outputs.mkdir(mode=0o700)
        source, key = new_id(), new_id()
        catalog = engineering / "catalog.json"
        write(catalog, {"version": 1, "profile": "subscription-first", "workspace": workspace,
                        "connection": source, "container": "fixture", "repository": "fixture",
                        "bareRepository": str(bare), "gitExecutable": "/usr/bin/git", "baseRevision": base,
                        "readPaths": ["src/settings.json"], "writablePaths": ["src/settings.json"],
                        "checks": ["json-property"], "jsonCheckPath": "src/settings.json",
                        "jsonCheckProperty": "mode", "jsonCheckExpected": "stable", "outputDirectory": str(outputs)})
        profiles = engineering / "profiles.json"
        write(profiles, {"version": 1, "policies": [{"id": key, "workspace": workspace, "project": project,
              "repository": new_id(), "sourceKind": "local-git", "sourcePolicy": sha(catalog), "executionPolicy": sha(catalog),
              "principals": [owner], "workSourceConnection": source, "workSourceContainer": "fixture"}]})
        grants = engineering / "installation-grants.json"
        write(grants, {"version": 1, "deployment": owner, "grants": [
            {"principal": owner, "operation": op} for op in ("installation.finance.read", "installation.providers.read")
        ]})
        run(worker, "installation-grants", "activate", str(grants), owner, "uninitialized", sha(grants))
        managed = engineering / "managed.json"
        write(managed, {"INSTALLATION_GRANTS_FILE": grants.name, "PUBLICATION": "disabled",
                        "WORK_SOURCE_CREDENTIAL_DIRECTORY": "issue-credentials", "WORK_SOURCES": [
                            {"kind": "synthetic", "workspace": workspace, "connectionId": source,
                             "container": "fixture", "readers": [owner], "freshnessMinutes": 5}]})
        selection = engineering / "selection.json"
        write(selection, {"version": 1, "installation": owner, "catalogSha256": sha(catalog),
                          "profilePolicySha256": sha(profiles), "managedSha256": sha(managed),
                          "admission": False, "dispatch": False, "guardedApply": False})
        run(*host, "start", "--engineering-profile", str(selection), "--sha256", sha(selection))
        live = True
        assert command("platform", "finance")["httpStatus"] == 200
        assert command("platform", "providers")["httpStatus"] == 200
        print("PASS the same native account reads its activated provider and funding views after restart")
        assert command("project", "save-profile", project, "new", "0", "Managed fixture", key, new_id())["httpStatus"] == 201
        print("PASS owner enrolls a code profile through the shipped CLI")

        _, _, port = json.loads((profile / "local-settings").read_bytes())
        ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
        ctx.load_verify_locations(cafile=str(profile / "management-ca.pem"))

        def request(method, path, headers=None, body=None):
            connection = http.client.HTTPSConnection("127.0.0.1", int(port), context=ctx, timeout=20)
            try:
                connection.request(method, path, body, headers or {})
                reply = connection.getresponse()
                return reply.status, reply.read()
            finally:
                connection.close()

        identity = "/api/v1/local-identity"
        scope = f"/api/v1/workspaces/{workspace}"
        source_route = f"{scope}/work-sources/{source}"
        work_source = source_route + "/sync?container=fixture&reconcile=true"
        assert request("POST", work_source)[0] == 401
        login, response = request("POST", identity,
            {"X-Confluxor-Account-Proof": proof_file.read_text(), "Content-Type": "application/json"},
            '{"purpose":"session"}')
        assert login == 200
        bearer = {"Authorization": "Bearer " + json.loads(response)["accessToken"]}
        try:
            for more in (True, False):
                status, page = request("POST", work_source, bearer)
                assert status == 200 and json.loads(page) == {"more": more, "unavailable": False}, (status, page)
            status, checkpoint = request("GET", source_route + "?container=fixture", bearer)
            assert status == 200
            version = json.loads(checkpoint)["version"]
            mapping = source_route + f"/mapping?container=fixture&account=synthetic-assignee&verifiedPrincipal={owner}&version={version}"
            assert request("PUT", mapping, bearer)[0] == 204
            status, backlog = request("GET", scope + "/backlog", bearer)
            assert status == 200 and any(item["issue"]["id"] == "1" for item in json.loads(backlog)), (status, backlog)
            print("PASS managed issue sync verifies local owner authority and shows the imported issue in the same workspace")
        finally:
            request("DELETE", identity, bearer)
        assert command("task", "list")["httpStatus"] == 200
        print("Native personal setup journey: 4 passed, 0 failed, 0 skipped.")
    finally:
        if live:
            run(*host, "stop")


if __name__ == "__main__":
    main()
