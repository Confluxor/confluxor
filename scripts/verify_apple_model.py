#!/usr/bin/env python3
"""Compile the on-device helper and inspect availability without sending a prompt."""
from pathlib import Path
import platform
import re
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def main():
    if sys.platform != "darwin" or platform.machine() != "arm64" or int(platform.mac_ver()[0].split(".")[0]) < 27:
        sys.exit("Requires macOS 27+ arm64 and an installed FoundationModels SDK")
    subprocess.run(["xcode-select", "-p"], check=True, stdout=subprocess.DEVNULL)
    with tempfile.TemporaryDirectory(prefix="orchestrix-apple-verify-") as temporary:
        scratch = Path(temporary)
        helper = scratch / "helper"
        subprocess.run(["xcrun", "swiftc", "-warnings-as-errors", "-parse-as-library", "-target", "arm64-apple-macos27.0",
                        "-module-cache-path", str(scratch / "modules"),
                        str(ROOT / "tools/apple-foundation-models/Helper.swift"), "-o", str(helper)],
                       check=True, timeout=180)
        build = subprocess.check_output(["sw_vers", "-buildVersion"], text=True).strip()
        probe = subprocess.run([helper, "--availability"], stdin=subprocess.DEVNULL, cwd="/", env={},
                               check=True, capture_output=True, text=True, timeout=15)
        expected = rf"system-language-model-general {re.escape(build)} (core3|coreAdvanced3|unknown) (available|unavailable)"
        if not re.fullmatch(expected, probe.stdout.strip()):
            sys.exit("Unexpected native availability receipt")
        print(probe.stdout.strip())
        # Neither input contains a request body. The helper must exit before model dispatch.
        for frame in (b"", (32769).to_bytes(4, "big")):
            rejected = subprocess.run([helper], input=frame, cwd="/", env={}, capture_output=True, timeout=15)
            if rejected.returncode != 1 or rejected.stdout:
                sys.exit("Native helper accepted invalid framing")
    print("Apple Foundation Models offline checks: 3 passed, 0 failed, 0 skipped.")


if __name__ == "__main__":
    main()
