#!/usr/bin/env bash
set -euo pipefail
umask 077

repo_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd -P)"
cd -- "$repo_root"
for dependency in python3 git mktemp tee; do
  command -v "$dependency" >/dev/null 2>&1 || { printf 'ERROR: %s is required.\n' "$dependency" >&2; exit 1; }
done

logs="$(mktemp -d "${TMPDIR:-/tmp}/orchestrator-milestone.XXXXXXXX")"
trap 'rm -f -- "$logs/dotnet.log" "$logs/scripts.log"; rmdir -- "$logs"' EXIT
bash scripts/verify.sh 2>&1 | tee "$logs/dotnet.log"
python3 -I -B scripts/postgresql/test_offline.py 2>&1 | tee "$logs/scripts.log"
python3 -I -B scripts/milestone_report.py --dotnet-log "$logs/dotnet.log" --scripts-log "$logs/scripts.log"

python3 -I -B - <<'PY'
import hashlib
from pathlib import Path

migration = Path("src/Orchestrator.Persistence.PostgreSql/Migrations/Sql/1__initial_schemas.sql")
digest = hashlib.sha256(migration.read_bytes()).hexdigest()
if digest != "da0c64431d4d74e52725837c6ee8401eb4b8330a6087331f3de160789225f3c8":
    raise SystemExit("Immutable migration 1 checksum mismatch.")
print(f"Migration 1 SHA-256 verified: {digest}")
PY
git diff --check
git diff --cached --check
printf '%s\n' 'Milestone A offline verification passed. Live acceptance requires the separately authorised test command.'
