#!/usr/bin/env bash
set -euo pipefail
umask 077
repo_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd -P)"
cd -- "$repo_root"
for dependency in python3 dotnet node; do
  command -v "$dependency" >/dev/null 2>&1 || { printf 'Required client verification dependency unavailable: %s\n' "$dependency" >&2; exit 1; }
done
python3 -I -B -m unittest discover -s tests/independent/clients -p 'test_*.py' -v
# Playwright and its browser must be installed by the developer into an isolated
# test directory. This runner never installs dependencies or uses live issuers.
node tests/independent/clients/PortalBrowserChecks.mjs
