"""Run the owner-approved additive V1 verification definitions."""

import argparse
from collections import Counter
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import sys
import tempfile


ROOT = Path(__file__).resolve().parents[1]
PORTAL = ROOT / "frontend/portal"
POSTGRES = "tests/independent/distribution/PersonalExecutionProvisioning/run-postgresql.sh"
PG_IMAGE = "sha256:97fb53376be3e4fb1a8a61421daa69dcc3bf2fa39bda3259f5245f9a455af1a9"
PGLITE_ASSETS = {
    "index.js": "03bce0708dbe57ab154c75089ded04c47d0a9e713fe397dee33cd3912101cab5",
    "pglite.wasm": "8140392c5f70c5aecb40f514db242fce4223cfdd5f37a2b101dbdc30208dc49d",
    "pglite.data": "4703ec26f5710abb62db42acad229478b75c51ef7f3bb037286bb2bac139a930",
    "chunk-3WWIVTCY.js": "144a34c1e07ac2ed140606b6251cba8c1526d050d1c951c91bb38909e30d17b2",
    "chunk-F2DQ4FIK.js": "659d29def262133c5ae937b73d3ba8fbd9a0c8749634a03d416662a3df223deb",
    "chunk-F4GETNPB.js": "5ab11fd9fd74b259484f42a7855cd9569a5fe6ee1cf3c032238ac43a59511d97",
    "chunk-QY3QWFKW.js": "bff6d3144dd6ea2689b00d9d0eea1ea2267b9cc14505fb9107b6194c1832bdea",
    "chunk-VBDAOXYI.js": "484585558e9a3f852712b744f7c2c7601e339c7431b8e4f862c91ed59003e640",
}
MODES = {"dotnet", "postgres", "frontend", "python", "pglite"}


class Unavailable(Exception):
    """A mandatory prerequisite cannot be established."""

    def __init__(self, message, code):
        super().__init__(message)
        self.code = code


def registry():
    local = Path(__file__).with_name("v1-additive-registrations.json")
    successor = Path(__file__).with_name("v091-additive-registrations.json")
    rows = json.loads(local.read_text())
    grant = ROOT / "tests/independent/distribution/QualifiedIntentGrant/QualifiedIntentGrant.csproj"
    if successor.is_file() or grant.is_file():
        rows.extend(json.loads(successor.read_text()))
    indexed = {row["id"]: row for row in rows}
    if len(indexed) != len(rows):
        raise ValueError("Duplicate additive verification ID.")
    for name, row in indexed.items():
        if (not re.fullmatch(r"v[0-9.]+-[a-z0-9-]+", name) or
                type(row["count"]) is not int or row["count"] <= 0 or row["mode"] not in MODES):
            raise ValueError("Invalid additive verification definition.")
        if "variants" in row and (row["mode"] != "postgres" or sum(row["variants"].values()) != row["count"]):
            raise ValueError("Incorrect parameterized verification count.")
        if row["mode"] in ("dotnet", "postgres") and not (ROOT / row["project"]).is_file():
            raise ValueError(f"Missing exact test project: {name}")
        if "fixture" in row:
            fixture = Path(row["fixture"])
            if (row["mode"] != "dotnet" or row.get("runOnly") or row.get("debugAssembly") or
                    fixture.name != row["fixture"] or fixture.suffix != ".py" or
                    Path(row["assembly"]).name != row["assembly"] or
                    not (ROOT / Path(row["project"]).parent / fixture).is_file()):
                raise ValueError(f"Invalid exact assembly fixture: {name}")
    return indexed


def require(condition, message):
    if not condition:
        raise ValueError(message)


def prerequisite(condition, message, code):
    if not condition:
        raise Unavailable(message, code)


def run(command, cwd, env, evidence):
    with evidence.open("xb") as stream:
        result = subprocess.run(command, cwd=cwd, env=env, stdout=stream, stderr=subprocess.STDOUT)
    output = evidence.read_text(errors="replace")
    if result.returncode == 77 or (result.returncode and
            "PostgreSQL fixture prerequisite [sandbox-restriction]" in output):
        code = ("postgresql-sandbox-restriction" if "PostgreSQL fixture prerequisite [sandbox-restriction]" in output
                else "child-prerequisite-unreported")
        raise Unavailable(f"Fixture prerequisite failed; see {evidence}.", code)
    require(result.returncode == 0, f"Command exited {result.returncode}; see {evidence}.")
    return output


