"""Exercise impact escalation and the aggregate without executing a candidate."""
from pathlib import Path
import runpy

planner = runpy.run_path(str(Path(__file__).with_name("ci-scope.py")))
scope, matrix = planner["scope"], planner["matrix"]
for branch in ("dev", "main"):
    for event in ("schedule", "workflow_dispatch"):
        assert scope(event, branch, []) == "full"
    for path in (".github/workflows/a.yml", "scripts/ci-scope.py", "unknown", "src/Confluxor.Core/Billing.cs",
                 "tools/ConfluxorCli/Recovery.cs", "src/Confluxor.Core/Windows.cs", "deploy/install", "tests/new"):
        assert scope("pull_request", branch, [path, "README.md"]) == "full"
    assert scope("pull_request", branch, ["README.md"]) == branch
    assert scope("pull_request", branch, []) == "full"
    assert scope("pull_request", branch, ["frontend/portal/home.ts", "src/Confluxor.Core/Task.cs"]) == "main"
assert scope("pull_request", "dev", ["frontend/portal/home.ts"]) == "portal"
dev, portal, main, extended = [set(matrix(level, "pull_request")) for level in ("dev", "portal", "main", "full")]
assert dev < portal == main < extended == set(range(16)) - {1, 4, 6, 15}
assert {0, 7, 8, 9, 10, 11, 12, 14} == main
for event in ("schedule", "workflow_dispatch"):
    assert matrix("full", event) == list(range(16))
assert scope("pull_request", "dev", ["src/Confluxor.Core/Task.cs", "frontend/portal/home.ts"]) == "main"
for case in (("push", "main"), ("pull_request", "unrecognised")):
    try:
        scope(*case, ["README.md"])
    except ValueError:
        continue
    raise AssertionError("Unexpected event was accepted")

# Only fixed classifications may leave the Mac as failure artifacts.
classify = runpy.run_path(str(Path(__file__).with_name("ci-mac-diagnostics.py")))["classify"]
assert classify(["secret=/private/example user=synthetic"]) == ["no-known-marker"]
assert classify(["TLS certificate synthetic-token", "Incomplete: /private/user",
                 "certificate key=synthetic", "no hardware virtualisation"]) == [
                     "certificate", "incomplete", "virtualization-warning"]
