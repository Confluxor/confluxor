#!/usr/bin/env bash
set -euo pipefail
umask 077
repo_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd -P)"
cd -- "$repo_root"
for dependency in python3 dotnet node psql postgres initdb; do
  command -v "$dependency" >/dev/null 2>&1 || { printf 'Required reporting verification dependency unavailable: %s\n' "$dependency" >&2; exit 1; }
done
# Separate discovery roots keep fixture projects isolated and make all four suites explicit.
for suite in core server clients; do
  python3 -I -B -m unittest discover -s "tests/independent/reporting/$suite" -p 'test_*.py' -v
done
python3 -I -B scripts/run-postgres-tests.py discover -s tests/independent/reporting/postgres -p 'test_*.py' -v
# The caller supplies isolated Playwright/browser paths. No install, live issuer,
# hosted publication or inference operation is performed by this runner.
node tests/independent/reporting/clients/ReportingPortalBrowserChecks.mjs
