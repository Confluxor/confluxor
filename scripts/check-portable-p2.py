"""Build and run the additive portable .NET suites with disposable build outputs."""

import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile


def main():
    dotnet = shutil.which("dotnet")
    if dotnet is None:
        sys.exit("A stable .NET SDK 10.0.300 or later in the 10.0 line is required.")
    root = Path(__file__).resolve().parents[1]
    host = root / "tools/ConfluxorHost"
    test_root = host / "tests"
    project = host / "projects/PortableEntryPoint.csproj"
    suites = sorted(path for path in test_root.glob("*Checks.cs")
                    if re.fullmatch(r"[A-Z][A-Za-z0-9]*Checks\.cs", path.name))
    if len(sys.argv) > 1:
        if len(sys.argv) != 2:
            sys.exit("Usage: check-portable-p2.py [suite-stem]")
        suites = [source for source in suites if source.stem == sys.argv[1]]
    if not suites:
        sys.exit("No independent portable .NET suites found.")
    env = {key: value for key, value in os.environ.items()
           if not key.upper().startswith(("CONFLUXOR_SECRET_", "ORCHESTRIX_SECRET_", "PGPASSWORD"))}
    env.update(DOTNET_GENERATE_ASPNET_CERTIFICATE="false", DOTNET_CLI_TELEMETRY_OPTOUT="1")
    if os.name == "posix":
        # Private storage refuses symbolic links, and the macOS temporary path goes through /var.
        env["TMPDIR"] = os.path.realpath(tempfile.gettempdir())
    for source in suites:
        with tempfile.TemporaryDirectory(prefix="confluxor-p2-") as directory:
            artifacts = Path(directory).resolve()
            built = subprocess.run([
                dotnet, "build", str(project), "--artifacts-path", str(artifacts),
                f"-p:PortableEntryPoint={source.relative_to(host).as_posix()}",
                "--disable-build-servers", "-m:1", "-p:UseSharedCompilation=false",
                "-p:NuGetAudit=true", "-p:NuGetAuditMode=all",
            ], cwd=root, env=env)
            if built.returncode:
                return built.returncode
            named = re.search(r"^#:property AssemblyName=(\S+)", source.read_text(encoding="utf-8"), re.MULTILINE)
            dll = artifacts / "bin/PortableEntryPoint/debug" / f"{named[1] if named else source.stem}.dll"
            result = subprocess.run([dotnet, str(dll)], cwd=root, env=env)
            if result.returncode:
                return result.returncode
    return 0


if __name__ == "__main__":
    sys.exit(main())