def check_results(output, count, mode, approved_terminal=None):
    lines = [line.strip() for line in output.splitlines()]
    if approved_terminal:
        require(lines.count(approved_terminal.format(count=count)) == 1,
                "The exact approved terminal result is missing or repeated.")
    require(not re.search(r"\b[1-9][0-9]*\s+(?:failed|skipped|pending|flaky|errors?)\b", output, re.I),
            "Fixture reported a failure, skip or flaky check.")
    if mode == "frontend":
        counters = re.findall(r"^\s*(?:Tests\s+)?(\d+) passed(?:\s*\(|\s*$)", output, re.M)
        require(counters == [str(count)], "Frontend exact passing count differs.")
        return
    if mode == "pglite":
        marker = (f"SQL-only PostgreSQL 17.5 passed {count} migration boundary states, privilege drift "
                  "rejection and runtime schema, replay, acknowledgement, expiry, scheduler health, review "
                  "bindings, incident delivery, scoped membership, snapshot budgets and overlapping job timing contracts.")
        require(lines.count(marker) == 1, "Historical SQL terminal marker differs.")
        expected = {
            "PASS typed legacy-adoption SQL binding and restricted immutable receipt permissions.",
            "PASS bounded queue SQL: ordered keyset pagination, engineering roots and missing/duplicate registration visibility.",
            "PASS scoped dispatch SQL: current membership, tenant isolation, allowance enrollment, exact hold, source projection and identity collision.",
            "PASS scoped capacity selection, active windows, absent-period witness and historical backing accounts.",
            "PASS admission SQL: exact identities, stage families, capacity waiters, previous fallback and joint member scope.",
            "PASS 4 stage-prefix parity and 7 terminal evidence parity cases under runtime permissions",
            "PASS incident SQL policy scope/version, transactional rollback, deduplicated claim, delivery retry, stale acknowledgement, expiry",
        }
        markers = [line for line in lines if line.startswith("PASS ")]
        require(len(markers) == len(expected) and set(markers) == expected, "Historical SQL assertion markers differ.")
        return
    focused = [line for line in lines if line.startswith('{"errors":') and '"testBodies":' in line]
    if focused:
        require(len(focused) == 1, "Repeated focused execution receipt.")
        receipt = json.loads(focused[0])
        require(receipt.get("passed") is True and
                all(receipt.get(key) == count for key in ("selected", "testsRun", "testBodies")) and
                all(receipt.get(key) == 0 for key in ("errors", "failures", "skipped")),
                "Focused execution receipt did not corroborate the exact count.")
        return
    unittest = re.findall(r"^Ran (\d+) tests? in [0-9.]+s$", output, re.M)
    if unittest:
        require(unittest == [str(count)] and lines.count("OK") == 1, "Unittest passing count differs.")
        return
    markers = [line for line in lines if line.startswith("PASS ")]
    terminal = [line for line in markers if re.search(r"\(\d+ checks\)$", line)]
    if terminal:
        require(len(terminal) == 1 and terminal[0].endswith(f"({count} checks)"),
                "Terminal named PASS count differs.")
        markers.remove(terminal[0])
    require(len(markers) == len(set(markers)) == count, "Missing, duplicate or extra named PASS markers.")
    summaries = re.findall(r": (\d+) passed(?:, 0 failed, 0 skipped)?\.$", output, re.M)
    require(not summaries or summaries == [str(count)], "Exact executable count differs.")


def tools_for(row):
    required = {"dotnet": ("dotnet",), "postgres": ("dotnet", "bash", "docker", "openssl"),
                "frontend": ("node", "npm"), "python": (), "pglite": ("node",)}
    return (*required[row["mode"]], *row.get("tools", ()))


def prepare(row):
    profile = row.get("platform")
    machine = platform.machine()
    prerequisite(profile != "darwin-arm64" or (sys.platform == "darwin" and machine == "arm64"),
                 "Requires the approved reference macOS ARM64 platform.", "requires-darwin-arm64")
    prerequisite(profile != "posix64" or (sys.platform in ("darwin", "linux") and machine in ("arm64", "aarch64", "x86_64")),
                 "Requires the approved 64-bit POSIX platform.", "requires-posix64")
    missing_tools = [tool for tool in tools_for(row) if not shutil.which(tool)]
    prerequisite(not missing_tools, "Required executables are missing.", "missing-tools:" + ",".join(missing_tools))
    missing_inputs = [name for name in row.get("envRequired", ()) if not os.environ.get(name)]
    prerequisite(not missing_inputs, "Exact private fixture inputs have not been supplied.",
                 "missing-inputs:" + ",".join(missing_inputs))
    if row.get("qualifiedArchive"):
        prerequisite(shutil.which("openssl", path="/opt/homebrew/bin:/usr/bin:/bin") == "/opt/homebrew/bin/openssl",
                     "Qualified Homebrew OpenSSL is unavailable.", "homebrew-openssl")


def postgres_image():
    expected = (PG_IMAGE if (sys.platform, platform.machine()) == ("darwin", "arm64")
                else os.environ.get("CONFLUXOR_POSTGRES17_VERIFIED_IMAGE_SHA256", ""))
    prerequisite(re.fullmatch(r"sha256:[0-9a-f]{64}", expected) is not None,
                 "An independently approved local PostgreSQL 17 image pin is required.", "postgresql-image-pin")
    image = subprocess.run(["docker", "image", "inspect", "--format", "{{.Id}}", "postgres:17"],
                           text=True, capture_output=True)
    prerequisite(image.returncode == 0 and image.stdout.strip() == expected, "Pinned PostgreSQL image unavailable.", "postgresql-image-unavailable")
    return expected


