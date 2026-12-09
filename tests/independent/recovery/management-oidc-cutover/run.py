"""Build and exercise the current Worker and independent signed OIDC witness fixture."""
from pathlib import Path
import subprocess
import sys

root = Path(__file__).resolve().parents[4]
fixture = Path(__file__).resolve().parent
worker = root / "src/Orchestrix.Worker"
for project in (worker / "Orchestrix.Worker.csproj", fixture / "IdentityBoundary.csproj"):
    subprocess.run(["dotnet", "build", str(project), "-c", "Release", "-m:1", "--nologo"], cwd=root, check=True)
output = Path("bin/Release/net10.0")
subprocess.run([sys.executable, "-I", "-B", str(fixture / "check.py"),
                str(worker / output / "Orchestrix.Worker.dll"),
                str(fixture / output / "Orchestrix.Workflows.Tests.dll")], cwd=root, check=True)
