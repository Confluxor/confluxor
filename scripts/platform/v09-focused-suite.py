"""Run an approved V09 check or validate its retained reference-Mac receipt."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import runpy
import shutil
import stat
import subprocess
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2]
PIN = "docs/verification/v09-native-preflight-651e78e8.json"
APPROVED_DELTA = {
    PIN, "docs/verification/v09-local-first-correction.md",
    "scripts/platform/v09-focused-suite.py", "scripts/verify-v02.py",
}
LISTENER = "v09-native-listener-import"
POSTGRES = "v09-native-rehearsal-postgresql"
PROFILE = "v09-named-profile-boundary"
PORTAL = "v09-personal-portal-session"
PROVISIONING = "v09-personal-execution-provisioning"
CAPACITY = {
    "v09-managed-execution-capacity": ("ManagedExecutionCapacity", "ManagedCapacity", "Managed execution capacity"),
    "v09.1-personal-metered-capacity": ("PersonalMeteredCapacity", "PersonalMeteredCapacity", "Personal metered capacity"),
}
PROJECTIONS = {
    "v09-workspace-run-projection": "WorkspaceRunProjection",
    "v09-member-build-activity": "MemberBuildActivity",
}
SOURCE_TRANSPORT = "v09-managed-work-source-transport"
ENGINEERING_DIR = "MacLocalEngineering"
PROFILE_DIR = "MacLocalNamedProfiles"
ASSEMBLIES = {ENGINEERING_DIR: "Confluxor.Workflows.Tests.dll", PROFILE_DIR: "MacLocalNamedProfiles.dll"}
PG_BIN = Path("/opt/homebrew/opt/postgresql@17/bin")
LISTENER_MARKER = "PASS the production native listener imports its verified private key"
PG_MARKERS = {
    "PASS The real rehearsal cluster migrates and verifies through TLS using the test database roles only",
    "PASS Rehearsal uses separate credential mounts and leaves the test database stopped",
}
PROFILE_MARKERS = {
    "PASS Ambiguous names and traversal are refused",
    "PASS Copied markers do not cross profile namespaces",
    "PASS A service reported at another profile path is refused",
    "PASS The same TLS selection refuses another named profile's certificate",
}
PORTAL_CASES = {
    "connects automatically through the native bridge and exposes the ordinary engineering workspace",
    "requires the native bridge when a regular browser reaches an account-backed listener",
}
ENV = dict(os.environ, LC_ALL="C", DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1")


class Unavailable(ValueError):
    pass


def require(condition, message, error=ValueError):
    if not condition:
        raise error(message)


def output(command):
    return subprocess.check_output(command, cwd=ROOT, env=ENV, text=True, stderr=subprocess.STDOUT).strip()


def git(*args):
    return output(["git", *args])


def sha(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def log_command(command, directory, log, receipt, expected=0):
    with log.open("w") as stream:
        result = subprocess.run(command, cwd=directory, env=ENV, stdout=stream, stderr=subprocess.STDOUT)
    receipt["commands"].append({"argv": list(map(str, command)), "cwd": str(directory),
                                "exit": result.returncode, "sha256": sha(log), "log": log.name})
    require(result.returncode != 77, f"{log.name}: prerequisite unavailable (77)", Unavailable)
    require(result.returncode == expected, f"{log.name}: expected exit {expected}, got {result.returncode}")
    return log.read_text()


def records(path):
    lines = [line.split("=", 1) for line in path.read_text().splitlines()]
    result = dict(lines)
    require(len(result) == len(lines), f"duplicate keys in {path.name}")
    return result


def native_checks(name, count, log):
    use_profile = name in (PROFILE, POSTGRES)
    label = "Named local installation profiles" if use_profile else "Native engineering composition"
    lines = log.splitlines()
    passed = [line for line in lines if line.startswith("PASS ")]
    summaries = [line for line in lines if line.startswith(label + ":")]
    require(len(passed) == len(set(passed)) == count and
            summaries == [f"{label}: {count} passed, 0 failed, 0 skipped."] and
            not any(re.match(r"^(?:FAIL|SKIP)\b", line, re.I) for line in lines),
            "fixture markers, counts or summary differ")
    markers = {LISTENER_MARKER} if name == LISTENER else set()
    if use_profile:
        markers |= PROFILE_MARKERS
    if name == POSTGRES:
        markers |= PG_MARKERS
    require(markers <= set(passed), "required boundary markers missing")


def postgres_shutdown(status, control):
    require("no server running" in status and
            re.search(r"^Database cluster state:\s+shut down$", control, re.M),
            "PostgreSQL clean shutdown was not verified")


def verify_retained(name, count, evidence, receipt):
    pin = json.loads((ROOT / PIN).read_text())
    base = pin["commit"]
    require(git("rev-parse", f"{base}^{{tree}}") == pin["tree"] and
            set(git("diff", "--no-renames", "--name-only", base, "HEAD", "--").splitlines()) <= APPROVED_DELTA,
            "registered fixture, product, dependencies or other reuse inputs changed")
    for relative, expected in pin["files"].items():
        path = evidence / Path(relative).relative_to("evidence")
        require(path.is_file() and not path.is_symlink() and sha(path) == expected,
                f"retained receipt or prerequisite evidence differs: {relative}")

    manifest = evidence / "v09-owner-probes-651e78e8.SHA256SUMS"
    runtime = evidence.parent / "owner-probes-651e78e8"
    require(sha(manifest) == pin["probeManifestSha256"], "probe runtime manifest identity differs")
    seen = set()
    for line in manifest.read_text().splitlines():
        expected, relative = line.split("  ", 1)
        path = runtime / relative
        require(path not in seen and path.is_file() and path.resolve() == path and
                path.is_relative_to(runtime) and sha(path) == expected, f"probe runtime differs: {relative}")
        seen.add(path)
    require(len(seen) == 40, "retained probe runtime inventory differs")

    is_pg = name == POSTGRES
    owner = evidence / ("owner-pg-home.vuC16GLW" if is_pg else "owner-native.B5C21fh1")
    candidate = records(owner / "candidate.txt")
    require(candidate.get("commit") == base and candidate.get("tree") == pin["tree"] and
            candidate.get("probeManifestSHA256") == pin["probeManifestSha256"], "native source identity differs")
    exits = records(owner / "exits.txt")
    variant = "rehearsal" if is_pg else "listener"
    require(exits.get(variant) == "0", f"retained {variant} failed")
    log = owner / f"{variant}.log"
    native_checks(name, count, log.read_text())
    if is_pg:
        require(exits.get("pg_ctl_status") == "3", "retained pg_ctl status differs")
        postgres_shutdown((owner / "postgres-status.log").read_text(), (owner / "postgres-control.log").read_text())
        scratch = Path((owner / "scratch-path.txt").read_text().strip())
        require(scratch.is_absolute() and scratch.name.startswith(".confluxor-v09-pg-rehearsal.") and
                not os.path.lexists(scratch), "recorded PostgreSQL scratch still exists or is invalid")
    else:
        work = owner / "work"
        require(work.is_dir() and not work.is_symlink() and not any(work.rglob("listener.key")),
                "listener work evidence is missing or its fixture key remains")
    receipt["reused"] = {"commit": base, "tree": pin["tree"], "variant": variant, "rawReceipt": str(owner),
                         "logSha256": sha(log), "probeManifestSha256": pin["probeManifestSha256"]}


def check_chain(path, uid):
    require(path.is_absolute() and path.resolve() == path, "noncanonical scratch path", Unavailable)
    for parent in (*reversed(path.parents), path):
        info = parent.lstat()
        require(stat.S_ISDIR(info.st_mode) and info.st_uid in (0, uid) and not info.st_mode & 0o022,
                f"unsafe credential ancestor: {parent}", Unavailable)
        acl = output(["/bin/ls", "-lde", parent]).splitlines()[1:]
        require(all(re.match(r"^\s*\d+:.*\sdeny\s", entry) and not re.search(r"\sallow\s", entry)
                    for entry in acl), f"unexpected or granting ACL: {parent}", Unavailable)


def run_portal(directory, receipt):
    require(shutil.which("node"), "Node is unavailable", Unavailable)
    version = output(["node", "--version"])
    require(re.match(r"^v(?:24|26)\.", version), "Node 24 or 26 is required", Unavailable)
    portal = ROOT / "frontend/portal"
    if os.name == "nt":
        launcher = ["node", "node_modules/vitest/vitest.mjs"]
        ready = (portal / launcher[1]).is_file()
    else:
        launcher = ["./node_modules/.bin/vitest"]
        ready = os.access(portal / launcher[0], os.X_OK)
    require(ready, "locked portal dependencies are required", Unavailable)
    junit = directory / "portal.xml"
    receipt["prerequisites"] = {"node": version, "lockSha256": sha(portal / "package-lock.json")}
    log_command(launcher + ["run", "tests/native-account-session.unit.tsx",
                 "--reporter=junit", f"--outputFile={junit}"], portal, directory / "vitest.log", receipt)
    root = ET.parse(junit).getroot()
    cases = list(root.iter("testcase"))
    suites = root.findall("testsuite")
    require(root.get("tests") == "2" and all(root.get(tag) == "0" for tag in ("failures", "errors")) and
            len(suites) == 1 and suites[0].get("tests") == "2" and
            all(suites[0].get(tag) == "0" for tag in ("skipped", "failures", "errors")) and
            len(cases) == 2 and {case.get("name") for case in cases} == PORTAL_CASES and
            all(case.find(tag) is None for case in cases for tag in ("skipped", "failure", "error")),
            "portal JUnit did not execute both exact cases cleanly")
    receipt["junitSha256"] = sha(junit)


def run_native(name, count, applicability, directory, receipt):
    require(platform.system() == "Darwin" and platform.machine() == "arm64",
            "Apple Silicon macOS is required", Unavailable)
    import pwd

    uid = os.geteuid()
    require(uid != 0,
            "Apple Silicon macOS and an ordinary account are required", Unavailable)
    if applicability == "reference-mac":
        require(Path("/dev/console").stat().st_uid == uid and
                subprocess.run(["/bin/launchctl", "print", f"gui/{uid}"], stdout=subprocess.DEVNULL,
                               stderr=subprocess.DEVNULL).returncode == 0,
                "an ordinary Aqua graphical account is required", Unavailable)
    require(shutil.which("dotnet"), ".NET 10 is unavailable", Unavailable)
    info = output(["dotnet", "--info"])
    runtimes = output(["dotnet", "--list-runtimes"])
    sdk = output(["dotnet", "--version"])
    require(sdk.startswith("10.") and re.search(r"RID:\s+osx-arm64", info) and
            re.search(r"^Microsoft\.NETCore\.App 10\.", runtimes, re.M),
            "native .NET 10 SDK/runtime required", Unavailable)
    project = PROFILE_DIR if name in (PROFILE, POSTGRES) else ENGINEERING_DIR
    if project == ENGINEERING_DIR:
        require(re.search(r"^Microsoft\.AspNetCore\.App 10\.", runtimes, re.M),
                "ASP.NET Core 10 runtime required", Unavailable)
    receipt["prerequisites"] = {"platform": platform.platform(), "dotnet": sdk, "runtimes": runtimes}
    if name == LISTENER:
        require(not any(f"CONFLUXOR_MANAGEMENT_{key}" in os.environ for key in
                        ("CERT_PEM", "KEY_PEM", "TLS_VERSIONS", "WINDOWS_CERT_SHA256")),
                "clear inherited management TLS settings", Unavailable)
    if name == POSTGRES:
        versions = []
        for tool in ("postgres", "initdb", "pg_ctl", "psql", "pg_controldata"):
            executable = PG_BIN / tool
            require(os.access(executable, os.X_OK), f"PostgreSQL 17 tool unavailable: {tool}", Unavailable)
            version = output([executable, "--version"])
            require(version.startswith(f"{tool} (PostgreSQL) 17."), f"wrong PostgreSQL version: {tool}", Unavailable)
            versions.append(version)
        receipt["prerequisites"]["postgres"] = versions

    home = Path(pwd.getpwuid(uid).pw_dir)
    check_chain(home, uid)
    require(home.stat().st_uid == uid, "account home has a different owner", Unavailable)
    try:
        scratch = Path(tempfile.mkdtemp(prefix=".confluxor-v09-check.", dir=home))
    except OSError as error:
        raise Unavailable(f"private account-home scratch could not be created: {error.strerror}") from error
    receipt["scratch"] = str(scratch)
    check_chain(scratch, uid)
    require(scratch.stat().st_uid == uid and stat.S_IMODE(scratch.stat().st_mode) == 0o700,
            "scratch directory must be owner-only", Unavailable)
    build = directory / project
    log_command(["dotnet", "build", f"tests/independent/distribution/{project}/{project}.csproj",
                 "--artifacts-path", build, "--disable-build-servers", "-m:1", "-p:UseSharedCompilation=false"],
                ROOT, directory / "build.log", receipt)
    dll = build / "bin" / project / "debug" / ASSEMBLIES[project]
    receipt["runtimeFiles"] = {str(path.relative_to(dll.parent)): sha(path)
                               for path in sorted(dll.parent.rglob("*")) if path.is_file()}
    command = ["dotnet", dll, scratch]
    if name == LISTENER:
        command.append("--native-listener")
    elif name == PROFILE:
        command[-1] = scratch / "named-static"
    elif name == POSTGRES:
        command[-1] = scratch / "rehearsal"
        command.append("--rehearsal-postgres")
    log = log_command(command, ROOT, directory / "fixture.log", receipt)
    native_checks(name, count, log)
    if name == LISTENER:
        require(not any(scratch.rglob("listener.key")), "listener fixture key remains")
    if name == POSTGRES:
        profile = scratch / "rehearsal/.confluxor-local-profiles/v09/profile"
        data = profile / "postgres"
        check_chain(data, uid)
        for relative in ("migration/test-migration", "runtime/test-runtime"):
            path = profile / relative
            check_chain(path.parent, uid)
            info = path.lstat()
            require(stat.S_ISREG(info.st_mode) and stat.S_IMODE(info.st_mode) == 0o600 and
                    info.st_uid == uid and info.st_nlink == 1, "invalid rehearsal credential custody")
        for relative in ("postgres/postmaster.pid", "bootstrap-password", "bootstrap-passfile",
                         "runtime/production-runtime", "migration/production-migration"):
            require(not os.path.lexists(profile / relative), f"unexpected rehearsal state: {relative}")
        status = log_command([PG_BIN / "pg_ctl", "-D", data, "status"], ROOT,
                             directory / "postgres-status.log", receipt, expected=3)
        control = log_command([PG_BIN / "pg_controldata", data], ROOT,
                              directory / "postgres-control.log", receipt)
        postgres_shutdown(status, control)
        shutil.copyfile(profile / "postgres-setup.log", directory / "postgres-setup.log")
        require(not os.path.lexists(data / "postmaster.pid"), "PostgreSQL state changed before cleanup")
    check_chain(scratch, uid)
    require(scratch.parent == home and scratch.stat().st_uid == uid and scratch.name.startswith(".confluxor-v09-check."),
            "scratch identity changed before cleanup")
    shutil.rmtree(scratch)
    require(not os.path.lexists(scratch), "scratch cleanup incomplete")
    receipt["scratchRemoved"] = True


def run_provisioning(directory, count, receipt):
    require(platform.system() == "Darwin" and platform.machine() == "arm64" and os.geteuid() != 0,
            "ordinary Apple Silicon reference Mac required", Unavailable)
    for tool in ("dotnet", "openssl", "docker"):
        require(shutil.which(tool), f"{tool} is missing", Unavailable)
    sdk = output(["dotnet", "--version"])
    require(sdk.startswith("10."), ".NET 10 SDK required", Unavailable)
    reference = ROOT / "tests/independent/distribution/PersonalExecutionProvisioning"
    build = directory / "build"
    fixture = directory / "fixture"
    fixture.mkdir(mode=0o700)
    receipt["prerequisites"] = {"platform": platform.platform(), "dotnet": sdk}
    log_command(["dotnet", "build", reference / "PersonalExecutionProvisioning.csproj",
                 "--artifacts-path", build, "--disable-build-servers", "-m:1", "-p:UseSharedCompilation=false"],
                ROOT, directory / "build.log", receipt)
    dll = build / "bin/PersonalExecutionProvisioning/debug/PersonalExecutionProvisioning.dll"
    log = log_command(["/bin/bash", reference / "run-postgresql.sh", fixture, dll],
                      ROOT, directory / "fixture.log", receipt)
    lines = log.splitlines()
    passed = [line for line in lines if line.startswith("PASS ")]
    summary = [line for line in lines if line.startswith("Personal execution provisioning:")]
    require(len(passed) == len(set(passed)) == count and
            summary == [f"Personal execution provisioning: {count} passed, 0 failed, 0 skipped."] and
            not any(re.match(r"^(?:FAIL|SKIP)\b", line, re.I) for line in lines),
            "provisioning fixture results differ")
    for name in ("postgres-image.txt", "docker-cleanup.log"):
        file = fixture / name
        require(file.is_file() and file.stat().st_size > 0, f"missing fixture evidence: {name}")
    receipt["fixtureEvidence"] = {path.name: sha(path) for path in sorted(fixture.glob("*.log"))}
    receipt["fixtureEvidence"]["postgres-image.txt"] = sha(fixture / "postgres-image.txt")


def run_capacity(name, directory, count, receipt):
    require(platform.system() == "Darwin" and platform.machine() == "arm64" and os.geteuid() != 0,
            "ordinary Apple Silicon reference Mac required", Unavailable)
    for tool in ("dotnet", "openssl", "docker"):
        require(shutil.which(tool), f"{tool} is missing", Unavailable)
    sdk = output(["dotnet", "--version"])
    require(sdk.startswith("10."), ".NET 10 SDK required", Unavailable)
    try:
        image = output(["docker", "image", "inspect", "--format", "{{.Id}}", "postgres:17"])
    except subprocess.CalledProcessError as error:
        raise Unavailable("local PostgreSQL 17 image and Docker are required") from error
    require(re.fullmatch(r"sha256:[0-9a-f]{64}", image), "local PostgreSQL 17 image identity unavailable", Unavailable)
    folder, assembly, label = CAPACITY[name]
    distribution = ROOT / "tests/independent/distribution"
    project = distribution / folder / (assembly + ".csproj")
    fixture = directory / "fixture"
    fixture.mkdir(mode=0o700)
    receipt["prerequisites"] = {"platform": platform.platform(), "dotnet": sdk, "postgresImage": image}
    log_command(["dotnet", "build", "-c", "Release", "-m:1", project],
                ROOT, directory / "build.log", receipt)
    executable = project.parent / "bin/Release/net10.0" / (assembly + ".dll")
    log = log_command(["/bin/bash", distribution / "PersonalExecutionProvisioning/run-postgresql.sh", fixture, executable],
                      ROOT, directory / "fixture.log", receipt)
    lines = log.splitlines()
    passed = [line for line in lines if line.startswith("PASS ")]
    require(len(passed) == len(set(passed)) == count and
            [line for line in lines if line.startswith(label + ":")] ==
            [f"{label}: {count} passed, 0 failed, 0 skipped."] and
            not any(re.match(r"^(?:FAIL|SKIP)\b", line, re.I) for line in lines),
            "capacity fixture results differ")
    require((fixture / "postgres-image.txt").read_text().strip() == image, "fixture image identity changed")
    cleanup = fixture / "docker-cleanup.log"
    ids = cleanup.read_text().splitlines()
    require(len(ids) == 2 and ids[0] == ids[1] and re.fullmatch(r"[0-9a-f]{64}", ids[0]),
            "missing exact fixture stop and removal")
    require(subprocess.run(["docker", "inspect", ids[0]], stdout=subprocess.DEVNULL,
                           stderr=subprocess.DEVNULL).returncode != 0 and
            subprocess.run(["docker", "info"], stdout=subprocess.DEVNULL,
                           stderr=subprocess.DEVNULL).returncode == 0, "fixture cleanup could not be independently checked")
    receipt["fixtureCleanupSha256"] = sha(cleanup)


def run_approved_regression(name, directory, count, receipt):
    distribution = ROOT / "tests/independent/distribution"
    require(shutil.which("dotnet"), ".NET 10 is unavailable", Unavailable)
    sdk = output(["dotnet", "--version"])
    require(sdk.startswith("10."), ".NET 10 SDK required", Unavailable)
    receipt["prerequisites"] = {"platform": platform.platform(), "dotnet": sdk}
    if name == SOURCE_TRANSPORT:
        require(platform.system() == "Darwin" and platform.machine() == "arm64" and os.geteuid() != 0,
                "ordinary Apple Silicon reference Mac required", Unavailable)
        for tool in ("python3", "openssl", "docker"):
            require(shutil.which(tool), f"{tool} is missing", Unavailable)
        try:
            image = output(["docker", "image", "inspect", "--format", "{{.Id}}", "postgres:17"])
        except subprocess.CalledProcessError as error:
            raise Unavailable("local PostgreSQL 17 image and Docker are required") from error
        require(re.fullmatch(r"sha256:[0-9a-f]{64}", image), "local PostgreSQL 17 image identity unavailable", Unavailable)
        fixture = directory / "fixture"
        fixture.mkdir(mode=0o700)
        log = log_command(["/bin/bash", distribution / "ManagedWorkSourceTransport/run.sh", fixture],
                          ROOT, directory / "fixture.log", receipt)
        summary = f"Managed work-source transport: {count} passed, 0 failed, 0 skipped."
        require(log.splitlines().count(summary) == 1, "source transport summary differs")
        require((fixture / "database/postgres-image.txt").read_text().strip() == image, "fixture image changed")
        ids = (fixture / "database/docker-cleanup.log").read_text().splitlines()
        require(len(ids) == 2 and ids[0] == ids[1] and re.fullmatch(r"[0-9a-f]{64}", ids[0]) and
                not any((fixture / "peer").glob("at03-draft-fixture-*")),
                "source database or SCM fixture cleanup evidence differs")
        require(subprocess.run(["docker", "info"], stdout=subprocess.DEVNULL,
                               stderr=subprocess.DEVNULL).returncode == 0 and
                subprocess.run(["docker", "inspect", ids[0]], stdout=subprocess.DEVNULL,
                               stderr=subprocess.DEVNULL).returncode != 0, "fixture cleanup could not be verified")
    else:
        folder = PROJECTIONS[name]
        project = distribution / folder / (folder + ".csproj")
        log_command(["dotnet", "build", "-c", "Release", "-m:1", project], ROOT, directory / "build.log", receipt)
        log = log_command(["dotnet", "run", "-c", "Release", "--no-build", "--project", project],
                          ROOT, directory / "fixture.log", receipt)
    lines = log.splitlines()
    passed = [line for line in lines if line.startswith("PASS ")]
    require(len(passed) == len(set(passed)) == count and
            not any(re.match(r"^(?:FAIL|SKIP)\b", line, re.I) for line in lines),
            "regression result markers or count differ")


def main():
    inventory = {name: (count, rule) for name, count, rule in
                 runpy.run_path(str(ROOT / "scripts/verify-v02.py"))["v09_installed_inventory"]()}
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("id", choices=inventory)
    parser.add_argument("--receipts", type=Path, help="validate the pinned original reference-Mac receipts")
    args = parser.parse_args()
    os.umask(0o077)
    directory = Path(tempfile.mkdtemp(prefix=f"{args.id}."))
    count, rule = inventory[args.id]
    receipt = {"id": args.id, "expected": count, "applicability": rule, "commands": []}
    status = 1
    try:
        receipt.update(commit=git("rev-parse", "HEAD"), tree=git("rev-parse", "HEAD^{tree}"))
        require(not git("status", "--porcelain", "--untracked-files=all") and
                all(entry.startswith("H ") for entry in git("ls-files", "-v").splitlines()),
                "a clean exact candidate with visible tracked inputs is required")
        if args.receipts and args.id in (LISTENER, POSTGRES):
            verify_retained(args.id, count, args.receipts.resolve(), receipt)
        elif args.id == PORTAL:
            run_portal(directory, receipt)
        elif args.id == PROVISIONING:
            run_provisioning(directory, count, receipt)
        elif args.id in CAPACITY:
            run_capacity(args.id, directory, count, receipt)
        elif args.id == SOURCE_TRANSPORT or args.id in PROJECTIONS:
            run_approved_regression(args.id, directory, count, receipt)
        else:
            run_native(args.id, count, rule, directory, receipt)
        require(not git("status", "--porcelain", "--untracked-files=all") and
                git("rev-parse", "HEAD") == receipt["commit"], "candidate changed during verification")
        receipt.update(result="passed", passed=count, failed=0, skipped=0)
        status = 0
    except Unavailable as error:
        receipt.update(result="unavailable", error=str(error))
    except (ValueError, OSError, ET.ParseError, subprocess.SubprocessError) as error:
        receipt.update(result="failed", error=str(error))
    (directory / "receipt.json").write_text(json.dumps(receipt, indent=2, sort_keys=True) + "\n")
    print(f"{args.id}: {receipt['result']} ({receipt.get('passed', 0)}/{count}); {directory}/receipt.json")
    return status


if __name__ == "__main__":
    raise SystemExit(main())
