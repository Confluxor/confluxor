"""Run the local status checks in the runner's private evidence directory."""
import os
from pathlib import Path
import shutil
import subprocess
import sys


def main():
    if len(sys.argv) != 2 or not Path(sys.argv[1]).is_file():
        raise SystemExit("Supply the exact built fixture assembly.")
    dotnet = shutil.which("dotnet")
    if not dotnet:
        raise SystemExit(77)
    # The checks start their own executable again, so run it instead of "dotnet ASSEMBLY".
    program = Path(sys.argv[1]).resolve(strict=True).with_suffix("")
    environment = {"DOTNET_ROOT": str(Path(dotnet).resolve().parent), **os.environ}
    scratch = Path(os.environ["TMPDIR"]).resolve(strict=True)
    return subprocess.run([str(program), str(scratch), "--native-postgres"], env=environment).returncode


if __name__ == "__main__":
    sys.exit(main())
