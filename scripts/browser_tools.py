#!/usr/bin/env python3
"""Discover pinned browser verification tools offline, or explicitly install them locally."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
METADATA = ROOT / "tools/browser-verification"


def environment(root=ROOT, inherited=None):
    env = dict(os.environ if inherited is None else inherited)
    local = root / "diagnostics/browser-tools"
    env.setdefault("PLAYWRIGHT_MODULE", str(local / "node_modules/playwright"))
    env.setdefault("PLAYWRIGHT_BROWSERS_PATH", str(local / "browsers"))
    return env


def inspect(env, root=ROOT):
    if not shutil.which("node", path=env.get("PATH")):
        raise ValueError("Node.js 20 or later is required for browser verification")
    probe = subprocess.run(["node", str(METADATA / "check.cjs"), env["PLAYWRIGHT_MODULE"]],
                           cwd=root, env=env, capture_output=True, text=True, timeout=30)
    if probe.returncode:
        raise ValueError(probe.stderr.strip() or f"browser probe exited {probe.returncode}")
    return json.loads(probe.stdout)


def inspect_portal_build(root=ROOT):
    """Check the build tools used by AT04 separately from Chromium."""
    portal = root / "frontend/portal"
    modules = portal / "node_modules"
    lock = json.loads((portal / "package-lock.json").read_text())["packages"]
    for package, program in (("typescript", "tsc"), ("vite", "vite")):
        installed = modules / package
        launcher = modules / ".bin" / program
        try:
            metadata = json.loads((installed / "package.json").read_text())
            expected = lock[f"node_modules/{package}"]
            entry = (installed / metadata["bin"][program]).resolve(strict=True)
            valid = (metadata["name"] == package and metadata["version"] == expected["version"] and
                     launcher.resolve(strict=True) == entry and
                     entry.is_relative_to(installed.resolve(strict=True)) and
                     os.access(launcher, os.X_OK))
        except (KeyError, OSError, TypeError, ValueError):
            valid = False
        if not valid:
            raise ValueError(f"Locked portal build dependency {package} is unavailable in this checkout.")


def bootstrap():
    env = environment()
    try:
        return inspect(env)
    except ValueError as error:
        if "PLAYWRIGHT_MODULE" in os.environ or "PLAYWRIGHT_BROWSERS_PATH" in os.environ:
            raise ValueError(f"explicit browser configuration failed validation: {error}") from error
    for name in ("node", "npm"):
        if not shutil.which(name):
            raise ValueError(f"missing prerequisite for installation: {name}")
    dest = ROOT / "diagnostics/browser-tools"
    # An explicit install can replace only project-local verification dependencies.
    for item in (dest.parent, dest, dest / "node_modules", dest / "browsers",
                 dest / "package.json", dest / "package-lock.json", dest / "npm-cache"):
        if item.is_symlink():
            raise ValueError(f"refusing to write through a symlink: {item}")
    dest.mkdir(parents=True, exist_ok=True)
    for name in ("package.json", "package-lock.json"):
        shutil.copyfile(METADATA / name, dest / name)
    subprocess.run(["npm", "ci", "--ignore-scripts", "--no-fund", "--cache", str(dest / "npm-cache")],
                   cwd=dest, env=env, check=True)
    subprocess.run(["node", str(dest / "node_modules/playwright/cli.js"), "install", "chromium"],
                   cwd=dest, env=env, check=True)
    return inspect(env)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--install", action="store_true", help="permit local npm and Chromium downloads")
    args = parser.parse_args()
    try:
        print(json.dumps(bootstrap() if args.install else inspect(environment())))
    except (OSError, subprocess.SubprocessError, ValueError) as error:
        sys.exit(f"Browser verification dependency setup failed: {error}")
