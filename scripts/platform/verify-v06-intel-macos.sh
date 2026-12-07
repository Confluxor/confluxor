#!/bin/bash
# Use the disposable unprivileged verifier and the existing private disk-backed TMPDIR.
set -euo pipefail
umask 077
revision=${1:?expected full source revision}
[[ "$revision" =~ ^[0-9a-f]{40}$ ]]
[[ "$(uname -s)/$(uname -m)" == Darwin/x86_64 ]]
[[ "$(sysctl -in sysctl.proc_translated)" != 1 ]]
[[ "$(id -u)" != 0 ]]
cd -- "$(dirname "$0")/../.."
[[ "$(git rev-parse HEAD)" == "$revision" ]]
[[ -z "$(git status --porcelain=v1)" ]]
[[ "$(dotnet --version)" == 10.0.404 ]]
dotnet --info | grep -Eq 'RID:[[:space:]]+osx-x64'
postgres --version | grep -Eq '^postgres \(PostgreSQL\) 17\.12($|[[:space:]])'
printf 'revision=%s\n' "$revision"
sw_vers
dotnet --info
openssl version
python3 --version
plutil -lint deploy/pilot/management.launchd.plist.in
work=$(mktemp -d "${TMPDIR:?private disk-backed temporary directory required}/v06-intel.XXXXXXXX")
trap 'rmdir "$work"' EXIT
listener=tests/independent/platform/unix-listener-key
dotnet build "$listener/UnixListenerKeyChecks.csproj" -c Release -m:1 --disable-build-servers
dotnet "$listener/bin/Release/net10.0/UnixListenerKeyChecks.dll" "$work"
python3 -I -B tests/independent/deployment/launchd-lifecycle.py
python3 -I -B scripts/run-postgres-tests.py discover -v -s tests/independent/persistence \
    -p test_v06_governance_archive_postgresql.py
python3 -I -B scripts/run-postgres-tests.py discover -v -s tests/independent/pilot \
    -p test_v06_archive_postgresql.py
dotnet build tools/OrchestrixCli/OrchestrixCli.csproj -c Release -m:1 --disable-build-servers
cli=tools/OrchestrixCli/bin/Release/net10.0/OrchestrixCli.dll
shasum -a 256 "$cli"
rc=0
dotnet "$cli" --origin https://127.0.0.1:8443 --workspace 00000000-0000-4000-8000-000000000001 \
    --token-stdin --json candidate approve </dev/null || rc=$?
[[ "$rc" == 5 ]]
