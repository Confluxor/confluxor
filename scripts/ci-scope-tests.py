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
assert set(matrix("dev")) < set(matrix("portal")) < set(matrix("main")) < set(matrix("full")) == set(range(16))
assert {1, 4, 6}.issubset(matrix("main"))
assert scope("pull_request", "dev", ["src/Confluxor.Core/Task.cs", "frontend/portal/home.ts"]) == "main"
for case in (("push", "main"), ("pull_request", "unrecognised")):
    try:
        scope(*case, ["README.md"])
    except ValueError:
        continue
    raise AssertionError("Unexpected event was accepted")