def execute(row, evidence):
    mode, count = row["mode"], row["count"]
    prepare(row)
    # Some runners read any FORCE_COLOR value as a request for color, which hides the plain result line.
    env = {**{name: value for name, value in os.environ.items() if name != "FORCE_COLOR"}, "LC_ALL": "C", "NO_COLOR": "1",
           "TMPDIR": str(evidence), "NUGET_HTTP_CACHE_PATH": str(evidence / "nuget-http")}
    if row.get("dotnetPrivacy") or mode == "postgres":
        env.update(DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_GENERATE_ASPNET_CERTIFICATE="false")
    if row.get("qualifiedArchive"):
        env.update(PATH="/opt/homebrew/bin:/usr/bin:/bin", TMPDIR="/private/tmp")
    if mode == "frontend":
        executable = row["command"][0]
        prerequisite(not executable.startswith("node_modules/") or (PORTAL / executable).is_file(),
                     "Restore the exact locked portal dependencies before qualification.", "locked-portal-dependencies")
        output = run(row["command"], PORTAL, env, evidence / "fixture.log")
    elif mode == "python":
        command = [part.format_map(env) if part.startswith("{") else part for part in row["command"]]
        output = run([sys.executable, "-I", "-B", *command], ROOT, env, evidence / "fixture.log")
    elif mode == "pglite":
        pin = Path(env.get("CONFLUXOR_TEST_PGLITE_MODULE", "/missing")).resolve()
        prerequisite(pin.name == "index.js" and all(
            (pin.parent / name).is_file() and hashlib.sha256((pin.parent / name).read_bytes()).hexdigest() == digest
            for name, digest in PGLITE_ASSETS.items()), "Pinned PGlite 0.3.14 runtime assets are unavailable.", "pglite-assets")
        output = run(["node", *row["command"], str(pin)], ROOT, env, evidence / "fixture.log")
    else:
        project = row["project"]
        if row.get("debugAssembly"):
            run(["dotnet", "build", "--disable-build-servers", "-m:1", project], ROOT, env, evidence / "build.log")
            assembly = Path(project).parent / "bin/Debug/net10.0" / row["debugAssembly"]
            output = run(["dotnet", str(assembly)], ROOT, env, evidence / "fixture.log")
        else:
            if not row.get("runOnly"):
                run(["dotnet", "build", "-c", "Release", "-m:1", *row.get("buildOptions", ()), project],
                    ROOT, env, evidence / "build.log")
            if mode == "postgres":
                image = postgres_image()
                assembly = ROOT / Path(project).parent / "bin/Release/net10.0" / row["assembly"]
                for variant, expected in row.get("variants", {"default": count}).items():
                    fixture = evidence / variant
                    fixture.mkdir()
                    scoped = {**env, "CONFLUXOR_QUALIFIED_INTENT_FIXTURE": variant} if "variants" in row else env
                    output = run(["/bin/bash", POSTGRES, str(fixture), str(assembly)], ROOT, scoped,
                                 evidence / f"{variant}.log")
                    require((fixture / "postgres-image.txt").read_text().strip() == image,
                            "Actual PostgreSQL fixture image differs from the verified pin.")
                    ids = (fixture / "docker-cleanup.log").read_text().splitlines()
                    require(len(ids) == 2 and ids[0] == ids[1] and re.fullmatch("[0-9a-f]{64}", ids[0]),
                            "Owned PostgreSQL cleanup receipt differs.")
                    inspect = subprocess.run(["docker", "inspect", ids[0]], capture_output=True)
                    require(inspect.returncode != 0 and
                            inspect.stderr.decode(errors="replace").strip().lower() == f"error: no such object: {ids[0]}",
                            "Owned PostgreSQL container absence is unconfirmed.")
                    check_results(output, expected, mode, row.get("terminal"))
                return
            if "fixture" in row:
                folder = ROOT / Path(project).parent
                assembly = folder / "bin/Release/net10.0" / row["assembly"]
                output = run([sys.executable, "-I", "-B", str(folder / row["fixture"]), str(assembly)],
                             ROOT, env, evidence / "fixture.log")
            else:
                options = [] if row.get("runOnly") else ["--no-build"]
                output = run(["dotnet", "run", "-c", "Release", *options, "--project", project,
                              *row.get("runOptions", ())], ROOT, env, evidence / "fixture.log")
    check_results(output, count, mode, row.get("terminal"))


def main():
    rows = registry()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("id", choices=rows)
    args = parser.parse_args()
    row = rows[args.id]
    os.umask(0o077)
    parent = ROOT / "diagnostics/v1-additive"
    parent.mkdir(parents=True, exist_ok=True)
    evidence = Path(tempfile.mkdtemp(prefix=f"{row['id']}.", dir=parent))
    try:
        execute(row, evidence)
    except Unavailable as error:
        print(f"unavailable-fixture={error.code}")
        print(f"UNAVAILABLE {error}")
        return 77
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        print(f"FAIL {error} Evidence: {evidence}")
        return 1
    print(f"V1 additive {row['id']}: {row['count']} passed, 0 failed, 0 skipped.")
    print(f"Evidence: {evidence}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
