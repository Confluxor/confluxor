"""Build and run the portable configuration probe or the independent .NET checks."""

import argparse
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    check = commands.add_parser("check")
    check.add_argument("configuration", nargs="?", type=Path)
    batch = commands.add_parser("check-many")
    batch.add_argument("configurations", nargs="+", type=Path)
    commands.add_parser("tests")
    options = parser.parse_args()
    dotnet = shutil.which("dotnet")
    if dotnet is None:
        parser.exit(2, "A stable .NET 10 SDK (10.0.300 or later in the 10.0 line) is required.\n")

    root = Path(__file__).resolve().parent.parent
    env = {key: value for key, value in os.environ.items()
           if not key.upper().startswith("CONFLUXOR_SECRET_")}
    env["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false"
    env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"

    def run(*args, **kwargs):
        return subprocess.run([dotnet, *map(str, args)], cwd=root, env=env, **kwargs)

    sdk = run("--version", capture_output=True, text=True)
    feature = re.fullmatch(r"10\.0\.(\d+)\s*", sdk.stdout)
    if sdk.returncode != 0 or feature is None or int(feature.group(1)) < 300:
        parser.exit(2, "A stable .NET 10 SDK (10.0.300 or later in the 10.0 line) is required.\n")

    project = root / "tools/ConfluxorHost/projects/PortableEntryPoint.csproj"
    if options.command in ("check", "check-many"):
        source = Path("ConfluxorHost.cs")
        arguments = ["check"]
        if options.command == "check" and options.configuration is not None:
            arguments.append(options.configuration.absolute())
    else:
        source = Path("verification/MilestonePChecks.cs")
        arguments = []

    with tempfile.TemporaryDirectory(prefix="confluxor-portable-") as temporary:
        artifacts = Path(temporary).resolve()
        built = run("build", project, "--artifacts-path", artifacts, "--disable-build-servers",
                    f"-p:PortableEntryPoint={source.as_posix()}", "-m:1",
                    "-p:UseSharedCompilation=false", "-p:NuGetAudit=true", "-p:NuGetAuditMode=all")
        if built.returncode != 0:
            return built.returncode

        dll = artifacts / "bin/PortableEntryPoint/debug" / (source.stem + ".dll")
        if options.command == "check-many":
            # Share only the compiled binary. Each configuration gets a fresh process.
            status = 0
            for configuration in options.configurations:
                print(f"Checking {configuration}", flush=True)
                result = run(dll, "check", configuration.absolute())
                status = status or result.returncode
            return status
        return run(dll, *arguments).returncode


if __name__ == "__main__":
    sys.exit(main())
