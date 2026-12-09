"""Build the selected production listener target and run the exact TLS cutover assertions."""
from pathlib import Path
import argparse
import subprocess
import sys

root = Path(__file__).resolve().parents[4]
fixture = Path(__file__).resolve().parent
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--full-worker", action="store_true")
args = parser.parse_args()
if args.full_worker:
    directory = root / "src/Orchestrix.Worker"
    project = directory / "Orchestrix.Worker.csproj"
    assembly = "Orchestrix.Worker.dll"
else:
    directory = fixture
    project = directory / "Lease.csproj"
    assembly = "Orchestrix.Workflows.Tests.dll"

subprocess.run(["dotnet", "build", str(project), "-c", "Release", "-m:1", "--nologo"], cwd=root, check=True)
command = [sys.executable, "-I", "-B", str(fixture / "check.py"), str(directory / "bin/Release/net10.0" / assembly)]
if args.full_worker:
    command.append("--full-worker")
sys.exit(subprocess.run(command, cwd=root).returncode)
