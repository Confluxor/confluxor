"""Run the joined Mac sender fixture with the reference PostgreSQL 17 tools."""
import os
from pathlib import Path
import subprocess


def main():
    fixture = Path(__file__).resolve().parent
    bin_directory = Path("/opt/homebrew/opt/postgresql@17/bin").resolve(strict=True)
    evidence = Path(os.environ["TMPDIR"]) / "joined-postgresql"
    evidence.mkdir(mode=0o700)
    build = subprocess.run(
        ["dotnet", "build", "--disable-build-servers", "-c", "Release", "-m:1",
         str(fixture / "V091JoinedNativeSubscriptionSender.csproj")],
        stdout=subprocess.PIPE, stderr=subprocess.STDOUT, check=False,
    )
    (evidence.parent / "joined-build.log").write_bytes(build.stdout)
    if build.returncode:
        return build.returncode
    assembly = fixture / "bin/Release/net10.0/Confluxor.Workflows.Tests.dll"
    # The runner lends this result directory to the build as temporary space.
    # Give the custody-checked database a separate, disposable scratch sibling.
    scratch = evidence.with_name("joined-scratch")
    scratch.mkdir(mode=0o700)
    environment = {**os.environ, "TMPDIR": str(scratch)}
    return subprocess.run(
        ["/bin/bash", str(fixture / "run-postgresql.sh"), str(bin_directory), str(evidence), str(assembly)],
        env=environment, check=False,
    ).returncode


if __name__ == "__main__":
    raise SystemExit(main())
